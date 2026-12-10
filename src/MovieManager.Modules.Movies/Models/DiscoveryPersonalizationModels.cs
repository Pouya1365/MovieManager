namespace MovieManager.Modules.Movies.Models;

public sealed record TasteGenreScore(string Name, double Score, int EvidenceCount);
public sealed record TastePersonScore(string Name, int SharedCredits, string Role);

public sealed record ProfileTasteSummary(
    int ProfileId,
    string ProfileName,
    int RatedMovies,
    int WatchedMovies,
    int WatchedEpisodes,
    int FavoritePeopleCount,
    IReadOnlyList<TasteGenreScore> TopGenres,
    IReadOnlyList<TastePersonScore> TopPeople,
    string ConfidenceLabel,
    string Summary)
{
    public string TopGenresText => TopGenres.Count == 0 ? "Not enough genre data" :
        string.Join(" · ", TopGenres.Take(4).Select(x => x.Name));
}

public sealed record WatchlistEntry(
    string CatalogType,
    int CatalogItemId,
    string Title,
    int? Year,
    string? PosterPath,
    string Status,
    int Priority,
    DateTime AddedOrUpdatedUtc)
{
    public string PriorityLabel => Priority switch
    {
        >= 4 => "High priority",
        3 => "Medium priority",
        >= 1 => "Low priority",
        _ => "Normal priority"
    };
}

public sealed record DiscoveryFilter(
    string CatalogType = "All",
    string? Genre = null,
    int? MinimumYear = null,
    int? MaximumYear = null,
    double MinimumRating = 0,
    string? SearchText = null);
