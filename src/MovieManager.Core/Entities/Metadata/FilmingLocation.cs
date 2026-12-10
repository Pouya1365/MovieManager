namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class FilmingLocation
{
    public int Id { get; set; }
    public string? ExternalPlaceId { get; set; }
    public string NameEnglish { get; set; } = "";
    public string? NamePersian { get; set; }
    public string? City { get; set; }
    public string? Region { get; set; }
    public string? CountryCode { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
}
