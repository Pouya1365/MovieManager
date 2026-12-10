using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Providers;

/// <summary>
/// Reads the publicly accessible IMDb Top 250 chart for preview purposes.
/// It does not bypass authentication, CAPTCHAs, robots restrictions or rate limits,
/// and it never writes to the application database.
/// </summary>
public sealed class ImdbTop250PreviewService
{
    private static readonly Uri ChartUri = new("https://www.imdb.com/chart/top/");
    private readonly HttpClient _http;

    public ImdbTop250PreviewService(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
    }

    public async Task<ImdbTop250Preview> GetPreviewAsync(CancellationToken ct = default)
    {
        var warnings = new List<string>();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ChartUri);
            request.Headers.UserAgent.ParseAdd("MovieManager/1.0 (personal media catalog)");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new HttpRequestException("IMDb rate-limited the request. Try again later.", null, response.StatusCode);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                throw new HttpRequestException("IMDb denied access. MovieManager will not attempt to bypass access controls.", null, response.StatusCode);
            response.EnsureSuccessStatusCode();

            var html = await response.Content.ReadAsStringAsync(ct);
            if (html.Length > 12_000_000)
                throw new InvalidDataException("IMDb chart response exceeded the 12 MB safety limit.");

            var entries = ParseEntries(html);
            if (entries.Count == 0)
                warnings.Add("IMDb did not expose a supported chart data structure. No entries were fabricated.");
            else if (entries.Count != 250)
                warnings.Add($"IMDb returned {entries.Count} parseable entries rather than 250. Review the list before importing.");

            return new ImdbTop250Preview { Entries = entries, Warnings = warnings };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException)
        {
            warnings.Add(ex.Message);
            return new ImdbTop250Preview { Entries = [], Warnings = warnings };
        }
    }

    private static IReadOnlyList<ImdbTop250EntryPreview> ParseEntries(string html)
    {
        var result = new List<ImdbTop250EntryPreview>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // IMDb currently publishes chart data in JSON-LD/embedded JSON. Parse JSON-LD first.
        var scripts = Regex.Matches(html,
            "<script[^>]*type=[\\\"']application/ld\\+json[\\\"'][^>]*>(.*?)</script>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        foreach (Match script in scripts)
        {
            try
            {
                using var doc = JsonDocument.Parse(WebUtility.HtmlDecode(script.Groups[1].Value));
                WalkJson(doc.RootElement, result, seen);
            }
            catch (JsonException) { }
        }

        // Fallback for chart pages whose list is embedded as ordinary anchor markup.
        if (result.Count == 0)
        {
            var anchors = Regex.Matches(html,
                "<a[^>]+href=[\\\"']/?title/(tt[0-9]{5,12})/?[^\\\"']*[\\\"'][^>]*>(.*?)</a>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            foreach (Match anchor in anchors)
            {
                var id = anchor.Groups[1].Value.ToLowerInvariant();
                if (!seen.Add(id)) continue;
                var title = WebUtility.HtmlDecode(Regex.Replace(anchor.Groups[2].Value, "<.*?>", " "));
                title = Regex.Replace(title, @"\s+", " ").Trim();
                if (title.Length == 0) continue;
                result.Add(new ImdbTop250EntryPreview(result.Count + 1, id, title, null, null, null,
                    $"https://www.imdb.com/title/{id}/"));
                if (result.Count == 250) break;
            }
        }

        return result.OrderBy(x => x.Rank).Take(250).ToArray();
    }

    private static void WalkJson(JsonElement node, List<ImdbTop250EntryPreview> result, HashSet<string> seen)
    {
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in node.EnumerateArray()) WalkJson(child, result, seen);
            return;
        }
        if (node.ValueKind != JsonValueKind.Object) return;

        if (node.TryGetProperty("itemListElement", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in list.EnumerateArray())
            {
                var item = element;
                var position = ReadInt(element, "position") ?? result.Count + 1;
                if (element.TryGetProperty("item", out var nested)) item = nested;
                var url = ReadString(item, "url") ?? ReadString(element, "url");
                var id = ExtractImdbId(url) ?? ExtractImdbId(ReadString(item, "@id"));
                var title = ReadString(item, "name");
                if (id is null || string.IsNullOrWhiteSpace(title) || !seen.Add(id)) continue;
                var aggregate = item.TryGetProperty("aggregateRating", out var rating) ? rating : default;
                result.Add(new ImdbTop250EntryPreview(
                    position, id, title.Trim(), ReadYear(item),
                    ReadDouble(aggregate, "ratingValue"), ReadInt(aggregate, "ratingCount") ?? ReadInt(aggregate, "reviewCount"),
                    $"https://www.imdb.com/title/{id}/"));
            }
        }

        foreach (var property in node.EnumerateObject())
            if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                WalkJson(property.Value, result, seen);
    }

    private static string? ReadString(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static int? ReadInt(JsonElement node, string name)
    {
        if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(name, out var value)) return null;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number :
            int.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number) ? number : null;
    }

    private static double? ReadDouble(JsonElement node, string name)
    {
        if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(name, out var value)) return null;
        return double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    private static int? ReadYear(JsonElement node)
    {
        var date = ReadString(node, "datePublished");
        return date is { Length: >= 4 } && int.TryParse(date[..4], out var year) ? year : null;
    }

    private static string? ExtractImdbId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var match = Regex.Match(value, @"tt[0-9]{5,12}", RegexOptions.IgnoreCase);
        return match.Success ? match.Value.ToLowerInvariant() : null;
    }
}
