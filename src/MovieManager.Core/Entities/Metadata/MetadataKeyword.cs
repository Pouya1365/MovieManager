namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class MetadataKeyword
{
    public int Id { get; set; }
    public int? TmdbId { get; set; }
    public string NameEnglish { get; set; } = "";
    public string? NamePersian { get; set; }
    public ICollection<MovieKeywordLink> Movies { get; set; } = new List<MovieKeywordLink>();
}
