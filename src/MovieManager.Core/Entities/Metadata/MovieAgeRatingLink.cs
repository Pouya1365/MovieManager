namespace MovieManager.Core.Entities;

/// <summary>Links one film to one shared age-classification ID.</summary>
public sealed class MovieAgeRatingLink
{
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public int MovieAgeRatingDefinitionId { get; set; }
    public MovieAgeRatingDefinition? Rating { get; set; }
}
