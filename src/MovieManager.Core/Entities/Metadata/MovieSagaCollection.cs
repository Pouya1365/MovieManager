namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class MovieSagaCollection
{
    public int Id { get; set; }
    public int TmdbId { get; set; }
    public string NameEnglish { get; set; } = "";
    public string? NamePersian { get; set; }
    public string? OverviewEnglish { get; set; }
    public string? OverviewPersian { get; set; }
    public string? PosterPath { get; set; }
    public string? BackdropPath { get; set; }
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public ICollection<MovieSagaCollectionItem> Movies { get; set; } = new List<MovieSagaCollectionItem>();
}
