namespace MovieManager.Core.Entities;

public sealed class MovieCredit
{
    public int Id { get; set; }
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public int PersonId { get; set; }
    public Person? Person { get; set; }
    // Cast, Director, Writer, Producer, Cinematographer, Composer, Editor, Other
    public string CreditType { get; set; } = "Cast";
    public string? CharacterName { get; set; }
    public string? CharacterNamePersian { get; set; }
    public string? Department { get; set; }
    public string? Job { get; set; }
    public bool IsTopStar { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
