using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using MovieManager.Modules.Metadata.Models;
using MovieManager.Modules.Metadata.Providers;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>
/// Reads publicly exposed, structured awards data from IMDb for user review.
/// It does not bypass access controls and never writes to the database.
/// IMDb may not expose complete award counts in structured data; unknown values remain null.
/// </summary>
public sealed class MovieAwardsPreviewService
{
    private readonly HttpClient _http;

    public MovieAwardsPreviewService(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("MovieManager/1.0 (personal media catalog)");
        if (!_http.DefaultRequestHeaders.Accept.Any())
            _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
    }

    public async Task<MovieAwardsPreview> FetchAsync(string imdbId, CancellationToken ct = default)
    {
        if (!Regex.IsMatch(imdbId ?? "", @"^tt\d{5,12}$", RegexOptions.IgnoreCase))
            throw new ArgumentException("IMDb ID must look like tt1234567.", nameof(imdbId));

        var normalizedId = imdbId.ToLowerInvariant();
        var url = $"https://www.imdb.com/title/{normalizedId}/awards/";
        // Use the same Chromium-backed __NEXT_DATA__ loader as other IMDb pages.
        // Direct HttpClient responses can be a reduced/challenge page without awards.
        string html;
        string? awardSummaryText = null;
        Exception? browserError = null;
        try
        {
            await using var browser = new ImdbNextDataBrowser();
            using var page = await browser.LoadAsync(url, "awards", ct).ConfigureAwait(false);
            html = page.Json;
            awardSummaryText = page.AwardSummaryText;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            browserError = ex;
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                throw new HttpRequestException("IMDb denied access to the public awards page.", browserError, response.StatusCode);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new HttpRequestException("IMDb rate-limited the awards request.", browserError, response.StatusCode);
            response.EnsureSuccessStatusCode();
            html = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (html.Length > 8_000_000)
                throw new InvalidOperationException("IMDb awards page exceeded the 8 MB parsing limit.");
        }

        var items = ExtractNextPageAwards(html);
        if (items.Count == 0) items = ExtractStructuredAwards(html);
        var warnings = new List<string>();
        if (items.Count == 0)
            warnings.Add("No structured award records were exposed by IMDb on this page. The page may display awards in client-rendered content; no records were guessed.");
        using var summaryDocument = ReadNextPageDocument(html);
        var summary = summaryDocument is null ? new MovieAwardCounters(null, null, null, null)
            : MovieAwardCountersService.Parse(summaryDocument.RootElement);
        var (wins, nominations) = ExtractNextPageCounts(html);
        wins = summary.TotalWins ?? wins;
        nominations = summary.TotalNominations ?? nominations;
        // The awards header can expose counts even when NextData contains rows only.
        var header = Regex.Match(awardSummaryText ?? "", @"(?im)^[ \t]*(\d+)[ \t]+wins?[ \t]*(?:&|and|·)[ \t]*(\d+)[ \t]+nominations?(?:[ \t]+total)?[ \t]*\r?$" );
        if (header.Success)
        {
            if (int.TryParse(header.Groups[1].Value, out var headerWins)) wins ??= headerWins;
            if (int.TryParse(header.Groups[2].Value, out var headerNominations)) nominations ??= headerNominations;
        }
        // Only look for rendered count labels in actual HTML, never in arbitrary raw JSON.
        if (!html.TrimStart().StartsWith("{", StringComparison.Ordinal) && (wins is null || nominations is null))
        {
            var explicitCounts = ExtractExplicitCounts(html);
            wins ??= explicitCounts.Wins;
            nominations ??= explicitCounts.Nominations;
        }
        if (wins is null || nominations is null)
            warnings.Add("IMDb did not expose complete award totals; missing values were not guessed.");
        return new MovieAwardsPreview
        {
            ImdbId = normalizedId,
            Items = items,
            Wins = wins,
            Nominations = nominations,
            OscarWins = summary.OscarWins,
            OscarNominations = summary.OscarNominations,
            SourceUrl = url,
            Warnings = warnings,
            RetrievedUtc = DateTime.UtcNow
        };
    }

    // IMDb's Next.js page payload contains complete award rows under
    // props.pageProps.contentData.categories[].section.items[].
    // Parse the embedded JSON rather than scraping rendered labels.
    private static JsonDocument? ReadNextPageDocument(string html)
    {
        // Chromium returns the script JSON directly, without an HTML wrapper.
        if (html.TrimStart().StartsWith("{", StringComparison.Ordinal))
        {
            try
            {
                var direct = JsonDocument.Parse(html);
                if (TryContentData(direct.RootElement, out _)) return direct;
                direct.Dispose();
            }
            catch (JsonException) { }
        }
        foreach (Match script in Regex.Matches(html, @"<script\b[^>]*>(.*?)</script\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            var payload = script.Groups[1].Value.Trim();
            if (!payload.StartsWith("{", StringComparison.Ordinal) ||
                !payload.Contains("\"pageProps\"", StringComparison.Ordinal) ||
                !payload.Contains("\"contentData\"", StringComparison.Ordinal)) continue;
            try
            {
                var doc = JsonDocument.Parse(payload);
                if (TryContentData(doc.RootElement, out _)) return doc;
                doc.Dispose();
            }
            catch (JsonException) { }
        }
        return null;
    }

    private static bool TryContentData(JsonElement root, out JsonElement content)
    {
        content = default;
        return TryObject(root, "props", out var props) &&
            TryObject(props, "pageProps", out var page) &&
            TryObject(page, "contentData", out content);
    }

    private static bool TryObject(JsonElement parent, string name, out JsonElement child)
    {
        child = default;
        return parent.ValueKind == JsonValueKind.Object &&
            parent.TryGetProperty(name, out child) && child.ValueKind == JsonValueKind.Object;
    }

    private static string? NestedString(JsonElement obj, string first, string second) =>
        TryObject(obj, first, out var nested) ? ReadString(nested, second) : null;

    private static List<MovieAwardItemPreview> ExtractNextPageAwards(string html)
    {
        using var doc = ReadNextPageDocument(html);
        var results = new List<MovieAwardItemPreview>();
        if (doc is null || !TryContentData(doc.RootElement, out var content) ||
            !content.TryGetProperty("categories", out var categories) || categories.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var group in categories.EnumerateArray())
        {
            var organization = ReadString(group, "name");
            if (!TryObject(group, "section", out var section) ||
                !section.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in items.EnumerateArray())
            {
                var awardName = ReadString(item, "rowSubTitle");
                var rowTitle = ReadString(item, "rowTitle") ?? "";
                var yearMatch = Regex.Match(rowTitle, @"\b(?:19|20)\d{2}\b");
                var year = yearMatch.Success ? yearMatch.Value : null;
                bool? isWinner = Regex.IsMatch(rowTitle, @"\bWinner\b", RegexOptions.IgnoreCase) ? true :
                    Regex.IsMatch(rowTitle, @"\bNominee\b", RegexOptions.IgnoreCase) ? false : null;
                string? category = null;
                if (item.TryGetProperty("listContent", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in list.EnumerateArray())
                        if (ReadString(entry, "className") == "awardCategoryName")
                        { category = ReadString(entry, "text"); }
                }
                var recipients = new List<string>();
                if (item.TryGetProperty("subListContent", out var people) && people.ValueKind == JsonValueKind.Array)
                    foreach (var person in people.EnumerateArray())
                    {
                        var name = ReadString(person, "text");
                        if (!string.IsNullOrWhiteSpace(name)) recipients.Add(name);
                    }
                var recipient = recipients.Count == 0 ? null : string.Join(", ", recipients);
                var label = !string.IsNullOrWhiteSpace(awardName) ? awardName : organization;
                if (string.IsNullOrWhiteSpace(label)) continue;
                var rankMatch = Regex.Match(rowTitle, @"\b(\d+)(?:st|nd|rd|th)\s+Place\b", RegexOptions.IgnoreCase);
                int? rank = isWinner == true ? 1 : rankMatch.Success && int.TryParse(rankMatch.Groups[1].Value, out var r) ? r : null;
                if (rank > 1) isWinner = false;
                var sourceNominationId = ReadString(item, "id");
                var nominationDetail = WebUtility.HtmlDecode(NestedString(item, "awardMetaData", "awardNotes"));
                if (string.IsNullOrWhiteSpace(nominationDetail)) nominationDetail = null;
                results.Add(new MovieAwardItemPreview(label, organization, category, year, recipient, isWinner, "IMDb",
                    NominationDetail: nominationDetail, SourceNominationId: sourceNominationId, Rank: rank));
            }
        }
        return results;
    }

    private static (int? Wins, int? Nominations) ExtractNextPageCounts(string html)
    {
        using var doc = ReadNextPageDocument(html);
        if (doc is null || !TryContentData(doc.RootElement, out var content) ||
            !TryObject(content, "data", out var data) || !TryObject(data, "title", out var title))
            return (null, null);
        static int? Count(JsonElement parent, string key) =>
            TryObject(parent, key, out var obj) && obj.TryGetProperty("total", out var total) &&
            total.ValueKind == JsonValueKind.Number && total.TryGetInt32(out var number) && number >= 0 ? number : null;
        return (Count(title, "wins"), Count(title, "nominationsExcludeWins"));
    }

    private static List<MovieAwardItemPreview> ExtractStructuredAwards(string html)
    {
        var results = new List<MovieAwardItemPreview>();
        var matches = Regex.Matches(html,
            "<script[^>]*type=[\\\"']application/ld\\+json[\\\"'][^>]*>(.*?)</script>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        foreach (Match match in matches)
        {
            var json = WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
            try
            {
                using var doc = JsonDocument.Parse(json);
                Visit(doc.RootElement, results);
            }
            catch (JsonException) { }
        }

        return results
            .GroupBy(x => $"{x.Year}|{x.AwardOrganization}|{x.Category}|{x.Recipient}|{x.AwardText}", StringComparer.OrdinalIgnoreCase)
            .Select(x => x.First()).ToList();
    }

    private static void Visit(JsonElement element, List<MovieAwardItemPreview> results)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray()) Visit(child, results);
            return;
        }
        if (element.ValueKind != JsonValueKind.Object) return;

        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals("award", StringComparison.OrdinalIgnoreCase) ||
                property.Name.Equals("awards", StringComparison.OrdinalIgnoreCase))
            {
                AddAwardValue(property.Value, results);
            }
            else if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                Visit(property.Value, results);
            }
        }
    }

    private static void AddAwardValue(JsonElement value, List<MovieAwardItemPreview> results)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray()) AddAwardValue(item, results);
            return;
        }
        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString()?.Trim();
            if (!string.IsNullOrWhiteSpace(text))
                results.Add(new MovieAwardItemPreview(text, null, null, null, null, null, "IMDb"));
            return;
        }
        if (value.ValueKind != JsonValueKind.Object) return;

        var textValue = ReadString(value, "name") ?? ReadString(value, "description") ?? ReadString(value, "award");
        var organization = ReadString(value, "organization") ?? ReadString(value, "awardingBody");
        var category = ReadString(value, "category");
        var year = ReadString(value, "year");
        var recipient = ReadString(value, "recipient") ?? ReadString(value, "winner");
        var outcomeText = ReadString(value, "outcome") ?? ReadString(value, "result");
        bool? winner = outcomeText is null ? null : outcomeText.Contains("win", StringComparison.OrdinalIgnoreCase)
            ? true : outcomeText.Contains("nom", StringComparison.OrdinalIgnoreCase) ? false : null;
        if (!string.IsNullOrWhiteSpace(textValue) || !string.IsNullOrWhiteSpace(organization))
            results.Add(new MovieAwardItemPreview(textValue ?? organization!, organization, category, year, recipient, winner, "IMDb"));
    }

    private static (int? Wins, int? Nominations) ExtractExplicitCounts(string html)
    {
        // Only accept explicit, clearly labelled count metadata; never infer totals from award cards.
        var text = WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " "));
        var match = Regex.Match(text, @"(?i)\b(\d+)\s+wins?\s*(?:&|and|·)\s*(\d+)\s+nominations?\b");
        return match.Success && int.TryParse(match.Groups[1].Value, out var wins) &&
            int.TryParse(match.Groups[2].Value, out var nominations) ? (wins, nominations) : (null, null);
    }

    private static int? ReadCount(string text, string pattern)
    {
        var match = Regex.Match(text, pattern);
        return match.Success && int.TryParse(match.Groups[1].Value, out var value) ? value : null;
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() : null;
}
