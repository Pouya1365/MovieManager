using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MovieManager.Modules.Metadata.Providers;

internal sealed record MovieBudgetValue(decimal Amount, string Currency)
{
    public string Display => Amount.ToString("0.############################", CultureInfo.InvariantCulture) + " " + Currency;
    internal static MovieBudgetValue? Parse(string? value)
    {
        var parts = (value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 && decimal.TryParse(parts[0], NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var amount) && amount > 0 && Regex.IsMatch(parts[1], "^[A-Z]{3}$")
            ? new(amount, parts[1]) : null;
    }
    internal static MovieBudgetValue? FromImdb(JsonElement root, string? expectedId, bool worldwideGross = false)
    {
        var props = At(root, "props", "pageProps");
        var titleCandidates = new[]
        {
            At(props, "mainColumnData"), At(props, "mainColumnData", "title"),
            At(props, "contentData", "data", "title"), At(props, "aboveTheFoldData"),
            At(props, "boxOffice", "title")
        };
        foreach (var data in titleCandidates)
        {
            if (data.ValueKind != JsonValueKind.Object) continue;
            var id = At(data, "id");
            if (id.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(expectedId) &&
                !string.Equals(id.GetString(), expectedId, StringComparison.OrdinalIgnoreCase)) continue;
            var candidates = worldwideGross
                ? new[] { At(data, "worldwideGross", "total"), At(data, "worldwideGross"),
                    At(data, "boxOffice", "worldwideGross", "total") }
                : new[] { At(data, "productionBudget", "budget"), At(data, "productionBudget"),
                    At(data, "boxOffice", "productionBudget", "budget") };
            foreach (var candidate in candidates)
            {
                var value = ParseCurrencyObject(candidate);
                if (value is not null) return value;
            }
        }
        return null;
    }

    private static MovieBudgetValue? ParseCurrencyObject(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return null;
        var amount = At(value, "amount");
        var currency = At(value, "currency");
        if (amount.ValueKind != JsonValueKind.Number || currency.ValueKind != JsonValueKind.String)
            return null;
        var code = currency.GetString()?.ToUpperInvariant();
        return Parse(amount.GetRawText() + " " + code);
    }

    internal static JsonElement At(JsonElement root, params string[] path)
    {
        foreach (var key in path)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(key, out var next)) return default;
            root = next;
        }
        return root;
    }
}
