using System.IO;
using System.Text.RegularExpressions;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>
/// Chooses CDN-generated, bounded-size images for the preview and for local copies.
/// The import model and source audit keep their ORIGINAL URLs; only the HTTP request
/// uses these size-specific URLs. This avoids fetching 15+ MB originals for thumbnails.
/// </summary>
internal static class MetadataImageDownloadPolicy
{
    private static readonly Regex ImdbSizeSuffix = new(
        @"\._V1_[^/]*\.(?:jpe?g|png|webp)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TmdbSizeSegment = new(
        @"(?<=/t/p/)(?:original|w\d+)(?=/)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static Uri ForPreview(Uri original) => Size(original, imdbWidth: 780, tmdbSize: "w780");
    public static Uri ForPerson(Uri original) => Size(original, imdbWidth: 960, tmdbSize: "w500");
    public static Uri ForMovieArtwork(Uri original, bool backdrop) =>
        Size(original, imdbWidth: backdrop ? 1600 : 1200, tmdbSize: backdrop ? "w1280" : "w780");

    private static Uri Size(Uri original, int imdbWidth, string tmdbSize)
    {
        if (original.Scheme != Uri.UriSchemeHttps) return original;
        var urlWithoutQuery = original.GetLeftPart(UriPartial.Path);
        string resized;
        if (original.Host is "m.media-amazon.com" or "images-na.ssl-images-amazon.com")
        {
            // IMDb's @._V1_.jpg and @._V1_FMjpg_UY320_.jpg use the same suffix pattern.
            // Request the CDN's UX-sized rendition, not a 15+ MB full-resolution photo.
            resized = ImdbSizeSuffix.Replace(urlWithoutQuery, $"._V1_UX{imdbWidth}_.jpg");
        }
        else if (original.Host == "image.tmdb.org")
        {
            // TMDB supports w780 for posters/backdrops and w1280 for backdrops;
            // arbitrary sizes (w1600, etc.) are NOT valid TMDB transformations.
            resized = TmdbSizeSegment.Replace(urlWithoutQuery, tmdbSize);
        }
        else return original;

        return resized == urlWithoutQuery
            ? original
            : new Uri(resized + original.Query + original.Fragment);
    }

    /// <summary>Stream with a strict byte limit even when the server omits Content-Length.</summary>
    public static async Task CopyLimitedAsync(Stream input, Stream output, long maxBytes, CancellationToken ct)
    {
        var buffer = new byte[32 * 1024];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException($"Image is larger than {maxBytes / 1_000_000} MB.");
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }
}
