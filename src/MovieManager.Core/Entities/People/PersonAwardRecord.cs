namespace MovieManager.Core.Entities;
public sealed class PersonAwardRecord
{
    public int Id { get; set; }
    public int PersonId { get; set; }
    public Person? Person { get; set; }
    public int AwardBodyId { get; set; }
    public AwardBody? AwardBody { get; set; }
    public string CeremonyYear { get; set; } = "";
    public string Category { get; set; } = "";
    public string? WorkTitle { get; set; }
    public bool IsWinner { get; set; }
    public string SourceProvider { get; set; } = "Manual";
    public string? SourceUrl { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
