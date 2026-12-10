using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Infrastructure.Repositories;

public sealed class MediaRepository
{
    public async Task<IReadOnlyList<Movie>> GetMoviesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.Movies.AsNoTracking().OrderBy(x => x.TitleOriginal).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Person>> GetPeopleAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.People.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<PosterAsset>> GetAssetsAsync(
        string catalogType, int catalogItemId, string? assetType = null, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var query = db.PosterAssets.AsNoTracking()
            .Where(x => x.CatalogType == catalogType && x.CatalogItemId == catalogItemId);
        if (!string.IsNullOrWhiteSpace(assetType))
            query = query.Where(x => x.AssetType == assetType);
        return await query.OrderByDescending(x => x.DownloadedUtc).ToListAsync(ct);
    }

    public async Task<PosterAsset> ImportAsync(
        string catalogType, int catalogItemId, string assetType, string sourcePath,
        string? languageCode = null, CancellationToken ct = default,
        string? sourceUrl = null, string? sourceProvider = null)
    {
        if (catalogType is not ("Movie" or "Person"))
            throw new ArgumentException("Unsupported catalog type.", nameof(catalogType));
        if (assetType is not ("Poster" or "Backdrop" or "Profile"))
            throw new ArgumentException("Unsupported image type.", nameof(assetType));
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("Image file was not found.", sourcePath);

        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        var allowed = new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp" };
        if (!allowed.Contains(extension))
            throw new InvalidOperationException("Supported formats: JPG, JPEG, PNG, WEBP and BMP.");

        await using var db = DatabaseBootstrapper.CreateContext();
        if (catalogType == "Movie" &&
            !await db.Movies.AnyAsync(x => x.Id == catalogItemId, ct))
            throw new KeyNotFoundException("Movie not found.");
        if (catalogType == "Person" &&
            !await db.People.AnyAsync(x => x.Id == catalogItemId, ct))
            throw new KeyNotFoundException("Person not found.");
        if (catalogType == "Person" && assetType != "Profile")
            throw new InvalidOperationException("People images must use the Profile type.");
        if (catalogType == "Movie" && assetType == "Profile")
            throw new InvalidOperationException("Movie images must use Poster or Backdrop type.");

        if (!string.IsNullOrWhiteSpace(sourceUrl))
        {
            var existing = await db.PosterAssets.FirstOrDefaultAsync(x =>
                x.CatalogType == catalogType && x.CatalogItemId == catalogItemId &&
                x.AssetType == assetType && x.LanguageCode == languageCode && x.SourceUrl == sourceUrl, ct);
            if (existing is not null && File.Exists(existing.LocalPath))
                return existing;
        }

        var folderName = assetType switch
        {
            "Poster" => "Posters",
            "Backdrop" => "Backdrops",
            _ => "People"
        };
        var destinationFolder = Path.Combine(DatabaseBootstrapper.DataDirectory, "Images", folderName);
        Directory.CreateDirectory(destinationFolder);

        var fileName = $"{catalogType}_{catalogItemId}_{Guid.NewGuid():N}{extension}";
        var destination = Path.Combine(destinationFolder, fileName);
        await using (var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await input.CopyToAsync(output, ct);

        string hash;
        await using (var stream = File.OpenRead(destination))
        {
            var bytes = await SHA256.HashDataAsync(stream, ct);
            hash = Convert.ToHexString(bytes);
        }

        var asset = new PosterAsset
        {
            CatalogType = catalogType,
            CatalogItemId = catalogItemId,
            AssetType = assetType,
            LocalPath = destination,
            LanguageCode = string.IsNullOrWhiteSpace(languageCode) ? null : languageCode.Trim(),
            SourceUrl = sourceUrl,
            SourceProvider = sourceProvider,
            Sha256 = hash,
            DownloadedUtc = DateTime.UtcNow
        };
        db.PosterAssets.Add(asset);

        if (catalogType == "Movie")
        {
            var movie = await db.Movies.FirstAsync(x => x.Id == catalogItemId, ct);
            if (assetType == "Poster") movie.PosterPath = destination;
            if (assetType == "Backdrop") movie.BackdropPath = destination;
            movie.UpdatedUtc = DateTime.UtcNow;
        }
        else
        {
            var person = await db.People.FirstAsync(x => x.Id == catalogItemId, ct);
            person.ProfilePath = destination;
            person.UpdatedUtc = DateTime.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        return asset;
    }

    public async Task DeleteAsync(int assetId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var asset = await db.PosterAssets.FirstOrDefaultAsync(x => x.Id == assetId, ct);
        if (asset is null) return;

        var fullPath = Path.GetFullPath(asset.LocalPath);
        var imagesRoot = Path.GetFullPath(Path.Combine(DatabaseBootstrapper.DataDirectory, "Images")) +
                         Path.DirectorySeparatorChar;
        var isManagedFile = fullPath.StartsWith(imagesRoot, StringComparison.OrdinalIgnoreCase);

        if (asset.CatalogType == "Movie")
        {
            var movie = await db.Movies.FirstOrDefaultAsync(x => x.Id == asset.CatalogItemId, ct);
            if (movie is not null)
            {
                if (movie.PosterPath == asset.LocalPath) movie.PosterPath = null;
                if (movie.BackdropPath == asset.LocalPath) movie.BackdropPath = null;
            }
        }
        else if (asset.CatalogType == "Person")
        {
            var person = await db.People.FirstOrDefaultAsync(x => x.Id == asset.CatalogItemId, ct);
            if (person?.ProfilePath == asset.LocalPath) person.ProfilePath = null;
        }

        db.PosterAssets.Remove(asset);
        await db.SaveChangesAsync(ct);

        if (isManagedFile && File.Exists(fullPath))
            File.Delete(fullPath);
    }
}
