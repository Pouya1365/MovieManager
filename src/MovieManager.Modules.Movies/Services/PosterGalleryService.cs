using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Movies.Models;
using System.Windows.Media.Imaging;
using System.Net.Http;
using System.IO;

namespace MovieManager.Modules.Movies.Services;

public sealed class PosterGalleryService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(35) };
    private readonly int _movieId;

    public PosterGalleryService(int movieId) => _movieId = movieId;

    public async Task<IReadOnlyList<PosterGalleryItem>> GetAssetsAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movie = await db.Movies.AsNoTracking().FirstOrDefaultAsync(x => x.Id == _movieId, ct)
            ?? throw new KeyNotFoundException("Movie not found.");

        var movieAssets = await db.PosterAssets.AsNoTracking()
            .Where(x => x.CatalogType == "Movie" && x.CatalogItemId == _movieId &&
                        (x.AssetType == "Poster" || x.AssetType == "Backdrop" || x.AssetType == "Logo"))
            .ToListAsync(ct);

        var credits = await db.MovieCredits.AsNoTracking().Include(x => x.Person)
            .Where(x => x.MovieId == _movieId && x.PersonId > 0).ToListAsync(ct);
        var people = credits.Where(x => x.Person is not null)
            .Select(x => x.Person!).DistinctBy(x => x.Id)
            .ToDictionary(x => x.Id, x => x.NameLocalized ?? x.Name);
        var personIds = people.Keys.ToList();
        List<PosterAsset> profileAssets = personIds.Count == 0
            ? []
            : await db.PosterAssets.AsNoTracking()
                .Where(x => x.CatalogType == "Person" && personIds.Contains(x.CatalogItemId) &&
                            x.AssetType == "Profile")
                .ToListAsync(ct);

        var items = movieAssets.Where(x => File.Exists(x.LocalPath)).Select(x => new PosterGalleryItem
        {
            Id = x.Id, AssetType = x.AssetType, LocalPath = x.LocalPath, SourceUrl = x.SourceUrl,
            SourceProvider = x.SourceProvider, LanguageCode = x.LanguageCode,
            Width = x.Width, Height = x.Height, Sha256 = x.Sha256,
            IsPrimary = string.Equals(x.AssetType == "Poster" ? movie.PosterPath :
                x.AssetType == "Backdrop" ? movie.BackdropPath : null,
                x.LocalPath, StringComparison.OrdinalIgnoreCase),
            Thumbnail = LoadThumbnail(x.LocalPath)
        }).ToList();

        items.AddRange(profileAssets.Where(x => File.Exists(x.LocalPath)).Select(x => new PosterGalleryItem
        {
            Id = x.Id, AssetType = "Profile", LocalPath = x.LocalPath, SourceUrl = x.SourceUrl,
            SourceProvider = x.SourceProvider, LanguageCode = x.LanguageCode,
            Width = x.Width, Height = x.Height, Sha256 = x.Sha256,
            PersonName = people.GetValueOrDefault(x.CatalogItemId),
            Thumbnail = LoadThumbnail(x.LocalPath)
        }));

        return items.OrderByDescending(x => x.IsPrimary).ThenBy(x => x.AssetType)
            .ThenBy(x => x.PersonName).ToList();
    }

    public async Task<int> ImportFromTmdbAsync(string assetType, IProgress<string>? progress = null,
        string imageSize = "original", CancellationToken ct = default)
    {
        if (assetType is not ("Poster" or "Backdrop" or "Logo"))
            throw new ArgumentOutOfRangeException(nameof(assetType));
        if (imageSize is not ("w500" or "w780" or "w1280" or "original"))
            throw new ArgumentOutOfRangeException(nameof(imageSize));

        var apiKey = Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Set MOVIEMANAGER_TMDB_API_KEY before downloading TMDB images.");

        await using var db = DatabaseBootstrapper.CreateContext();
        var movie = await db.Movies.FirstOrDefaultAsync(x => x.Id == _movieId, ct)
            ?? throw new KeyNotFoundException("Movie not found.");
        if (!movie.TmdbId.HasValue) throw new InvalidOperationException("This movie has no TMDB ID.");

        var endpoint = $"https://api.themoviedb.org/3/movie/{movie.TmdbId.Value}/images?api_key={Uri.EscapeDataString(apiKey)}&include_image_language=fa,en,null";
        using var response = await Http.GetAsync(endpoint, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        var arrayName = assetType switch
        {
            "Poster" => "posters",
            "Backdrop" => "backdrops",
            "Logo" => "logos",
            _ => throw new ArgumentOutOfRangeException(nameof(assetType))
        };
        if (!json.RootElement.TryGetProperty(arrayName, out var images) || images.ValueKind != JsonValueKind.Array)
            return 0;

        var imported = 0;
        foreach (var image in images.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            if (!image.TryGetProperty("file_path", out var pathElement) ||
                pathElement.ValueKind != JsonValueKind.String) continue;
            var relativePath = pathElement.GetString();
            if (string.IsNullOrWhiteSpace(relativePath)) continue;

            var sourceUrl = $"https://image.tmdb.org/t/p/{imageSize}{relativePath}";
            if (await db.PosterAssets.AnyAsync(x => x.CatalogType == "Movie" &&
                x.CatalogItemId == _movieId && x.AssetType == assetType && x.SourceUrl == sourceUrl, ct))
                continue;

            progress?.Report($"Downloading {assetType.ToLowerInvariant()} {imported + 1}...");
            var saved = await DownloadImageAsync(sourceUrl, ct);
            if (saved is null) continue;

            var hash = saved.Value.Hash;
            if (await db.PosterAssets.AnyAsync(x => x.CatalogType == "Movie" &&
                x.CatalogItemId == _movieId && x.Sha256 == hash, ct))
            {
                TryDeleteManagedFile(saved.Value.Path);
                continue;
            }

            db.PosterAssets.Add(new PosterAsset
            {
                CatalogType = "Movie", CatalogItemId = _movieId, AssetType = assetType,
                LocalPath = saved.Value.Path, SourceUrl = sourceUrl, SourceProvider = "TMDB",
                LanguageCode = GetString(image, "iso_639_1"),
                Width = GetInt(image, "width"), Height = GetInt(image, "height"),
                Sha256 = hash, DownloadedUtc = DateTime.UtcNow
            });
            imported++;
        }

        await db.SaveChangesAsync(ct);
        return imported;
    }

    public async Task<int> ImportLocalFilesAsync(IEnumerable<string> paths, string assetType,
        CancellationToken ct = default)
    {
        if (assetType is not ("Poster" or "Backdrop" or "Logo" or "Profile"))
            throw new ArgumentOutOfRangeException(nameof(assetType));

        var files = paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) return 0;

        await using var db = DatabaseBootstrapper.CreateContext();
        var added = 0;
        foreach (var source in files)
        {
            ct.ThrowIfCancellationRequested();
            var extension = Path.GetExtension(source).ToLowerInvariant();
            if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp"))
                continue;

            var hash = await HashFileAsync(source, ct);
            if (await db.PosterAssets.AnyAsync(x => x.CatalogType == "Movie" &&
                x.CatalogItemId == _movieId && x.Sha256 == hash, ct))
                continue;

            var target = Path.Combine(GetGalleryDirectory(), $"{Guid.NewGuid():N}{extension}");
            File.Copy(source, target, false);
            var dimensions = ReadDimensions(target);
            db.PosterAssets.Add(new PosterAsset
            {
                CatalogType = "Movie", CatalogItemId = _movieId, AssetType = assetType,
                LocalPath = target, SourceProvider = "Local", LanguageCode = "und",
                Width = dimensions.Width, Height = dimensions.Height, Sha256 = hash,
                DownloadedUtc = DateTime.UtcNow
            });
            added++;
        }
        await db.SaveChangesAsync(ct);
        return added;
    }

    public async Task<int> ImportCastProfilesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var credits = await db.MovieCredits.AsNoTracking()
            .Where(x => x.MovieId == _movieId)
            .Include(x => x.Person)
            .ToListAsync(ct);

        var added = 0;
        foreach (var person in credits.Select(x => x.Person).Where(x => x is not null)
                     .DistinctBy(x => x!.Id).Cast<Person>())
        {
            ct.ThrowIfCancellationRequested();
            var source = person.ProfilePath;
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) continue;
            var extension = Path.GetExtension(source).ToLowerInvariant();
            if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp")) continue;

            var hash = await HashFileAsync(source, ct);
            if (await db.PosterAssets.AnyAsync(x => x.CatalogType == "Movie" &&
                x.CatalogItemId == _movieId && x.AssetType == "Profile" && x.Sha256 == hash, ct))
                continue;

            var target = Path.Combine(GetGalleryDirectory(), $"{Guid.NewGuid():N}{extension}");
            File.Copy(source, target, false);
            var dimensions = ReadDimensions(target);
            db.PosterAssets.Add(new PosterAsset
            {
                CatalogType = "Person", CatalogItemId = person.Id, AssetType = "Profile",
                LocalPath = target, SourceProvider = "TMDB", LanguageCode = "und",
                Width = dimensions.Width, Height = dimensions.Height, Sha256 = hash,
                DownloadedUtc = DateTime.UtcNow
            });
            added++;
        }

        await db.SaveChangesAsync(ct);
        return added;
    }

    public async Task SetPrimaryAsync(int assetId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var asset = await db.PosterAssets.FirstOrDefaultAsync(x =>
            x.Id == assetId && x.CatalogType == "Movie" && x.CatalogItemId == _movieId, ct)
            ?? throw new KeyNotFoundException("Image asset not found.");
        if (!File.Exists(asset.LocalPath)) throw new FileNotFoundException("Image file is missing.", asset.LocalPath);

        var movie = await db.Movies.FirstAsync(x => x.Id == _movieId, ct);
        if (asset.AssetType == "Poster") movie.PosterPath = asset.LocalPath;
        else if (asset.AssetType == "Backdrop") movie.BackdropPath = asset.LocalPath;
        else throw new InvalidOperationException("Only poster and backdrop images can be primary artwork.");
        movie.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAssetAsync(int assetId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var asset = await db.PosterAssets.FirstOrDefaultAsync(x => x.Id == assetId &&
            ((x.CatalogType == "Movie" && x.CatalogItemId == _movieId) ||
             (x.CatalogType == "Person" && x.AssetType == "Profile" &&
              db.MovieCredits.Any(c => c.MovieId == _movieId && c.PersonId == x.CatalogItemId))), ct);
        if (asset is null) return;

        if (asset.CatalogType == "Movie")
        {
            var movie = await db.Movies.FirstAsync(x => x.Id == _movieId, ct);
            if (string.Equals(movie.PosterPath, asset.LocalPath, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(movie.BackdropPath, asset.LocalPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("This image is currently in use as the primary poster or backdrop. Select another image first.");
        }

        db.PosterAssets.Remove(asset);
        await db.SaveChangesAsync(ct);
        TryDeleteManagedFile(asset.LocalPath);
    }

    private static async Task<(string Path, string Hash)?> DownloadImageAsync(string url, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return null;
        var type = response.Content.Headers.ContentType?.MediaType;
        var extension = type switch
        {
            "image/jpeg" => ".jpg", "image/png" => ".png", "image/webp" => ".webp",
            _ => Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant()
        };
        if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp")) return null;
        if (response.Content.Headers.ContentLength is > 20_000_000) return null;

        var target = Path.Combine(GetGalleryDirectory(), $"{Guid.NewGuid():N}{extension}");
        await using var source = await response.Content.ReadAsStreamAsync(ct);
        await using var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await source.CopyToAsync(destination, ct);
        return (target, await HashFileAsync(target, ct));
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
    }

    private static (int? Width, int? Height) ReadDimensions(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(Path.GetFullPath(path)); image.EndInit();
            return (image.PixelWidth, image.PixelHeight);
        }
        catch { return (null, null); }
    }

    private static BitmapImage? LoadThumbnail(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 260;
            image.UriSource = new Uri(Path.GetFullPath(path)); image.EndInit();
            image.Freeze(); return image;
        }
        catch { return null; }
    }

    private static string GetGalleryDirectory()
    {
        var directory = Path.Combine(DatabaseBootstrapper.DataDirectory, "Images", "Gallery");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void TryDeleteManagedFile(string path)
    {
        var managed = Path.GetFullPath(GetGalleryDirectory()) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        if (full.StartsWith(managed, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
            File.Delete(full);
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static int? GetInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var number) ? number : null;
}
