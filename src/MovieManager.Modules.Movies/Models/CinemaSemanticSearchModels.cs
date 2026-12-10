namespace MovieManager.Modules.Movies.Models;

public sealed class CinemaSearchIntent
{
    public string[] Keywords { get; set; } = [];
    public string[] Genres { get; set; } = [];
    public string[] Themes { get; set; } = [];
    public string[] Tone { get; set; } = [];
    public string[] VisualStyle { get; set; } = [];
    public string[] NarrativeStyle { get; set; } = [];
    public string[] Pacing { get; set; } = [];
    public string[] Exclude { get; set; } = [];
    public string Explanation { get; set; } = "";
}

public sealed class CinemaSemanticResult
{
    public int MovieId { get; init; }
    public string Title { get; init; } = "";
    public string OriginalTitle { get; init; } = "";
    public int? Year { get; init; }
    public string Genres { get; init; } = "";
    public string MatchReason { get; init; } = "";
    public int MatchScore { get; init; }
    public string DnaStatus { get; init; } = "Metadata only";
}
