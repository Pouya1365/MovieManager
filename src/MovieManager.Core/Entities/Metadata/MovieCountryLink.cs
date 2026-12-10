namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class MovieCountryLink
{
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public string CountryCode { get; set; } = "";
    public ProductionCountry? Country { get; set; }
}
