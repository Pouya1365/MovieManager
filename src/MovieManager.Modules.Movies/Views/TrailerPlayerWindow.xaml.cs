using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace MovieManager.Modules.Movies.Views;

/// <summary>Embedded trailer browser with safe URL validation and a YouTube search fallback.</summary>
public partial class TrailerPlayerWindow : Window
{
    private readonly string _movieTitle;
    private bool _ready;

    public TrailerPlayerWindow(string movieTitle)
    {
        InitializeComponent();
        _movieTitle = movieTitle;
        Title = $"{movieTitle} — Trailer";
        Loaded += async (_, _) => await InitializeBrowserAsync();
    }

    private async Task InitializeBrowserAsync()
    {
        try
        {
            Browser.DefaultBackgroundColor = System.Drawing.Color.Black;
            await Browser.EnsureCoreWebView2Async();
            Browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            Browser.CoreWebView2.Settings.IsStatusBarEnabled = false;
            Browser.CoreWebView2.NavigationStarting += (_, e) =>
            {
                if (!IsAllowedWebUri(e.Uri))
                {
                    e.Cancel = true;
                    StatusText.Text = "Only YouTube and direct HTTP(S) video URLs are allowed.";
                }
            };
            _ready = true;
            var query = Uri.EscapeDataString($"{_movieTitle} official trailer");
            var search = $"https://www.youtube.com/results?search_query={query}";
            UrlBox.Text = search;
            Browser.Source = new Uri(search);
            StatusText.Text = "YouTube search opened. Select the official trailer, or paste a direct video URL.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("WebView2 is unavailable. Open the trailer search in your default browser. ") + ex.Message;
            var query = Uri.EscapeDataString($"{_movieTitle} official trailer");
            UrlBox.Text = $"https://www.youtube.com/results?search_query={query}";
        }
    }

    private async void OpenUrl_Click(object sender, RoutedEventArgs e)
    {
        if (!Uri.TryCreate(UrlBox.Text.Trim(), UriKind.Absolute, out var uri) || !IsAllowedWebUri(uri.AbsoluteUri))
        {
            StatusText.Text = "Enter a valid HTTPS YouTube link or direct HTTP(S) video URL.";
            return;
        }

        if (!_ready)
        {
            try { await InitializeBrowserAsync(); }
            catch { OpenExternal(uri); return; }
        }
        if (_ready) Browser.Source = uri;
        else OpenExternal(uri);
    }

    private static bool IsAllowedWebUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return false;
        var host = uri.Host.ToLowerInvariant();
        return host == "youtube.com" || host.EndsWith(".youtube.com", StringComparison.Ordinal) ||
               host == "youtu.be" || host == "youtube-nocookie.com" ||
               host.EndsWith(".youtube-nocookie.com", StringComparison.Ordinal) ||
               Regex.IsMatch(uri.AbsolutePath, @"\.(mp4|webm|m3u8)(?:$|\?)", RegexOptions.IgnoreCase);
    }

    private static void OpenExternal(Uri uri)
    {
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
}
