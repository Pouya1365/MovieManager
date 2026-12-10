using System.Text.Json;

namespace MovieManager.Modules.Metadata.Providers;

internal static class ImdbKeywordExtractor
{
    internal static IReadOnlyList<string> Extract(JsonElement root, bool keywordsPage)
    {
        var values = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in new[] { "aboveTheFoldData", "mainColumnData" })
            ReadItems(At(root, "props", "pageProps", column, "keywords"));
        if (keywordsPage)
        {
            ReadItems(At(root, "props", "pageProps", "contentData", "keywords"));
            ReadItems(At(root, "props", "pageProps", "contentData", "section", "items"));
        }
        return values;

        void ReadItems(JsonElement value, int depth = 0)
        {
            if (depth > 10 || values.Count >= 2500) return;
            if (value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in value.EnumerateArray()) ReadItems(item, depth + 1);
                return;
            }
            if (value.ValueKind != JsonValueKind.Object) return;
            // Only keyword labels and known list wrappers; never recurse into titles,
            // recommendations, casts, plots or arbitrary text elsewhere on the page.
            foreach (var key in new[] { "text", "rowTitle" })
            {
                var label = At(value, key);
                if (label.ValueKind == JsonValueKind.Object) label = At(label, "text");
                if (label.ValueKind != JsonValueKind.String) continue;
                var text = label.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(text) && text.Length <= 200 && seen.Add(text)) values.Add(text);
            }
            foreach (var key in new[] { "edges", "node", "items" }) ReadItems(At(value, key), depth + 1);
        }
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
}
