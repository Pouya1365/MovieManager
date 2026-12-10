namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class MovieCertification
{
    public int Id { get; set; }
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public string CountryCode { get; set; } = "";
    public string RatingCode { get; set; } = "";
    public string? RatingLabelPersian { get; set; }
    public string? Meaning { get; set; }
    public string SourceProvider { get; set; } = "TMDB";
}
