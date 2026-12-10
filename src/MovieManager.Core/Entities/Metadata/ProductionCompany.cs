namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class ProductionCompany
{
    public int Id { get; set; }
    public int? TmdbId { get; set; }
    public string? ImdbId { get; set; }
    public string NameEnglish { get; set; } = "";
    public string? NamePersian { get; set; }
    public string? CountryCode { get; set; }
    public string? LogoPath { get; set; }
    public string? Homepage { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public ICollection<MovieProductionCompany> Movies { get; set; } = new List<MovieProductionCompany>();
}
