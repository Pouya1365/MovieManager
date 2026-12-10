using System.ComponentModel.DataAnnotations.Schema;
namespace MovieManager.Core.Entities;
public sealed class FilmJournalEntry
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public UserProfile? Profile { get; set; }
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public DateTime? WatchedAtUtc { get; set; }
    public string? Headline { get; set; }
    public string ReviewText { get; set; } = "";
    public double? PersonalRating { get; set; }
    // Comma/semicolon-separated UI input is a compatibility facade, NOT a text column.
    private string? _tagsInput;
    [NotMapped] public bool TagsTouched { get; private set; }
    [NotMapped] public string? Tags
    {
        get => _tagsInput ?? string.Join(", ", TagLinks.Select(x => x.Tag?.Name).Where(x => !string.IsNullOrWhiteSpace(x)));
        set { _tagsInput = value; TagsTouched = true; }
    }
    public ICollection<FilmJournalTagLink> TagLinks { get; set; } = new List<FilmJournalTagLink>();
    public void ConfirmTags() => TagsTouched = false;
    public bool ContainsSpoilers { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
