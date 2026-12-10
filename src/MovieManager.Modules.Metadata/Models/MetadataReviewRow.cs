namespace MovieManager.Modules.Metadata.Models;

public sealed class MetadataReviewRow
{
    public string FieldName { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string? CurrentValue { get; init; }
    public string? TmdbValue { get; init; }
    public string? ImdbValue { get; init; }
    public string? RottenTomatoesValue { get; init; }
    public string? ManualValue { get; set; }
    public string SelectedSource { get; set; } = "Keep current";
    public bool IsLocked { get; init; }
    public bool HasConflict =>
        new[] { TmdbValue, ImdbValue, RottenTomatoesValue }
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
    public string ComparisonStatus => HasConflict ? "Conflict" :
        new[] { TmdbValue, ImdbValue, RottenTomatoesValue }.Any(x => !string.IsNullOrWhiteSpace(x))
            ? "Consistent / single source" : "No provider data";
    public int ConfidenceScore
    {
        get
        {
            var values = new[] { TmdbValue, ImdbValue, RottenTomatoesValue }
                .Where(x => !string.IsNullOrWhiteSpace(x)).Select(Normalize).ToList();
            if (values.Count == 0) return 0;
            if (values.Count == 1) return 65;
            return values.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? 100 : 40;
        }
    }
    public IReadOnlyList<string> Sources { get; } =
        new[] { "Keep current", "TMDB", "IMDb", "Rotten Tomatoes", "Manual" };

    private static string Normalize(string? value) =>
        (value ?? "").Trim().Replace("\\r", "").Replace("\\n", " ");

    public string? ValueFor(string source) => source switch
    {
        "TMDB" => TmdbValue,
        "IMDb" => ImdbValue,
        "Rotten Tomatoes" => RottenTomatoesValue,
        "Manual" => ManualValue,
        _ => CurrentValue
    };
}

public sealed record MetadataMovieChoice(int Id, string Title);
public sealed record MetadataHistoryRow(
    int Id, string FieldName, string? OldValue, string? NewValue,
    string SourceProvider, string ChangeType, DateTime ChangedUtc);
