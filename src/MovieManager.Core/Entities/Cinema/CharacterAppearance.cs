namespace MovieManager.Core.Entities;
public sealed class CharacterAppearance
{
    public int Id { get; set; }
    public int CharacterId { get; set; }
    public Character? Character { get; set; }
    public int? MovieId { get; set; }
    public Movie? Movie { get; set; }
    public int? EpisodeId { get; set; }
    public Episode? Episode { get; set; }
    public int? PersonId { get; set; }
    public Person? Person { get; set; }
    public string AppearanceType { get; set; } = "LiveAction"; // LiveAction, Voice, MotionCapture, Archive
    public string? Notes { get; set; }
}
