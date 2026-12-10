namespace MovieManager.Core.Entities;
public sealed class RecommendationFeedback
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public string CatalogType { get; set; } = "Movie";
    public int CatalogItemId { get; set; }
    public string FeedbackType { get; set; } = "Like";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
