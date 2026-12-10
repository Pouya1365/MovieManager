namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class MovieLanguageLink
{
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public string LanguageCode { get; set; } = "";
    public SpokenLanguage? Language { get; set; }
    public bool IsOriginal { get; set; }
}
