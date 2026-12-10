using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Infrastructure.Media;

/// <summary>Stores TMDB company logos as independent, validated local PNG/JPEG files.</summary>
public static class CompanyLogoStorageService
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(20) };
    private const int MaxBytes = 5 * 1024 * 1024;

    public static async Task<string?> GetTmdbLogoPathAsync(int tmdbId, string apiKey, CancellationToken ct = default)
    {
        if (tmdbId <= 0 || string.IsNullOrWhiteSpace(apiKey)) return null;
        var url = $"https://api.themoviedb.org/3/company/{tmdbId}?api_key={Uri.EscapeDataString(apiKey)}";
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return json.RootElement.TryGetProperty("logo_path", out var logo) && logo.ValueKind == JsonValueKind.String
            ? logo.GetString() : null;
    }

    public static async Task<string?> SaveAsync(int companyId, string? source, CancellationToken ct = default)
    {
        if (companyId <= 0 || string.IsNullOrWhiteSpace(source)) return null;
        source = source.Trim();
        byte[] bytes;
        string signature;
        if (File.Exists(source))
        {
            bytes = await File.ReadAllBytesAsync(source, ct);
            signature = Convert.ToHexString(SHA256.HashData(bytes))[..16];
        }
        else
        {
            Uri? url = null;
            if (source.StartsWith("/", StringComparison.Ordinal) && !source.StartsWith("//", StringComparison.Ordinal))
                url = new Uri("https://image.tmdb.org/t/p/w300" + source);
            else if (Uri.TryCreate(source, UriKind.Absolute, out var parsed) &&
                     parsed.Scheme == Uri.UriSchemeHttps &&
                     parsed.Host.Equals("image.tmdb.org", StringComparison.OrdinalIgnoreCase))
                url = parsed;
            if (url is null) return null;
            signature = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url.AbsoluteUri)))[..16];
            var root = Path.Combine(DatabaseBootstrapper.DataDirectory, "Images", "CompanyLogos");
            foreach (var ext in new[] { ".png", ".jpg" })
            {
                var candidate = Path.Combine(root, $"company_{companyId}_{signature}{ext}");
                if (File.Exists(candidate) && new FileInfo(candidate).Length > 64) return candidate;
            }
            using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > MaxBytes) throw new InvalidDataException("Company logo too large.");
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > MaxBytes) throw new InvalidDataException("Company logo too large.");
                buffer.Write(chunk, 0, read);
            }
            bytes = buffer.ToArray();
        }
        var extName = DetectImageExtension(bytes);
        if (extName is null) throw new InvalidDataException("TMDB did not return a supported PNG/JPEG image.");
        var directory = Path.Combine(DatabaseBootstrapper.DataDirectory, "Images", "CompanyLogos");
        Directory.CreateDirectory(directory);
        var dest = Path.Combine(directory, $"company_{companyId}_{signature}{extName}");
        var temporary = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, ct);
            File.Move(temporary, dest, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        return dest;
    }

    private static string? DetectImageExtension(byte[] bytes)
    {
        if (bytes.Length is < 64 or > MaxBytes) return null;
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4e &&
            bytes[3] == 0x47 && bytes[4] == 0x0d && bytes[5] == 0x0a && bytes[6] == 0x1a && bytes[7] == 0x0a)
            return ".png";
        return bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff ? ".jpg" : null;
    }
}
