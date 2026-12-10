namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class MovieProductionCompany
{
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public int ProductionCompanyId { get; set; }
    public ProductionCompany? ProductionCompany { get; set; }
    public int SortOrder { get; set; }
}
