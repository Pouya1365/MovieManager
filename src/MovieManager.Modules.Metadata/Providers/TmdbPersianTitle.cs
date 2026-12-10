using System.Text.Json;

namespace MovieManager.Modules.Metadata.Providers;

internal static class TmdbPersianTitle
{
    // A fa request alone does not prove the returned title is a Persian translation.
    internal static string? Read(JsonElement root)
    {
        if (!root.TryGetProperty("translations", out var wrapper) || wrapper.ValueKind != JsonValueKind.Object
            || !wrapper.TryGetProperty("translations", out var rows) || rows.ValueKind != JsonValueKind.Array) return null;
        var persian = rows.EnumerateArray().Where(x => String(x, "iso_639_1") == "fa")
            .OrderByDescending(x => String(x, "iso_3166_1") == "IR");
        foreach (var row in persian)
        {
            if (!row.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) continue;
            var title = String(data, "title")?.Trim();
            if (IsDisplayable(title)) return title;
        }
        return null;
    }

    // Avoid displaying an all-Latin fallback as Persian. Numeric titles are valid
    // only because Read selected an explicitly labelled Persian translation record.
    internal static bool IsDisplayable(string? value) => !string.IsNullOrWhiteSpace(value)
        && (value.Any(c => char.IsLetter(c) && (c is >= '\u0600' and <= '\u06ff' or >= '\u0750' and <= '\u077f' or >= '\u08a0' and <= '\u08ff'))
            || value.Any(char.IsDigit) && !value.Any(char.IsLetter));

    private static string? String(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
}
