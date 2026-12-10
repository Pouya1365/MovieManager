namespace MovieManager.Modules.Movies.Models;

public sealed class MovieRecommendationItem
{
    public int MovieId { get; init; }
    public string Title { get; init; } = "";
    public int? Year { get; init; }
    public string? PosterPath { get; init; }
    public double Score { get; init; }
    public string ScoreLabel => $"٪{Score:0} تطابق";
    public string Reasons { get; init; } = "";
    public string? Genres { get; init; }
    public double? Rating { get; init; }
    public string? FeedbackType { get; init; }
}
