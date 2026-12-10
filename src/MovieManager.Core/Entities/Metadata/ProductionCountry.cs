namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class ProductionCountry
{
    public string IsoCode { get; set; } = "";
    public string NameEnglish { get; set; } = "";
    public string? NamePersian { get; set; }
}
