namespace MovieManager.Core.Entities;

/// <summary>Language-specific generated Cinema DNA. The legacy profile remains available for similarity scoring.</summary>
public sealed class CinemaDnaLocalizedResult
{
    public int Id { get; set; }
    public int MovieId { get; set; }
    public string LanguageCode { get; set; } = "en";
    public string Model { get; set; } = "";
    public string RawJson { get; set; } = "{}";
    public DateTime GeneratedUtc { get; set; } = DateTime.UtcNow;
    public Movie? Movie { get; set; }
}
