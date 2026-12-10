using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Providers;

public abstract class PublicPageMetadataScraper
{
    private readonly HttpClient _http;

    protected PublicPageMetadataScraper(HttpClient http) => _http = http;

    protected async Task<(string Html, JsonElement JsonLd)> FetchJsonLdAsync(
        Uri uri, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("MovieManager/1.0 (personal media catalog; contact: local-user)");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new HttpRequestException("The provider rate-limited this request. Try again later.", null, response.StatusCode);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            throw new HttpRequestException("The provider denied access. No access-control bypass is attempted.", null, response.StatusCode);
        response.EnsureSuccessStatusCode();

        var html = await response.Content.ReadAsStringAsync(cancellationToken);
        if (html.Length > 8_000_000)
            throw new InvalidOperationException("Provider page is larger than the allowed 8 MB parsing limit.");

        var matches = Regex.Matches(html,
            """<script[^>]*type=["']application/ld\+json["'][^>]*>(.*?)</script>""",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        foreach (Match match in matches)
        {
            var jsonText = WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
            try
            {
                using var document = JsonDocument.Parse(jsonText);
                var found = FindMovieNode(document.RootElement);
                if (found.ValueKind != JsonValueKind.Undefined)
                    return (html, found.Clone());
            }
            catch (JsonException) { }
        }

        return (html, default);
    }

    private static JsonElement FindMovieNode(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
            {
                var found = FindMovieNode(child);
                if (found.ValueKind != JsonValueKind.Undefined) return found;
            }
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            var type = element.TryGetProperty("@type", out var typeElement)
                ? typeElement.ValueKind == JsonValueKind.String ? typeElement.GetString()
                  : typeElement.ValueKind == JsonValueKind.Array
                    ? string.Join(",", typeElement.EnumerateArray().Select(x => x.GetString())) : null
                : null;

            if (type?.Contains("Movie", StringComparison.OrdinalIgnoreCase) == true)
                return element;

            if (element.TryGetProperty("@graph", out var graph))
                return FindMovieNode(graph);
        }

        return default;
    }

    protected static string? JsonString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.String) return value.GetString();
        if (value.ValueKind == JsonValueKind.Number) return value.ToString();
        if (value.ValueKind == JsonValueKind.Array)
            return string.Join(", ", value.EnumerateArray().Select(x =>
                x.ValueKind == JsonValueKind.String ? x.GetString() : x.ToString()));
        if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("url", out var url))
            return url.GetString();
        return null;
    }

    protected static double? JsonDouble(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;

        if (element.TryGetProperty(property, out var value))
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number))
                return number;
            if (double.TryParse(value.ToString(), System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out number))
                return number;
        }

        if (element.TryGetProperty("aggregateRating", out var aggregate) &&
            aggregate.ValueKind == JsonValueKind.Object &&
            aggregate.TryGetProperty(property, out var aggregateValue))
        {
            if (aggregateValue.ValueKind == JsonValueKind.Number && aggregateValue.TryGetDouble(out var number))
                return number;
            if (double.TryParse(aggregateValue.ToString(), System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out number))
                return number;
        }

        return null;
    }

    protected static string? MetaContent(string html, string key)
    {
        var escaped = Regex.Escape(key);
        var patterns = new[]
        {
            $"""<meta[^>]*(?:property|name)=["']{escaped}["'][^>]*content=["']([^"']*)["'][^>]*>""",
            $"""<meta[^>]*content=["']([^"']*)["'][^>]*(?:property|name)=["']{escaped}["'][^>]*>"""
        };
        foreach (var pattern in patterns)
        {
            var match = Regex.Match(html, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (match.Success) return WebUtility.HtmlDecode(match.Groups[1].Value);
        }
        return null;
    }

    protected static int? JsonInt(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;

        var parsed = 0;
        if (element.TryGetProperty(property, out var value) &&
            int.TryParse(value.ToString(), out parsed))
            return parsed;

        if (element.TryGetProperty("aggregateRating", out var aggregate) &&
            aggregate.ValueKind == JsonValueKind.Object &&
            aggregate.TryGetProperty(property, out var aggregateValue) &&
            int.TryParse(aggregateValue.ToString(), out parsed))
            return parsed;

        return null;
    }

    protected static IReadOnlyList<ExternalPersonCredit> ReadPersonCredits(
        JsonElement movieNode, string property, string creditType, string provider)
    {
        if (movieNode.ValueKind != JsonValueKind.Object ||
            !movieNode.TryGetProperty(property, out var value))
            return [];

        var people = value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().ToList()
            : new List<JsonElement> { value };

        var result = new List<ExternalPersonCredit>();
        foreach (var person in people)
        {
            string? name = null;
            string? url = null;
            string? personId = null;

            if (person.ValueKind == JsonValueKind.String)
            {
                name = person.GetString();
            }
            else if (person.ValueKind == JsonValueKind.Object)
            {
                name = JsonString(person, "name");
                url = JsonString(person, "url");
                if (!string.IsNullOrWhiteSpace(url))
                {
                    var match = Regex.Match(url, @"/(?:name)/(nm\d{5,12})", RegexOptions.IgnoreCase);
                    if (match.Success) personId = match.Groups[1].Value.ToLowerInvariant();
                }
            }

            if (string.IsNullOrWhiteSpace(name)) continue;

            result.Add(new ExternalPersonCredit(
                name.Trim(), personId, creditType, null,
                result.Count + 1, url, provider));
        }

        return result;
    }

    protected static int? ParseRuntimeMinutes(string? duration)
    {
        if (string.IsNullOrWhiteSpace(duration)) return null;
        var match = Regex.Match(duration, @"PT(?:(\d+)H)?(?:(\d+)M)?", RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        var hours = match.Groups[1].Success ? int.Parse(match.Groups[1].Value) : 0;
        var minutes = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 0;
        return hours * 60 + minutes;
    }
}

