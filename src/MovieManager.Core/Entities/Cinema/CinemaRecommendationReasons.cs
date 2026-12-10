namespace MovieManager.Core.Entities;
/// <summary>Normalized, reusable explanation phrase for recommendation edges.</summary>
public sealed class CinemaRecommendationReasonDefinition
{
    public int Id { get; set; }
    public string Text { get; set; } = "";
    public string? TextPersian { get; set; }
}
public sealed class CinemaRecommendationReasonLink
{
    public long CinemaRecommendationEdgeId { get; set; }
    public CinemaRecommendationEdge? Edge { get; set; }
    public int CinemaRecommendationReasonDefinitionId { get; set; }
    public CinemaRecommendationReasonDefinition? Reason { get; set; }
    public int SortOrder { get; set; }
}
