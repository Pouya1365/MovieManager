using System.IO;
using System.Net.Http;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Movies.Views;

/// <summary>
/// Keeps the Persian poster independent of the movie's primary poster and backdrop.
/// Uses the existing PosterAssets table; no database schema migration is necessary.
/// </summary>
internal static class PersianPosterEditorService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(40) };
    private const long MaxImageBytes = 15_000_000;
    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".webp", ".bmp"];

    public static async Task<string?> GetCurrentAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var row = await db.PosterAssets.AsNoTracking()
            .Where(x => x.CatalogType == "Movie" && x.CatalogItemId == movieId &&
                        x.AssetType == "Poster" && x.LanguageCode == "fa")
            .OrderByDescending(x => x.DownloadedUtc).ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(ct);
        if (row is null) return null;

        // Display the actual downloaded file, not the original web address.
        // SourceUrl is kept in PosterAssets only for attribution / recovery.
        if (!string.IsNullOrWhiteSpace(row.LocalPath) && File.Exists(row.LocalPath))
            return row.LocalPath;

        // Repair legacy records whose local artwork was removed, but whose
        // original HTTPS image URL is still known. Do not report a remote URL
        // as a successfully saved local poster.
        if (!string.IsNullOrWhiteSpace(row.SourceUrl) && IsSupportedSource(row.SourceUrl))
        {
            await SaveAsync(movieId, row.SourceUrl, ct);
            var repaired = await db.PosterAssets.AsNoTracking()
                .Where(x => x.CatalogType == "Movie" && x.CatalogItemId == movieId &&
                            x.AssetType == "Poster" && x.LanguageCode == "fa")
                .OrderByDescending(x => x.DownloadedUtc).ThenByDescending(x => x.Id)
                .Select(x => x.LocalPath)
                .FirstOrDefaultAsync(ct);
            if (!string.IsNullOrWhiteSpace(repaired) && File.Exists(repaired)) return repaired;
            throw new IOException("پوستر فارسی دانلود شد، اما فایل محلی آن پیدا نشد.");
        }

        // An orphaned local path is not a valid image. The user can supply a
        // new path or URL through the editor rather than seeing a fake success.
        return null;
    }

    public static async Task<string?> GetSourceUrlAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.PosterAssets.AsNoTracking()
            .Where(x => x.CatalogType == "Movie" && x.CatalogItemId == movieId &&
                        x.AssetType == "Poster" && x.LanguageCode == "fa")
            .OrderByDescending(x => x.DownloadedUtc).ThenByDescending(x => x.Id)
            .Select(x => x.SourceUrl).FirstOrDefaultAsync(ct);
    }

    public static bool IsSupportedSource(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true; // Clearing an optional asset is allowed.
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            return uri.Host is "image.tmdb.org" or "m.media-amazon.com" or "images-na.ssl-images-amazon.com";
        return Extensions.Contains(Path.GetExtension(value).ToLowerInvariant()) && File.Exists(value);
    }

    public static async Task SaveAsync(int movieId, string? value, CancellationToken ct = default)
    {
        var source = value?.Trim();
        if (!IsSupportedSource(source))
            throw new InvalidOperationException("مسیر پوستر فارسی نامعتبر است؛ تصویر محلی یا لینک HTTPS از TMDB/IMDb وارد کنید.");

        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.Movies.AnyAsync(x => x.Id == movieId, ct))
            throw new KeyNotFoundException("فیلم پیدا نشد.");

        var existing = await db.PosterAssets
            .Where(x => x.CatalogType == "Movie" && x.CatalogItemId == movieId &&
                        x.AssetType == "Poster" && x.LanguageCode == "fa")
            .OrderByDescending(x => x.DownloadedUtc).ThenByDescending(x => x.Id)
            .ToListAsync(ct);

        if (!string.IsNullOrWhiteSpace(source) && existing.Count == 1 &&
            string.Equals(existing[0].SourceUrl ?? existing[0].LocalPath, source, StringComparison.Ordinal) &&
            File.Exists(existing[0].LocalPath)) return;

        string? local = null;
        string? sourceUrl = null;
        if (!string.IsNullOrWhiteSpace(source))
        {
            var folder = Path.Combine(DatabaseBootstrapper.DataDirectory, "Images", "Posters");
            Directory.CreateDirectory(folder);
            if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            {
                sourceUrl = source;
                using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is > MaxImageBytes)
                    throw new InvalidOperationException("حجم پوستر فارسی بیش از ۱۵ مگابایت است.");
                var extension = response.Content.Headers.ContentType?.MediaType switch
                {
                    "image/jpeg" => ".jpg", "image/png" => ".png", "image/webp" => ".webp", _ => null
                };
                if (extension is null) throw new InvalidOperationException("آدرس انتخابی فایل تصویری پشتیبانی‌شده نیست.");
                local = Path.Combine(folder, $"movie_{movieId}_fa_{Guid.NewGuid():N}{extension}");
                try
                {
                    await using var input = await response.Content.ReadAsStreamAsync(ct);
                    await using var output = new FileStream(local, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    var buffer = new byte[81920];
                    long count = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer.AsMemory(), ct)) > 0)
                    {
                        count += read;
                        if (count > MaxImageBytes) throw new InvalidOperationException("حجم پوستر فارسی بیش از ۱۵ مگابایت است.");
                        await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    }
                    if (count == 0) throw new InvalidOperationException("تصویر دریافت‌شده خالی است.");
                }
                catch { if (File.Exists(local)) File.Delete(local); throw; }
            }
            else
            {
                var extension = Path.GetExtension(source).ToLowerInvariant();
                local = Path.Combine(folder, $"movie_{movieId}_fa_{Guid.NewGuid():N}{extension}");
                File.Copy(source, local);
            }
        }

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            db.PosterAssets.RemoveRange(existing);
            if (local is not null)
                db.PosterAssets.Add(new PosterAsset
                {
                    CatalogType = "Movie", CatalogItemId = movieId,
                    AssetType = "Poster", LanguageCode = "fa", LocalPath = local,
                    SourceUrl = sourceUrl, SourceProvider = sourceUrl is null ? "Manual" : "Manual URL",
                    DownloadedUtc = DateTime.UtcNow
                });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch
        {
            if (local is not null && File.Exists(local)) File.Delete(local);
            throw;
        }
        // Keep older managed image files on disk: other views may still reference them.
        // Do not change Movie.PosterPath: that is the independently editable main poster.
    }
}
