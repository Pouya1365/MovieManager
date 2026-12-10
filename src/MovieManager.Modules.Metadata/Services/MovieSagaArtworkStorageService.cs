using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>
/// Persists the original artwork of official TMDB saga collections separately from
/// movie poster assets and user-created collections. Saves validated bytes, not URLs.
/// </summary>
public static class MovieSagaArtworkStorageService
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(25) };
    private const int MaxBytes = 15 * 1024 * 1024;

    public static async Task<string?> SaveAsync(int tmdbCollectionId, string kind, string? source,
        CancellationToken ct = default)
    {
        if (tmdbCollectionId <= 0 || string.IsNullOrWhiteSpace(source)) return null;
        if (kind is not ("poster" or "backdrop")) throw new ArgumentException("Unknown collection artwork kind.", nameof(kind));
        source = source.Trim();
        var folder = Path.Combine(DatabaseBootstrapper.DataDirectory, "Images", "CollectionArtwork");
        Directory.CreateDirectory(folder);

        Uri? imageUrl = null;
        byte[] bytes;
        if (File.Exists(source))
        {
            bytes = await File.ReadAllBytesAsync(source, ct);
        }
        else
        {
            if (Regex.IsMatch(source, @"^/[A-Za-z0-9_-]+\.(?:jpg|jpeg|png|webp)$", RegexOptions.IgnoreCase))
                imageUrl = new Uri("https://image.tmdb.org/t/p/original" + source);
            else if (Uri.TryCreate(source, UriKind.Absolute, out var candidate) &&
                     candidate.Scheme == Uri.UriSchemeHttps &&
                     candidate.Host.Equals("image.tmdb.org", StringComparison.OrdinalIgnoreCase))
                imageUrl = candidate;
            if (imageUrl is null) return null;

            var cachedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(imageUrl.AbsoluteUri)))[..16];
            foreach (var ext in new[] { ".jpg", ".png" })
            {
                var candidate = Path.Combine(folder, $"saga_{tmdbCollectionId}_{kind}_{cachedHash}{ext}");
                if (File.Exists(candidate) && new FileInfo(candidate).Length > 64) return candidate;
            }
            var downloadUrl = MetadataImageDownloadPolicy.ForMovieArtwork(imageUrl, kind == "backdrop");
            using var response = await Client.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > MaxBytes)
                throw new InvalidDataException("Collection artwork exceeds the maximum size.");
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            using var memory = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int count;
            while ((count = await input.ReadAsync(chunk.AsMemory(), ct)) > 0)
            {
                if (memory.Length + count > MaxBytes)
                    throw new InvalidDataException("Collection artwork exceeds the maximum size.");
                memory.Write(chunk, 0, count);
            }
            bytes = memory.ToArray();
        }

        var extension = ImageExtension(bytes);
        if (extension is null)
            throw new InvalidDataException("Collection poster is not a JPEG or PNG image.");
        var hash = imageUrl is null
            ? Convert.ToHexString(SHA256.HashData(bytes))[..16]
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(imageUrl.AbsoluteUri)))[..16];
        var path = Path.Combine(folder, $"saga_{tmdbCollectionId}_{kind}_{hash}{extension}");
        if (File.Exists(path) && new FileInfo(path).Length > 64) return path;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, ct);
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        return path;
    }

    private static string? ImageExtension(byte[] bytes)
    {
        if (bytes.Length is < 64 or > MaxBytes) return null;
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E &&
            bytes[3] == 0x47 && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
            return ".png";
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return ".jpg";
        return null;
    }
}
