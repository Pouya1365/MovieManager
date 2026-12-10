using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using PuppeteerSharp;
using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Providers;

/// <summary>Best-effort parser for explicitly published Rotten Tomatoes score fields.</summary>
public sealed class RottenTomatoesPageScraper(HttpClient http) : PublicPageMetadataScraper(http)
{
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
        "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    private static readonly BrowserFetcher BrowserFetcher = new();
    private static readonly SemaphoreSlim BrowserFetcherLock = new(1, 1);
    private static bool _browserDownloaded;
    public async Task<MovieMetadata?> GetFromUrlAsync(string pageUrl, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "http") ||
            uri.Host is not ("www.rottentomatoes.com" or "rottentomatoes.com"))
            throw new ArgumentException("Enter a valid Rotten Tomatoes movie page URL.", nameof(pageUrl));

        var (html, json) = await FetchJsonLdAsync(uri, ct);
        var title = JsonString(json, "name") ?? MetaContent(html, "og:title");
        var description = JsonString(json, "description") ?? MetaContent(html, "og:description");

        // Pass 1: structured values in the lightweight HTTP response.
        var critic = ReadExplicitScore(html, "tomatometerScore", "tomatometer-score", "tomatometerscore");
        var audience = ReadExplicitScore(html, "audienceScore", "audience-score", "audiencescore");
        critic ??= ReadScoreFromJsonLdOrHtml(json, html, "tomatometerScore");
        audience ??= ReadScoreFromJsonLdOrHtml(json, html, "audienceScore");

        // Pass 2: RT hydrates its score components in the browser. Read the visible
        // rendered text as well as the custom-element attributes; this avoids relying
        // on one internal attribute name that can change between RT page versions.
        string? renderedText = null;
        string? browserDiagnostic = null;
        if (critic is null || audience is null)
        {
            try
            {
                var rendered = await FetchRenderedPageAsync(uri.ToString(), ct).ConfigureAwait(false);
                renderedText = rendered.Text;
                critic ??= ReadScoreNearLabel(renderedText, "Tomatometer");
                audience ??= ReadScoreNearLabel(renderedText, "Popcornmeter");
                if (critic is null || audience is null)
                {
                    critic ??= ReadExplicitScore(rendered.Html, "tomatometerScore", "tomatometer-score", "tomatometerscore");
                    audience ??= ReadExplicitScore(rendered.Html, "audienceScore", "audience-score", "audiencescore");
                }
                browserDiagnostic = $"Rendered page loaded; title='{rendered.Title}', critic={(critic ?? "missing")}, audience={(audience ?? "missing")}";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Keep any score from the HTTP pass and expose the browser failure in
                // the preview diagnostics instead of silently swallowing it.
                browserDiagnostic = "Rendered-page extraction failed: " + ex.GetType().Name + ": " + ex.Message;
            }
        }

        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(description) && critic is null && audience is null)
            return null;

        var metadata = new MovieMetadata
        {
            Provider = "RottenTomatoes",
            ProviderItemId = uri.AbsolutePath,
            Title = title,
            OriginalTitle = title,
            Overview = description,
            SourceUrl = uri.ToString()
        };
        metadata.RawFields["name"] = title;
        metadata.RawFields["description"] = description;
        metadata.RawFields["pageUrl"] = uri.ToString();
        if (critic is not null)
        {
            metadata.RawFields["tomatometerScore"] = critic;
            // The import-preview builder consumes criticScore; the sync/review path
            // consumes tomatometerScore. Keep both aliases in sync.
            metadata.RawFields["criticScore"] = critic;
        }
        if (audience is not null) metadata.RawFields["audienceScore"] = audience;
        metadata.RawFields["scoreStatus"] = critic is null && audience is null
            ? "Page connected; scores not found in structured or rendered page text"
            : $"Public scores found; critics={(critic ?? "missing")}; audience={(audience ?? "missing")}";
        metadata.RawFields["criticScoreStatus"] = critic is null ? "not-found" : "found";
        metadata.RawFields["audienceScoreStatus"] = audience is null ? "not-found" : "found";
        if (!string.IsNullOrWhiteSpace(browserDiagnostic))
            metadata.RawFields["browserDiagnostic"] = browserDiagnostic;
        if (!string.IsNullOrWhiteSpace(renderedText))
            metadata.RawFields["renderedScoreContext"] = ExtractScoreContext(renderedText);
        return metadata;
    }

    private static async Task<(string Html, string Text, string Title)> FetchRenderedPageAsync(
        string url, CancellationToken ct)
    {
        await BrowserFetcherLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_browserDownloaded)
            {
                await BrowserFetcher.DownloadAsync().ConfigureAwait(false);
                _browserDownloaded = true;
            }
        }
        finally
        {
            BrowserFetcherLock.Release();
        }

        ct.ThrowIfCancellationRequested();
        await using var browser = await Puppeteer.LaunchAsync(new LaunchOptions
        {
            Headless = true,
            Args = new[]
            {
                "--disable-blink-features=AutomationControlled",
                "--disable-dev-shm-usage",
                "--disable-gpu",
                "--no-sandbox"
            }
        }).ConfigureAwait(false);

        var page = await browser.NewPageAsync().ConfigureAwait(false);
        try
        {
            await page.SetUserAgentAsync(BrowserUserAgent).ConfigureAwait(false);
            await page.SetViewportAsync(new ViewPortOptions { Width = 1440, Height = 1000 })
                .ConfigureAwait(false);
            await page.GoToAsync(url, new NavigationOptions
            {
                WaitUntil = new[] { WaitUntilNavigation.DOMContentLoaded },
                Timeout = 60_000
            }).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            // Wait for the actual score labels to be hydrated. Some RT pages render
            // one score later than the other, so timeout is non-fatal and we still
            // inspect the final visible body text.
            try
            {
                await page.WaitForFunctionAsync(
                    @"() => {
                        const text = document.body?.innerText || '';
                        return /Tomatometer/i.test(text) && /Popcornmeter/i.test(text);
                    }",
                    new WaitForFunctionOptions { Timeout = 25_000 }).ConfigureAwait(false);
            }
            catch (WaitTaskTimeoutException) { }

            ct.ThrowIfCancellationRequested();
            var text = await page.EvaluateExpressionAsync<string>(
                "document.body?.innerText || ''").ConfigureAwait(false) ?? string.Empty;
            var html = await page.GetContentAsync().ConfigureAwait(false);
            var title = await page.GetTitleAsync().ConfigureAwait(false) ?? string.Empty;
            return (html, text, title);
        }
        finally
        {
            try { await page.CloseAsync().ConfigureAwait(false); } catch { }
        }
    }

    private static string? ReadScoreNearLabel(string text, string label)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var escaped = Regex.Escape(label);
        var patterns = new[]
        {
            @"(?<![\d.])(?<score>\d{1,3}(?:\.\d+)?)\s*%\s*" + escaped + @"\b",
            @"\b" + escaped + @"\s*(?<score>\d{1,3}(?:\.\d+)?)\s*%"
        };
        foreach (var pattern in patterns)
        {
            var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Success && double.TryParse(match.Groups["score"].Value,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= 100)
                return value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        }
        return null;
    }

    private static string ExtractScoreContext(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var relevant = lines.Where(line => line.Contains("Tomatometer", StringComparison.OrdinalIgnoreCase) ||
                                           line.Contains("Popcornmeter", StringComparison.OrdinalIgnoreCase))
            .Take(8);
        return string.Join(" | ", relevant);
    }

    private static string? ReadExplicitScore(string html, params string[] keys)
    {
        foreach (var key in keys)
        {
            var escaped = Regex.Escape(key);
            var patterns = new[]
            {
                "(?is)(?:" + escaped + @")\s*[:=]\s*[""']?(\d{1,3})(?:\.0+)?\b",
                "(?is)(?:" + escaped + @")[^<>]{0,180}?(?:score|value)\s*[:=]\s*[""']?(\d{1,3})(?:\.0+)?\b",
                "(?is)<score-board\b[^>]*" + escaped + @"\s*=\s*[""'](\d{1,3})[""']",
                "(?is)data-" + escaped + @"\s*=\s*[""'](\d{1,3})[""']"
            };
            foreach (var pattern in patterns)
            {
                var match = Regex.Match(html, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
                if (TryNormalizeScore(match, out var score)) return score;
            }
        }
        return null;
    }

    private static string? ReadScoreFromJsonLdOrHtml(JsonElement json, string html, string key)
    {
        if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty(key, out var direct) &&
            TryScoreValue(direct, out var directScore)) return directScore;

        // Some RT page payloads publish score objects (for example { score: 82 }).
        // Parse only JSON script payloads and only properties explicitly named for the score.
        foreach (Match script in Regex.Matches(html,
                     """<script\b[^>]*>(?<body>.*?)</script>""",
                     RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            var body = WebUtility.HtmlDecode(script.Groups["body"].Value.Trim());
            if (body.Length == 0 || body.Length > 8_000_000 || !body.Contains(key, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var document = JsonDocument.Parse(body);
                var value = FindProperty(document.RootElement, key);
                if (TryScoreValue(value, out var score)) return score;
            }
            catch (JsonException) { }
        }

        return null;
    }

    private static JsonElement FindProperty(JsonElement element, string property)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty(property, out var value)) return value;
            foreach (var child in element.EnumerateObject())
            {
                var found = FindProperty(child.Value, property);
                if (found.ValueKind != JsonValueKind.Undefined) return found;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray())
            {
                var found = FindProperty(child, property);
                if (found.ValueKind != JsonValueKind.Undefined) return found;
            }
        return default;
    }

    private static bool TryScoreValue(JsonElement value, out string? score)
    {
        score = null;
        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in new[] { "score", "value", "scorePercent" })
                if (value.TryGetProperty(property, out var nested) && TryNormalizeScore(nested, out score)) return true;
            return false;
        }
        return TryNormalizeScore(value, out score);
    }

    private static bool TryNormalizeScore(JsonElement value, out string? score)
    {
        score = null;
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
        if (!double.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var number) || number is < 0 or > 100)
            return false;
        score = number.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        return true;
    }

    private static bool TryNormalizeScore(Match match, out string? score)
    {
        score = null;
        return match.Success && double.TryParse(match.Groups[1].Value,
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) &&
            number is >= 0 and <= 100 && (score = number.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)) is not null;
    }
}
