namespace MovieManager.Core.Entities;

/// <summary>Links one film to its legacy, profile-independent watch status ID.</summary>
public sealed class MovieWatchStatusLink
{
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public int MovieWatchStatusDefinitionId { get; set; }
    public MovieWatchStatusDefinition? Status { get; set; }
}
