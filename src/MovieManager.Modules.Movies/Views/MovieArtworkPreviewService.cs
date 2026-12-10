using System.IO;
using System.Net.Http;
using System.Windows.Media.Imaging;

namespace MovieManager.Modules.Movies.Views;

/// <summary>
/// Makes deterministic, fully-decoded WPF previews from a local file or an HTTPS image.
/// This only reads image bytes: it never changes the movie poster record.
/// </summary>
internal static class MovieArtworkPreviewService
{
    private const long MaxPreviewBytes = 15_000_000;
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = true })
    {
        Timeout = TimeSpan.FromSeconds(16)
    };

    public static async Task<BitmapImage> LoadAsync(string source, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(source))
            throw new FileNotFoundException("مسیر پوستر ثبت نشده است.");

        var trimmed = source.Trim();
        // Older TMDB imports can keep an API-relative poster path instead of a full URL.
        // Resolve it only for display; do not modify the saved original poster field.
        if (trimmed.StartsWith('/') && !trimmed.StartsWith("//", StringComparison.Ordinal) &&
            (trimmed.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
             trimmed.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
             trimmed.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)))
            trimmed = "https://image.tmdb.org/t/p/original" + trimmed;
        byte[] bytes;
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var address) &&
            (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp))
        {
            if (address.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException("برای پیش‌نمایش اینترنتی، آدرس HTTPS لازم است.");

            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.TryAddWithoutValidation("User-Agent", "MovieManager/1.0");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > MaxPreviewBytes)
                throw new InvalidDataException("حجم تصویر بیش از حد مجاز است.");
            var contentType = response.Content.Headers.ContentType?.MediaType;
            if (contentType is not null && !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("نشانی واردشده یک فایل تصویری نیست.");
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(), ct)) > 0)
            {
                if (buffer.Length + read > MaxPreviewBytes)
                    throw new InvalidDataException("حجم تصویر بیش از حد مجاز است.");
                buffer.Write(chunk, 0, read);
            }
            bytes = buffer.ToArray();
        }
        else
        {
            if (!File.Exists(trimmed))
                throw new FileNotFoundException("فایل پوستر روی هارد پیدا نشد.", trimmed);
            var file = new FileInfo(trimmed);
            if (file.Length > MaxPreviewBytes)
                throw new InvalidDataException("حجم تصویر بیش از حد مجاز است.");
            bytes = await File.ReadAllBytesAsync(trimmed, ct);
        }

        if (bytes.Length == 0) throw new InvalidDataException("محتوای تصویر خالی است.");
        using var memory = new MemoryStream(bytes, writable: false);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = 650;
        bitmap.StreamSource = memory;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }
}
