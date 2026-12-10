namespace MovieManager.Modules.Movies.Models;

public sealed class AdvancedSearchCriteria
{
    public string Query { get; set; } = "";
    public string CatalogType { get; set; } = "All";
    public string Person { get; set; } = "";
    public string CreditType { get; set; } = "Any";
    public string Genre { get; set; } = "";
    public string Country { get; set; } = "";
    public int? YearFrom { get; set; }
    public int? YearTo { get; set; }
    public double? ImdbMinimum { get; set; }
    public double? TmdbMinimum { get; set; }
    public double? RottenTomatoesMinimum { get; set; }
    public string Resolution { get; set; } = "Any";
    public string AudioLanguage { get; set; } = "Any";
    public string SubtitleLanguage { get; set; } = "Any";
    public string WatchStatus { get; set; } = "Any";
}

public sealed class AdvancedSearchResult
{
    public string CatalogType { get; init; } = "Movie";
    public int Id { get; init; }
    public string Title { get; init; } = "";
    public string OriginalTitle { get; init; } = "";
    public int? Year { get; init; }
    public string Genres { get; init; } = "";
    public string Country { get; init; } = "";
    public string ImdbId { get; init; } = "";
    public double? ImdbRating { get; init; }
    public double? TmdbRating { get; init; }
    public double? RottenTomatoesScore { get; init; }
    public string Resolution { get; init; } = "";
    public string AudioLanguages { get; init; } = "";
    public string SubtitleLanguages { get; init; } = "";
    public string WatchStatus { get; init; } = "";
    public string PosterPath { get; init; } = "";
    public string SearchText => $"{Title} ({Year?.ToString() ?? "—"})";
}

public sealed class SavedSearch
{
    public string Name { get; set; } = "";
    public AdvancedSearchCriteria Criteria { get; set; } = new();
    public DateTime SavedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class SearchState
{
    public List<SavedSearch> Saved { get; set; } = [];
    public List<string> History { get; set; } = [];
}
