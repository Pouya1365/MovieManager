namespace MovieManager.Modules.Metadata.Models;

/// <summary>IMDb awards information collected for review only; no database writes occur here.</summary>
public sealed class MovieAwardsPreview
{
    public string ImdbId { get; init; } = "";
    public IReadOnlyList<MovieAwardItemPreview> Items { get; init; } = [];
    public int? Wins { get; init; }
    public int? Nominations { get; init; }
    public int? OscarWins { get; init; }
    public int? OscarNominations { get; init; }
    public string Provider { get; init; } = "IMDb";
    public string SourceUrl { get; init; } = "";
    public DateTime RetrievedUtc { get; init; } = DateTime.UtcNow;
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed record MovieAwardItemPreview(
    string AwardText,
    string? AwardOrganization,
    string? Category,
    string? Year,
    string? Recipient,
    bool? IsWinner,
    string Provider,
    bool IsSelected = true,
    string? NominationDetail = null,
    string? SourceNominationId = null,
    int? Rank = null);
