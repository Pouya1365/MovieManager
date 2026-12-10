namespace MovieManager.Modules.Movies.Models;

/// <summary>A movie or a series recommendation, with the next playable queue target when available.</summary>
public sealed class CinemaRecommendationCandidate
{
    public string CatalogType { get; init; } = "Movie";
    public int CatalogItemId { get; init; }
    public int QueueItemId { get; init; }
    public bool QueueIsEpisode { get; init; }
    public string Title { get; init; } = "";
    public int? Year { get; init; }
    public double Score { get; init; }
    public string ScoreLabel => $"{Score:0}% match";
    public string Reasons { get; init; } = "";
    public string Genres { get; init; } = "";
    public double? Rating { get; init; }
    public string? FeedbackType { get; init; }
}
