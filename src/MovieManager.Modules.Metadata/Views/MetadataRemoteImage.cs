using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using MovieManager.Modules.Metadata.Services;

namespace MovieManager.Modules.Metadata.Views;

/// <summary>Non-blocking image preview with explicit failures; never persists remote images.</summary>
public sealed class MetadataRemoteImage : Image
{
    private static readonly HttpClient Http = CreateClient();
    private CancellationTokenSource? _request;

    public static readonly DependencyProperty UrlProperty = DependencyProperty.Register(
        nameof(Url), typeof(string), typeof(MetadataRemoteImage),
        new PropertyMetadata(null, (d, _) => ((MetadataRemoteImage)d).StartLoad()));

    public string? Url { get => (string?)GetValue(UrlProperty); set => SetValue(UrlProperty, value); }

    public static readonly DependencyProperty LoadStatusProperty = DependencyProperty.Register(
        nameof(LoadStatus), typeof(string), typeof(MetadataRemoteImage), new PropertyMetadata(""));

    public string LoadStatus { get => (string)GetValue(LoadStatusProperty); private set => SetValue(LoadStatusProperty, value); }

    public MetadataRemoteImage()
    {
        Unloaded += (_, _) => { _request?.Cancel(); _request?.Dispose(); _request = null; };
        Loaded += (_, _) => { if (Source is null && !string.IsNullOrWhiteSpace(Url)) StartLoad(); };
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        client.DefaultRequestHeaders.Accept.ParseAdd("image/jpeg,image/png,image/webp,image/*;q=0.8");
        return client;
    }

    private void StartLoad()
    {
        _request?.Cancel();
        _request?.Dispose();
        _request = new CancellationTokenSource();
        Source = null;
        LoadStatus = "";
        ToolTip = "";
        var url = Url?.Trim();
        if (string.IsNullOrWhiteSpace(url)) { LoadStatus = "آدرس تصویر موجود نیست"; ToolTip = LoadStatus; return; }
        if (url.StartsWith('/')) url = "https://image.tmdb.org/t/p/w780" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.Host is not ("image.tmdb.org" or "m.media-amazon.com" or "images-na.ssl-images-amazon.com"))
        { LoadStatus = "آدرس تصویر معتبر نیست"; ToolTip = LoadStatus; return; }
        var token = _request.Token;
        _ = LoadAsync(uri, token);
    }

    private async Task LoadAsync(Uri uri, CancellationToken cancellationToken)
    {
        try
        {
            // Use a CDN thumbnail: the original IMDb image can be tens of MB.
            // Keep the original URL in the bound model / tooltip / selected source.
            var downloadUri = MetadataImageDownloadPolicy.ForPreview(uri);
            using var request = new HttpRequestMessage(HttpMethod.Get, downloadUri);
            if (downloadUri.Host is "m.media-amazon.com" or "images-na.ssl-images-amazon.com")
                request.Headers.Referrer = new Uri("https://www.imdb.com/");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > 15_000_000)
                throw new InvalidDataException("Image is larger than 15 MB.");
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Response is not an image: " + contentType);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var ms = new MemoryStream();
            await MetadataImageDownloadPolicy.CopyLimitedAsync(stream, ms, 15_000_000, cancellationToken);
            ms.Position = 0;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 700;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();
            await Dispatcher.InvokeAsync(() =>
            {
                if (cancellationToken.IsCancellationRequested) return;
                Source = bitmap;
                LoadStatus = "";
                ToolTip = uri.ToString(); // Show the untouched selected/source URL.
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (cancellationToken.IsCancellationRequested) return;
                Source = null;
                LoadStatus = $"تصویر بارگذاری نشد: {ex.Message}";
                ToolTip = LoadStatus + "\n" + uri;
            });
        }
    }
}
