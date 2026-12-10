using System.Text.Json;
using System.Text.RegularExpressions;
using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Providers;

internal static class MetadataReferenceExtractor
{
    internal static List<MetadataReferencePreview> Extract(MovieMetadata? imdb, MovieMetadata? tmdb)
    {
        var rows = new List<MetadataReferencePreview>();
        foreach (var page in new[] { "main", "keywords", "locations" })
        {
            if (imdb is null || !imdb.RawFields.TryGetValue($"imdb.page.{page}.nextData", out var json)
                || string.IsNullOrWhiteSpace(json)) continue;
            try
            {
                using var doc = JsonDocument.Parse(json);
                rows.AddRange(ExtractImdb(doc.RootElement, page));
            }
            catch (JsonException) { }
        }
        foreach (var pair in new[] { (Key: "production_countries", Kind: "Country", Code: "iso_3166_1"),
                                     (Key: "spoken_languages", Kind: "Language", Code: "iso_639_1") })
        {
            if (tmdb is null || !tmdb.RawFields.TryGetValue(pair.Key, out var json) || string.IsNullOrWhiteSpace(json)) continue;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;
                foreach (var item in doc.RootElement.EnumerateArray())
                    rows.Add(Row(pair.Kind, "TMDB", Text(At(item, pair.Code)),
                        Text(At(item, "english_name")) ?? Text(At(item, "name")) ?? ""));
            }
            catch (JsonException) { }
        }
        var known = rows.Where(x => x.Kind == "Keyword" && x.CanSelect).ToList();
        foreach (var page in new[] { "main", "keywords" })
        {
            if (imdb is null || !imdb.RawFields.TryGetValue($"imdb.page.{page}.keywordLinks", out var links)
                || string.IsNullOrWhiteSpace(links)) continue;
            try
            {
                using var doc = JsonDocument.Parse(links);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;
                foreach (var link in doc.RootElement.EnumerateArray())
                {
                    var id = Text(At(link, "id"));
                    var name = Text(At(link, "name"));
                    if (id is not null && Regex.IsMatch(id, "^kw[0-9]+$", RegexOptions.IgnoreCase) && !string.IsNullOrWhiteSpace(name))
                        known.Add(Row("Keyword", "IMDb", id, name));
                }
            }
            catch (JsonException) { }
        }
        var resolved = rows.Select(row =>
        {
            if (row.Kind != "Keyword" || row.CanSelect) return row;
            var matches = known.Where(x => x.Provider == row.Provider && NormalizeName(x.Name) == NormalizeName(row.Name))
                .Select(x => x.ExternalId!).Distinct(StringComparer.Ordinal).ToArray();
            // No fuzzy matching: gangster and gangster crime are different keywords.
            return matches.Length == 1 ? Row(row.Kind, row.Provider, matches[0], row.Name) : row;
        });
        return resolved.Where(x => !string.IsNullOrWhiteSpace(x.Name))
            .GroupBy(x => (x.Kind, Source: x.Kind is "Country" or "Language" ? "ISO" : x.Provider,
                Key: (x.ExternalId ?? "missing") + ":" + NormalizeName(x.Name)))
            .Select(g => g.First()).ToList();
    }

    private static string NormalizeName(string name) => Regex.Replace(
        System.Net.WebUtility.HtmlDecode(name).Normalize(System.Text.NormalizationForm.FormKC), @"\s+", " ").Trim().ToUpperInvariant();

    internal static IReadOnlyList<MetadataReferencePreview> ExtractImdb(JsonElement root, string page)
    {
        var result = new List<MetadataReferencePreview>();
        foreach (var column in new[] { "aboveTheFoldData", "mainColumnData" })
        {
            var data = At(root, "props", "pageProps", column);
            Read(At(data, "keywords"), "Keyword");
            Read(At(data, "countriesOfOrigin", "countries"), "Country");
            Read(At(data, "countriesDetails", "countries"), "Country");
            Read(At(data, "spokenLanguages", "spokenLanguages"), "Language");
            Read(At(data, "filmingLocations"), "Location");
        }
        var content = At(root, "props", "pageProps", "contentData");
        if (page == "keywords")
        {
            var title = At(content, "data", "title");
            Read(At(title, "keywords"), "Keyword");
            var categories = At(title, "keywordItemCategories");
            if (categories.ValueKind == JsonValueKind.Array)
                foreach (var category in categories.EnumerateArray()) Read(At(category, "keywords"), "Keyword");
            Read(At(content, "keywords"), "Keyword");
            Read(At(content, "section", "items"), "Keyword");
        }
        if (page == "locations")
        {
            Read(At(content, "data", "title", "filmingLocations"), "Location", locationNodeId: true);
            Read(At(content, "filmingLocations"), "Location");
            Read(At(content, "section", "items"), "Location");
        }
        return result;

        void Read(JsonElement value, string kind, int depth = 0, bool locationNodeId = false)
        {
            if (depth > 12) return;
            if (value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in value.EnumerateArray()) Read(item, kind, depth + 1, locationNodeId);
                return;
            }
            if (value.ValueKind != JsonValueKind.Object) return;
            var entity = At(value, kind == "Location" ? "location" : "keyword");
            var nested = entity.ValueKind == JsonValueKind.Object;
            if (!nested) entity = value;
            var name = Text(At(entity, "text")) ?? Text(At(entity, "name"))
                ?? Text(At(entity, "rowTitle")) ?? (kind == "Location" ? Text(At(value, "location")) : null);
            if (!string.IsNullOrWhiteSpace(name))
            {
                // Preserve IDs from the dedicated filmingLocations records used by
                // Scrapping/LocationsExtractor; never take arbitrary page/section IDs.
                var id = kind == "Location"
                    ? (nested || locationNodeId ? Text(At(entity, "id")) : null) ?? Text(At(value, "locationId"))
                    : Text(At(entity, "id")) ?? Text(At(entity, "keywordId"));
                if (kind == "Keyword" && id is null)
                {
                    var href = Text(At(entity, "url")) ?? Text(At(entity, "href")) ?? Text(At(value, "url"));
                    if (href is not null)
                    {
                        var match = Regex.Match(href, @"(?:/interest/|/keyword/|[?&]keywords?=)(kw[0-9]+)(?:[/&#?]|$)", RegexOptions.IgnoreCase);
                        if (match.Success) id = match.Groups[1].Value.ToLowerInvariant();
                    }
                }
                var scene = kind == "Location" ? Text(At(value, "sceneDescription")) : null;
                if (kind == "Location")
                    name = System.Net.WebUtility.HtmlDecode(Regex.Replace(name, "<[^>]+>", ""));
                result.Add(Row(kind, "IMDb", id, name, scene));
            }
            foreach (var key in new[] { "edges", "node", "items" }) Read(At(value, key), kind, depth + 1, locationNodeId);
        }
    }

    private static MetadataReferencePreview Row(string kind, string provider, string? id, string name, string? scene = null)
    {
        id = id?.Trim();
        if (string.IsNullOrWhiteSpace(id) || id.Length > 512) id = null;
        if (kind is "Country" or "Language")
        {
            if (id is null || !Regex.IsMatch(id, kind == "Country" ? "^[a-zA-Z]{2}$" : "^[a-zA-Z]{2,3}$")) id = null;
            else id = kind == "Country" ? id.ToUpperInvariant() : id.ToLowerInvariant();
        }
        return new MetadataReferencePreview { Kind = kind, Provider = provider, ExternalId = id,
            Name = name.Trim(), SceneDescription = scene, IsSelected = id is not null };
    }

    private static JsonElement At(JsonElement value, params string[] path)
    {
        foreach (var key in path)
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(key, out var child)) return default;
            value = child;
        }
        return value;
    }
    private static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()
        : value.ValueKind == JsonValueKind.Object && At(value, "text").ValueKind == JsonValueKind.String
            ? At(value, "text").GetString() : null;
}
