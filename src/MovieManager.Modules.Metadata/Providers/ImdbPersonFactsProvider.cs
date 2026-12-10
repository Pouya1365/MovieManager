using System.Text.Json;
using System.Text.RegularExpressions;

namespace MovieManager.Modules.Metadata.Providers;

// Reads the same IMDb person fields as Scrapping/BornExtractor, DeathExtractor
// and PersonGeneralInfoExtractor, with guarded fallbacks for minor payload changes.
public sealed record ImdbPersonFacts(string? BirthDate, string? BirthPlace,
    string? DeathDate, string? DeathPlace, string? Height, string? DeathCause);

public static class ImdbPersonFactsProvider
{
    public static async Task<ImdbPersonFacts> GetAsync(string personId,
        ImdbNextDataBrowser browser, CancellationToken cancellationToken)
    {
        if (!Regex.IsMatch(personId ?? "", @"^nm\d+$", RegexOptions.IgnoreCase))
            return new(null, null, null, null, null, null);

        using var page = await browser.LoadAsync($"https://www.imdb.com/name/{personId}/", "person-facts", cancellationToken);
        return Parse(page.Document.RootElement);
    }

    public static ImdbPersonFacts Parse(JsonElement root)
    {
        // Current IMDb name pages place personal details under mainColumnData,
        // while the headline data and biography are under aboveTheFold.
        // Do not confuse image.height (pixels) with a person's height.
        var pageProps = At(root, "props", "pageProps");
        var main = At(pageProps, "mainColumnData");
        var above = At(pageProps, "aboveTheFold");
        var content = At(pageProps, "contentData");
        var metadata = At(content, "entityMetadata");
        var name = At(content, "data", "name");

        var birthDate = Text(At(above, "birthDate", "date"))
            ?? DateFromComponents(At(main, "birthDate", "dateComponents"))
            ?? Text(At(metadata, "birthDate", "date"))
            ?? FindTextByPath(root, "birthDate", "date");
        var birthPlace = Text(At(main, "birthLocation", "text"))
            ?? Text(At(main, "birthLocation", "displayableProperty", "value", "plainText"))
            ?? Text(At(name, "birthLocation", "text"))
            ?? FindTextByPath(root, "birthLocation", "text");
        var deathDate = Text(At(above, "deathDate", "date"))
            ?? DateFromComponents(At(main, "deathDate", "dateComponents"))
            ?? Text(At(metadata, "deathDate", "date"))
            ?? FindTextByPath(root, "deathDate", "date");
        var deathPlace = Text(At(main, "deathLocation", "text"))
            ?? Text(At(name, "deathLocation", "text"))
            ?? FindTextByPath(root, "deathLocation", "text");
        var deathCause = FindExplicitDeathCause(main) ?? FindExplicitDeathCause(content);
        var height = Text(At(main, "height", "displayableProperty", "value", "plainText"))
            ?? Text(At(metadata, "data", "name", "height", "displayableProperty", "value", "plainText"))
            ?? Text(At(name, "height", "displayableProperty", "value", "plainText"))
            ?? FindTextByPath(root, "height", "displayableProperty", "value", "plainText");

        return new ImdbPersonFacts(birthDate, birthPlace, deathDate, deathPlace,
            NormalizePersonHeight(height), deathCause);
    }

    // IMDb can return 5′ 4½″ (1.64 m). Take the metric PERSON measurement,
    // never image.width / image.height (which are pixel counts).
    private static string? NormalizePersonHeight(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var metric = Regex.Match(raw,
            @"\(?\s*(?<meters>\d+(?:[.,]\d+)?)\s*m\s*\)", RegexOptions.IgnoreCase);
        if (!metric.Success)
            metric = Regex.Match(raw, @"^(?<meters>\d+[.,]\d+)\s*m$", RegexOptions.IgnoreCase);
        if (metric.Success && double.TryParse(metric.Groups["meters"].Value.Replace(',', '.'),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var meters) && meters is >= 0.4 and <= 3)
            return $"{Math.Round(meters * 100, MidpointRounding.AwayFromZero):0} cm";

        // If IMDb already presents centimeters (or only imperial units), retain the
        // explicitly labeled source measurement instead of guessing a conversion.
        return raw.Trim();
    }

    private static string? DateFromComponents(JsonElement components)
    {
        var y = At(components, "year");
        var m = At(components, "month");
        var d = At(components, "day");
        if (y.ValueKind != JsonValueKind.Number || m.ValueKind != JsonValueKind.Number ||
            d.ValueKind != JsonValueKind.Number || !y.TryGetInt32(out var year) ||
            !m.TryGetInt32(out var month) || !d.TryGetInt32(out var day)) return null;
        return year is >= 1 and <= 9999 && month is >= 1 and <= 12 && day is >= 1 and <= 31
            ? $"{year:0000}-{month:00}-{day:00}" : null;
    }

    // IMDb does not always publish this fact. Avoid guessing a cause from biography text.
    private static string? FindExplicitDeathCause(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in node.EnumerateObject())
            {
                if (property.Name.Equals("deathCause", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("causeOfDeath", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("deathReason", StringComparison.OrdinalIgnoreCase))
                {
                    var value = ReadCauseValue(property.Value);
                    if (!string.IsNullOrWhiteSpace(value)) return value;
                }
                var nested = FindExplicitDeathCause(property.Value);
                if (!string.IsNullOrWhiteSpace(nested)) return nested;
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in node.EnumerateArray())
            {
                var nested = FindExplicitDeathCause(element);
                if (!string.IsNullOrWhiteSpace(nested)) return nested;
            }
        }
        return null;
    }

    private static string? ReadCauseValue(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String) return Text(value);
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                var text = ReadCauseValue(item);
                if (!string.IsNullOrWhiteSpace(text)) return text;
            }
        }
        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "plainText", "text", "displayText", "value", "label", "displayableProperty", "description", "cause" })
                if (value.TryGetProperty(key, out var child))
                {
                    var text = ReadCauseValue(child);
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
        }
        return null;
    }

    private static JsonElement At(JsonElement source, params string[] path)
    {
        foreach (var key in path)
        {
            if (source.ValueKind != JsonValueKind.Object || !source.TryGetProperty(key, out var child)) return default;
            source = child;
        }
        return source;
    }

    private static string? FindTextByPath(JsonElement node, params string[] path)
    {
        if (path.Length == 0) return Text(node);
        if (node.ValueKind == JsonValueKind.Object)
        {
            if (node.TryGetProperty(path[0], out var child))
            {
                var found = FindTextByPath(child, path.Skip(1).ToArray());
                if (!string.IsNullOrWhiteSpace(found)) return found;
            }
            foreach (var property in node.EnumerateObject())
            {
                var found = FindTextByPath(property.Value, path);
                if (!string.IsNullOrWhiteSpace(found)) return found;
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in node.EnumerateArray())
            {
                var found = FindTextByPath(item, path);
                if (!string.IsNullOrWhiteSpace(found)) return found;
            }
        }
        return null;
    }

    private static string? Text(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) return null;
        var text = value.GetString()?.Trim();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }
}
