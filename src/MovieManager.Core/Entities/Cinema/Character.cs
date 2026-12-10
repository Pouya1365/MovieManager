namespace MovieManager.Core.Entities;
public sealed class Character
{
    public int Id { get; set; }
    public string NameEnglish { get; set; } = "";
    public string? NamePersian { get; set; }
    public string? BiographyEnglish { get; set; }
    public string? BiographyPersian { get; set; }
    public string? ExternalProvider { get; set; }
    public string? ExternalId { get; set; }
    public string? ImagePath { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
