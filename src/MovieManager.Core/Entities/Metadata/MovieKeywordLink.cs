namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class MovieKeywordLink
{
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public int MetadataKeywordId { get; set; }
    public MetadataKeyword? Keyword { get; set; }
}
