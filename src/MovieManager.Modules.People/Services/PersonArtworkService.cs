using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.People.Services;

public sealed record PersonArtworkItem(int Id, string LocalPath, string SourceProvider,
    int? Width, int? Height, string? Sha256, bool IsPrimary, BitmapImage? Thumbnail);

public sealed class PersonArtworkService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(35) };
    private readonly int _personId;

    public PersonArtworkService(int personId) => _personId = personId;

    public async Task<IReadOnlyList<PersonArtworkItem>> GetAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var person = await db.People.AsNoTracking().FirstOrDefaultAsync(x => x.Id == _personId, ct)
            ?? throw new KeyNotFoundException("Person not found.");
        var assets = await db.PosterAssets.AsNoTracking()
            .Where(x => x.CatalogType == "Person" && x.CatalogItemId == _personId &&
                        x.AssetType == "Profile")
            .OrderByDescending(x => x.DownloadedUtc).ToListAsync(ct);
        return assets.Where(x => File.Exists(x.LocalPath)).Select(x => new PersonArtworkItem(
            x.Id, x.LocalPath, x.SourceProvider ?? "Local", x.Width, x.Height, x.Sha256,
            string.Equals(person.ProfilePath, x.LocalPath, StringComparison.OrdinalIgnoreCase),
            Thumbnail(x.LocalPath))).ToList();
    }

    public async Task<int> DownloadFromTmdbAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var key = Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("Set MOVIEMANAGER_TMDB_API_KEY before downloading images.");

        await using var db = DatabaseBootstrapper.CreateContext();
        var person = await db.People.FirstOrDefaultAsync(x => x.Id == _personId, ct)
            ?? throw new KeyNotFoundException("Person not found.");
        if (!person.TmdbId.HasValue) throw new InvalidOperationException("This person has no TMDB ID.");

        var uri = $"https://api.themoviedb.org/3/person/{person.TmdbId.Value}/images?api_key={Uri.EscapeDataString(key)}";
        using var response = await Http.GetAsync(uri, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (!json.RootElement.TryGetProperty("profiles", out var profiles) ||
            profiles.ValueKind != JsonValueKind.Array) return 0;

        var count = 0;
        foreach (var profile in profiles.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            var filePath = profile.TryGetProperty("file_path", out var fp) ? fp.GetString() : null;
            if (string.IsNullOrWhiteSpace(filePath)) continue;
            var url = $"https://image.tmdb.org/t/p/original{filePath}";
            if (await db.PosterAssets.AnyAsync(x => x.CatalogType == "Person" &&
                x.CatalogItemId == _personId && x.SourceUrl == url, ct)) continue;

            progress?.Report($"Downloading profile image {count + 1}...");
            using var imageResponse = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!imageResponse.IsSuccessStatusCode) continue;
            var mediaType = imageResponse.Content.Headers.ContentType?.MediaType;
            var extension = mediaType switch
            {
                "image/jpeg" => ".jpg", "image/png" => ".png", "image/webp" => ".webp",
                _ => Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant()
            };
            if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp")) continue;
            if (imageResponse.Content.Headers.ContentLength is > 20_000_000) continue;

            var target = Path.Combine(GalleryDirectory(), $"{Guid.NewGuid():N}{extension}");
            await using (var input = await imageResponse.Content.ReadAsStreamAsync(ct))
            await using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await input.CopyToAsync(output, ct);

            var hash = await HashAsync(target, ct);
            if (await db.PosterAssets.AnyAsync(x => x.CatalogType == "Person" &&
                x.CatalogItemId == _personId && x.Sha256 == hash, ct))
            {
                TryDeleteManaged(target);
                continue;
            }

            var dimensions = Dimensions(target);
            db.PosterAssets.Add(new PosterAsset
            {
                CatalogType = "Person", CatalogItemId = _personId, AssetType = "Profile",
                LocalPath = target, SourceUrl = url, SourceProvider = "TMDB",
                Width = dimensions.Width, Height = dimensions.Height, Sha256 = hash,
                DownloadedUtc = DateTime.UtcNow
            });
            count++;
        }
        await db.SaveChangesAsync(ct);
        return count;
    }

    public async Task<int> AddLocalAsync(IEnumerable<string> paths, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var count = 0;
        foreach (var source in paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var ext = Path.GetExtension(source).ToLowerInvariant();
            if (ext is not (".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp")) continue;
            var hash = await HashAsync(source, ct);
            if (await db.PosterAssets.AnyAsync(x => x.CatalogType == "Person" &&
                x.CatalogItemId == _personId && x.Sha256 == hash, ct)) continue;
            var target = Path.Combine(GalleryDirectory(), $"{Guid.NewGuid():N}{ext}");
            File.Copy(source, target, false);
            var dimensions = Dimensions(target);
            db.PosterAssets.Add(new PosterAsset
            {
                CatalogType = "Person", CatalogItemId = _personId, AssetType = "Profile",
                LocalPath = target, SourceProvider = "Local", LanguageCode = "und",
                Width = dimensions.Width, Height = dimensions.Height, Sha256 = hash,
                DownloadedUtc = DateTime.UtcNow
            });
            count++;
        }
        await db.SaveChangesAsync(ct);
        return count;
    }

    public async Task SetPrimaryAsync(int assetId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var asset = await db.PosterAssets.FirstOrDefaultAsync(x => x.Id == assetId &&
            x.CatalogType == "Person" && x.CatalogItemId == _personId, ct)
            ?? throw new KeyNotFoundException("Profile image not found.");
        if (!File.Exists(asset.LocalPath)) throw new FileNotFoundException("Image is missing.", asset.LocalPath);
        var person = await db.People.FirstAsync(x => x.Id == _personId, ct);
        person.ProfilePath = asset.LocalPath;
        person.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int assetId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var asset = await db.PosterAssets.FirstOrDefaultAsync(x => x.Id == assetId &&
            x.CatalogType == "Person" && x.CatalogItemId == _personId, ct);
        if (asset is null) return;
        var person = await db.People.FirstAsync(x => x.Id == _personId, ct);
        if (string.Equals(person.ProfilePath, asset.LocalPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("This is the primary profile image. Choose another image first.");
        db.PosterAssets.Remove(asset);
        await db.SaveChangesAsync(ct);
        TryDeleteManaged(asset.LocalPath);
    }

    private static string GalleryDirectory()
    {
        var path = Path.Combine(DatabaseBootstrapper.DataDirectory, "Images", "People");
        Directory.CreateDirectory(path);
        return path;
    }

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
    }

    private static (int? Width, int? Height) Dimensions(string path)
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

    private static BitmapImage? Thumbnail(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 240; image.UriSource = new Uri(Path.GetFullPath(path));
            image.EndInit(); image.Freeze(); return image;
        }
        catch { return null; }
    }

    private static void TryDeleteManaged(string path)
    {
        var root = Path.GetFullPath(GalleryDirectory()) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
            File.Delete(full);
    }
}
