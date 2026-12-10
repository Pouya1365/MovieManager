namespace MovieManager.Desktop.Services;

public sealed class CinemaDiscoveryCard
{
    public int MovieId { get; init; }
    public string Title { get; init; } = "";
    public int? Year { get; init; }
    public int? RuntimeMinutes { get; init; }
    public string Genres { get; init; } = "";
    public string? PosterPath { get; init; }
    public string? Overview { get; init; }
    public double? Rating { get; init; }
    public double MatchScore { get; init; }
    public string MatchReason { get; init; } = "";
    public string TrailerSearchUrl => "https://www.youtube.com/results?search_query=" +
        Uri.EscapeDataString(Title + (Year.HasValue ? " " + Year.Value : "") + " official trailer");
}
