namespace MovieManager.Core.Entities;
public sealed class GeneratedMovieSynopsis
{
    public long Id { get; set; }
    public int MovieId { get; set; }
    public string LanguageCode { get; set; } = "en";
    public string Synopsis { get; set; } = "";
    public string Model { get; set; } = "";
    public string SourceMetadataHash { get; set; } = "";
    public bool IsApproved { get; set; }
    public DateTime GeneratedUtc { get; set; } = DateTime.UtcNow;
}
