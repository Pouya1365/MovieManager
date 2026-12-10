using System.Text.Json;
using System.Text.RegularExpressions;

namespace MovieManager.Modules.Metadata.Providers;

internal static class ImdbCompanyExtractor
{
    internal static Dictionary<string, string> Extract(JsonElement root)
    {
        var companies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Visit(root, 0);
        return companies;

        void Visit(JsonElement element, int depth)
        {
            if (depth > 32 || companies.Count >= 2500) return;
            if (element.ValueKind == JsonValueKind.Array)
                foreach (var child in element.EnumerateArray()) Visit(child, depth + 1);
            else if (element.ValueKind == JsonValueKind.Object)
            {
                // Read ID and name from the same company object, never from its credit wrapper.
                var id = Text(Get(element, "id"))?.Trim();
                var name = Text(Get(element, "companyText"))
                    ?? Text(Get(element, "nameText")) ?? Text(Get(element, "name"));
                if (id is not null && Regex.IsMatch(id, @"^co\d+$", RegexOptions.IgnoreCase)
                    && !string.IsNullOrWhiteSpace(name))
                    companies.TryAdd(id.ToLowerInvariant(), name.Trim());
                foreach (var property in element.EnumerateObject()) Visit(property.Value, depth + 1);
            }
        }
    }

    private static JsonElement Get(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var child) ? child : default;

    private static string? Text(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String) return value.GetString();
        if (value.ValueKind != JsonValueKind.Object) return null;
        foreach (var key in new[] { "text", "plainText", "value" })
        {
            var child = Get(value, key);
            if (child.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(child.GetString()))
                return child.GetString();
        }
        return null;
    }
}
