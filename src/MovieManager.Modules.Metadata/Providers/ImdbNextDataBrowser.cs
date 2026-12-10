using PuppeteerSharp;
using System.Text.Json;

namespace MovieManager.Modules.Metadata.Providers;

/// <summary>
/// Loads IMDb's server-rendered __NEXT_DATA__ JSON using Chromium through PuppeteerSharp.
/// No HttpClient/JSON-LD/HTML metadata fallback is used for IMDb.
/// </summary>
public sealed class ImdbNextDataBrowser : IAsyncDisposable
{
    private const int NavigationTimeoutMs = 60_000;
    private const int NextDataTimeoutMs = 35_000;
    private const string NextDataSelector = "script#__NEXT_DATA__";
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
        "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly BrowserFetcher Fetcher = new();
    private static readonly SemaphoreSlim FetcherLock = new(1, 1);
    private static bool _browserDownloaded;

    private readonly SemaphoreSlim _browserLock = new(1, 1);
    private IBrowser? _browser;
    private bool _disposed;

    public async Task<ImdbNextDataPage> LoadAsync(
        string url, string pageKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        IPage page;

        await _browserLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await EnsureBrowserAsync().ConfigureAwait(false);
            page = await _browser!.NewPageAsync().ConfigureAwait(false);
        }
        finally
        {
            _browserLock.Release();
        }

        try
        {
            await page.SetUserAgentAsync(UserAgent).ConfigureAwait(false);
            await page.SetViewportAsync(new ViewPortOptions { Width = 1920, Height = 1080 })
                .ConfigureAwait(false);

            var response = await page.GoToAsync(url, new NavigationOptions
            {
                WaitUntil = new[] { WaitUntilNavigation.DOMContentLoaded },
                Timeout = NavigationTimeoutMs
            }).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            // Do not proceed merely because the script tag exists. IMDb can briefly
            // expose an incomplete payload during navigation; wait until the full
            // text is parseable JSON in Chromium before transferring it to .NET.
            await page.WaitForFunctionAsync(
                @"() => {
                    const node = document.querySelector('script#__NEXT_DATA__');
                    if (!node) return false;
                    const json = (node.textContent || '').trim();
                    if (!json) return false;
                    try {
                        JSON.parse(json);
                        return true;
                    } catch {
                        return false;
                    }
                }",
                new WaitForFunctionOptions { Timeout = NextDataTimeoutMs }).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            var json = await page.EvaluateExpressionAsync<string>(
                "document.querySelector('script#__NEXT_DATA__').textContent")
                .ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(json))
                throw new InvalidOperationException(
                    $"IMDb page '{pageKey}' loaded but __NEXT_DATA__ was empty.");

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json);
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException(
                    $"IMDb page '{pageKey}' returned invalid __NEXT_DATA__ JSON: {ex.Message}", ex);
            }

            string? keywordLinksJson = null;
            if (pageKey is "main" or "keywords")
            {
                try { keywordLinksJson = await page.EvaluateFunctionAsync<string>(ImdbKeywordLinks.Script).ConfigureAwait(false); }
                catch { /* Optional link enrichment must not discard a valid page payload. */ }
            }
            int? topRank = null;
            if (pageKey is "main" or "ratings")
            {
                var requestedTitle = System.Text.RegularExpressions.Regex.Match(new Uri(url).AbsolutePath, @"^/title/(tt\d+)(?:/|$)").Groups[1].Value;
                try
                {
                    var extracted = await page.EvaluateFunctionAsync<int>(ImdbTopRankExtractor.Script, requestedTitle).ConfigureAwait(false);
                    if (extracted > 0) topRank = extracted;
                }
                catch { /* Optional rank extraction must not discard other title metadata. */ }
            }
            var awardSummaryText = pageKey == "awards" ? await SafeGetBodyTextAsync(page).ConfigureAwait(false) : null;
            return new ImdbNextDataPage(
                pageKey, url, response is null ? 0 : (int)response.Status, json, document,
                await page.GetTitleAsync().ConfigureAwait(false)) { KeywordLinksJson = keywordLinksJson, TopRank = topRank, AwardSummaryText = awardSummaryText };
        }
        catch (WaitTaskTimeoutException ex)
        {
            var title = await SafeGetTitleAsync(page).ConfigureAwait(false);
            var body = await SafeGetBodyTextAsync(page).ConfigureAwait(false);
            var detail = title.Contains("Just a moment", StringComparison.OrdinalIgnoreCase) ||
                         body.Contains("verify you are human", StringComparison.OrdinalIgnoreCase) ||
                         body.Contains("robot check", StringComparison.OrdinalIgnoreCase)
                ? "IMDb did not expose __NEXT_DATA__; the page appears to be a browser verification/challenge."
                : $"IMDb page '{pageKey}' did not expose a complete, valid script#__NEXT_DATA__ within {NextDataTimeoutMs} ms. The script may be missing or its JSON may be incomplete. Page title: {title}";
            throw new InvalidOperationException(detail, ex);
        }
        finally
        {
            try { await page.CloseAsync().ConfigureAwait(false); }
            catch { /* page cleanup must not hide the actual scrape result */ }
        }
    }


    /// <summary>
    /// Reads IMDb person biography from rendered public pages even when IMDb no longer
    /// publishes script#__NEXT_DATA__. The legacy loader requires that script.
    /// </summary>
    public async Task<string?> LoadPersonBiographyFromPageAsync(
        string imdbPersonId, CancellationToken cancellationToken = default)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(imdbPersonId ?? "", @"^nm\d+$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return null;

        var urls = new[]
        {
            $"https://www.imdb.com/name/{imdbPersonId}/bio/",
            $"https://www.imdb.com/name/{imdbPersonId}/"
        };

        string? lastError = null;
        foreach (var url in urls)
        {
            // Retry each public route once before falling back to the alternate route.
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                IPage? page = null;
                try
                {
                    await _browserLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        ObjectDisposedException.ThrowIf(_disposed, this);
                        await EnsureBrowserAsync().ConfigureAwait(false);
                        page = await _browser!.NewPageAsync().ConfigureAwait(false);
                    }
                    finally { _browserLock.Release(); }

                    await page.SetUserAgentAsync(UserAgent).ConfigureAwait(false);
                    await page.SetViewportAsync(new ViewPortOptions { Width = 1440, Height = 1000 }).ConfigureAwait(false);
                    var response = await page.GoToAsync(url, new NavigationOptions
                    {
                        WaitUntil = new[] { WaitUntilNavigation.DOMContentLoaded },
                        Timeout = NavigationTimeoutMs
                    }).ConfigureAwait(false);

                    cancellationToken.ThrowIfCancellationRequested();
                    if (response is not null && (int)response.Status >= 400)
                    {
                        lastError = $"IMDb returned HTTP {(int)response.Status} for {url}";
                        break;
                    }

                    try
                    {
                        await page.WaitForFunctionAsync(
                            @"() => {
                                const body = document.body?.innerText || '';
                                const scripts = Array.from(document.querySelectorAll('script'));
                                return /mini bio|biography/i.test(body) ||
                                       !!document.querySelector('[data-testid*=bio], [data-testid*=Bio]') ||
                                       scripts.some(x => /miniBios|miniBio|biography/i.test(x.textContent || ''));
                            }",
                            new WaitForFunctionOptions { Timeout = 12000 }).ConfigureAwait(false);
                    }
                    catch (WaitTaskTimeoutException) { }

                    cancellationToken.ThrowIfCancellationRequested();
                    var result = await page.EvaluateFunctionAsync<string>(
                        ImdbBiographyExtractor.Script, imdbPersonId).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();

                    if (!string.IsNullOrWhiteSpace(result)) return result.Trim();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    lastError = ex.GetBaseException().Message;
                    if (attempt < 2)
                        await Task.Delay(TimeSpan.FromMilliseconds(900 * attempt), cancellationToken).ConfigureAwait(false);
                    // After the second attempt, continue with the alternate public profile URL.
                }
                finally
                {
                    if (page is not null)
                    {
                        try { await page.CloseAsync().ConfigureAwait(false); } catch { }
                    }
                }
            }
        }
        if (!string.IsNullOrWhiteSpace(lastError))
            throw new InvalidOperationException("IMDb biography page could not be read: " + lastError);
        return null;
    }

    /// <summary>
    /// Reads identity-matched person portraits from NextData, Person JSON-LD, or the profile hero.
    /// Generic page metadata is not accepted as a person portrait.
    /// </summary>
    // Resolve both identity fields from a single IMDb profile navigation.
    // The two extractors are identity-checked independently on the same page.
    public async Task<(string? Name, string? Photo)> LoadPersonIdentityAsync(
        string imdbPersonId, CancellationToken cancellationToken = default)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(imdbPersonId ?? "", @"^nm\d+$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return (null, null);
        IPage page;
        await _browserLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await EnsureBrowserAsync().ConfigureAwait(false);
            page = await _browser!.NewPageAsync().ConfigureAwait(false);
        }
        finally { _browserLock.Release(); }
        try
        {
            await page.SetUserAgentAsync(UserAgent).ConfigureAwait(false);
            var response = await page.GoToAsync($"https://www.imdb.com/name/{imdbPersonId}/",
                new NavigationOptions { WaitUntil = new[] { WaitUntilNavigation.DOMContentLoaded }, Timeout = NavigationTimeoutMs })
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (response is not null && (int)response.Status >= 400) return (null, null);
            string? name = null, photo = null;
            try { name = await page.EvaluateFunctionAsync<string>(ImdbPersonNameExtractor.Script, imdbPersonId).ConfigureAwait(false); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
            try { photo = await page.EvaluateFunctionAsync<string>(ImdbPersonImageExtractor.Script, imdbPersonId).ConfigureAwait(false); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
            return (name, photo);
        }
        finally { try { await page.CloseAsync().ConfigureAwait(false); } catch { } }
    }

    /// <summary>
    /// One network navigation for IMDb profile photo, name, personal facts and biography.
    /// No second navigation or retry is performed by automatic preview enrichment.
    /// </summary>
    public async Task<(string? Name, string? Photo, string? Biography, string? NextDataJson)> LoadPersonSnapshotAsync(
        string imdbPersonId, CancellationToken cancellationToken = default)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(imdbPersonId ?? "", @"^nm\d+$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return (null, null, null, null);
        IPage page;
        await _browserLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await EnsureBrowserAsync().ConfigureAwait(false);
            page = await _browser!.NewPageAsync().ConfigureAwait(false);
        }
        finally { _browserLock.Release(); }
        try
        {
            await page.SetUserAgentAsync(UserAgent).ConfigureAwait(false);
            await page.SetViewportAsync(new ViewPortOptions { Width = 1440, Height = 1000 }).ConfigureAwait(false);
            var response = await page.GoToAsync($"https://www.imdb.com/name/{imdbPersonId}/",
                new NavigationOptions { WaitUntil = new[] { WaitUntilNavigation.DOMContentLoaded }, Timeout = NavigationTimeoutMs })
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (response is not null && (int)response.Status >= 400)
                throw new InvalidOperationException($"IMDb profile returned HTTP {(int)response.Status}.");
            // A generic h1 or JSON script is not evidence that this IMDb person's
            // profile data is loaded. Wait for a parsed, identity-matched NextData
            // payload from THIS navigation; never open the profile a second time.
            try
            {
                await page.WaitForFunctionAsync(
                    @"(expectedId) => {
                        const node = document.querySelector('script#__NEXT_DATA__');
                        if (!node || !node.textContent) return false;
                        try {
                            const props = JSON.parse(node.textContent)?.props?.pageProps;
                            if (!props) return false;
                            const id = props.nmconst || props.aboveTheFold?.id || props.mainColumnData?.id;
                            if ((id || '').toLowerCase() !== expectedId.toLowerCase()) return false;
                            return !!(props.mainColumnData || props.aboveTheFold);
                        } catch { return false; }
                    }",
                    new WaitForFunctionOptions { Timeout = 14000 }, imdbPersonId)
                    .ConfigureAwait(false);
            }
            catch (WaitTaskTimeoutException)
            {
                // A missing/blocked NextData payload can still leave a usable DOM
                // photo or name. Keep those, but report missing personal facts.
            }
            cancellationToken.ThrowIfCancellationRequested();
            string? name = null, photo = null, biography = null, json = null;
            try { name = await page.EvaluateFunctionAsync<string>(ImdbPersonNameExtractor.Script, imdbPersonId).ConfigureAwait(false); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
            try { photo = await page.EvaluateFunctionAsync<string>(ImdbPersonImageExtractor.Script, imdbPersonId).ConfigureAwait(false); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
            try { biography = await page.EvaluateFunctionAsync<string>(ImdbBiographyExtractor.Script, imdbPersonId).ConfigureAwait(false); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
            try { json = await page.EvaluateExpressionAsync<string>(
                "document.querySelector('script#__NEXT_DATA__')?.textContent || ''").ConfigureAwait(false); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(json))
            {
                // Never populate facts from a mismatched or incomplete IMDb payload.
                try
                {
                    using var profileDoc = JsonDocument.Parse(json);
                    var pageProps = profileDoc.RootElement.GetProperty("props").GetProperty("pageProps");
                    var resolvedId = pageProps.TryGetProperty("nmconst", out var idNode) &&
                        idNode.ValueKind == JsonValueKind.String ? idNode.GetString() : null;
                    if (string.IsNullOrWhiteSpace(resolvedId) ||
                        !string.Equals(resolvedId, imdbPersonId, StringComparison.OrdinalIgnoreCase))
                        json = null;
                    else if (string.IsNullOrWhiteSpace(biography))
                    {
                        // Reliable fallback from the SAME identity-verified NextData payload.
                        // No extra IMDb navigation is needed when the browser-side extractor
                        // fails to recognize a newly introduced biography section.
                        biography = ReadPersonBiographyFromNextData(pageProps, imdbPersonId);
                    }
                }
                catch (JsonException) { json = null; }
                catch (KeyNotFoundException) { json = null; }
                catch (InvalidOperationException) { json = null; }
            }
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(photo) &&
                string.IsNullOrWhiteSpace(biography) && string.IsNullOrWhiteSpace(json))
            {
                var title = await SafeGetTitleAsync(page).ConfigureAwait(false);
                throw new InvalidOperationException($"IMDb profile loaded but no person data was extracted. Page title: {title}");
            }
            return (name, photo, biography, json);
        }
        finally { try { await page.CloseAsync().ConfigureAwait(false); } catch { } }
    }

    /// <summary>
    /// Reads only a biography explicitly attached to this person in the original
    /// __NEXT_DATA__ payload. Does not use film plots or SEO snippets.
    /// </summary>
    internal static string? ReadPersonBiographyFromNextData(JsonElement pageProps, string expectedId)
    {
        foreach (var key in new[] { "aboveTheFold", "mainColumnData", "aboveTheFoldData" })
        {
            if (!pageProps.TryGetProperty(key, out var data) || data.ValueKind != JsonValueKind.Object)
                continue;
            if (!data.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String ||
                !string.Equals(id.GetString(), expectedId, StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (var bioKey in new[] { "bio", "miniBio", "biography" })
            {
                if (!data.TryGetProperty(bioKey, out var bio) || bio.ValueKind != JsonValueKind.Object)
                    continue;
                // IMDb currently stores it as bio.text.plainText; retain support for
                // versions that have bio.plainText directly.
                if (bio.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.Object &&
                    text.TryGetProperty("plainText", out var plain) && plain.ValueKind == JsonValueKind.String)
                {
                    var value = plain.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(value) && value.Length >= 60) return value;
                }
                if (bio.TryGetProperty("plainText", out var direct) && direct.ValueKind == JsonValueKind.String)
                {
                    var value = direct.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(value) && value.Length >= 60) return value;
                }
            }
        }
        return null;
    }

    public Task<string?> LoadPersonImageFromMetadataAsync(string imdbPersonId, CancellationToken cancellationToken) =>
        LoadPersonValueAsync(imdbPersonId, ImdbPersonImageExtractor.Script, cancellationToken);

    public Task<string?> LoadPersonNameAsync(string imdbPersonId, CancellationToken cancellationToken) =>
        LoadPersonValueAsync(imdbPersonId, ImdbPersonNameExtractor.Script, cancellationToken);

    private async Task<string?> LoadPersonValueAsync(string imdbPersonId, string script, CancellationToken cancellationToken)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(imdbPersonId, @"^nm\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return null;

        IPage page;
        await _browserLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await EnsureBrowserAsync().ConfigureAwait(false);
            page = await _browser!.NewPageAsync().ConfigureAwait(false);
        }
        finally { _browserLock.Release(); }

        try
        {
            await page.SetUserAgentAsync(UserAgent).ConfigureAwait(false);
            var response = await page.GoToAsync($"https://www.imdb.com/name/{imdbPersonId}/",
                new NavigationOptions { WaitUntil = new[] { WaitUntilNavigation.DOMContentLoaded }, Timeout = NavigationTimeoutMs })
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (response is not null && (int)response.Status >= 400) return null;
            try
            {
                await page.WaitForFunctionAsync(
                    script,
                    new WaitForFunctionOptions { Timeout = 12000 }, imdbPersonId).ConfigureAwait(false);
            }
            catch (WaitTaskTimeoutException) { }
            cancellationToken.ThrowIfCancellationRequested();
            var image = await page.EvaluateFunctionAsync<string>(script, imdbPersonId).ConfigureAwait(false);
            return image;
        }
        finally
        {
            try { await page.CloseAsync().ConfigureAwait(false); } catch { }
        }
    }

    private async Task EnsureBrowserAsync()
    {
        if (_browser is not null && _browser.IsConnected)
            return;

        await FetcherLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_browserDownloaded)
            {
                await Fetcher.DownloadAsync().ConfigureAwait(false);
                _browserDownloaded = true;
            }
        }
        finally
        {
            FetcherLock.Release();
        }

        _browser = await Puppeteer.LaunchAsync(new LaunchOptions
        {
            Headless = true,
            Args = new[]
            {
                "--disable-blink-features=AutomationControlled",
                "--disable-dev-shm-usage",
                "--disable-gpu"
            }
        }).ConfigureAwait(false);
    }

    private static async Task<string> SafeGetTitleAsync(IPage page)
    {
        try { return await page.GetTitleAsync().ConfigureAwait(false) ?? ""; }
        catch { return ""; }
    }

    private static async Task<string> SafeGetBodyTextAsync(IPage page)
    {
        try
        {
            return await page.EvaluateExpressionAsync<string>(
                "document.body?.innerText?.slice(0, 4000) ?? ''").ConfigureAwait(false) ?? "";
        }
        catch { return ""; }
    }

    public async ValueTask DisposeAsync()
    {
        await _browserLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;
            if (_browser is not null)
            {
                try { await _browser.CloseAsync().ConfigureAwait(false); } catch { }
                await _browser.DisposeAsync().ConfigureAwait(false);
                _browser = null;
            }
        }
        finally
        {
            _browserLock.Release();
        }
    }
}

public sealed record ImdbNextDataPage(
    string PageKey,
    string Url,
    int HttpStatus,
    string Json,
    JsonDocument Document,
    string PageTitle) : IDisposable
{
    public string? KeywordLinksJson { get; init; }
    public int? TopRank { get; init; }
    public string? AwardSummaryText { get; init; }
    public void Dispose() => Document.Dispose();
}
