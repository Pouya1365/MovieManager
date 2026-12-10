namespace MovieManager.Core.Entities;
public sealed class AwardBody
{
    public int Id { get; set; }
    public string NameEnglish { get; set; } = "";
    public string? NamePersian { get; set; }
    public string? CountryCode { get; set; }
    public string? Website { get; set; }
    public string? LogoPath { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
