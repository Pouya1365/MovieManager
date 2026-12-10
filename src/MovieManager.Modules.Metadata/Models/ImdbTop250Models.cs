namespace MovieManager.Modules.Metadata.Models;

/// <summary>One IMDb Top 250 chart entry. This is preview data only until the user imports it.</summary>
public sealed record ImdbTop250EntryPreview(
    int Rank,
    string ImdbId,
    string Title,
    int? Year,
    double? Rating,
    int? VoteCount,
    string SourceUrl,
    bool IsSelected = false);

public sealed class ImdbTop250Preview
{
    public string Provider { get; init; } = "IMDb";
    public string SourceUrl { get; init; } = "https://www.imdb.com/chart/top/";
    public DateTime RetrievedUtc { get; init; } = DateTime.UtcNow;
    public IReadOnlyList<ImdbTop250EntryPreview> Entries { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public bool IsComplete => Entries.Count == 250;
}
