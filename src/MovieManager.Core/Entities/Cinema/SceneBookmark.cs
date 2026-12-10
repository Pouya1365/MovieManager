namespace MovieManager.Core.Entities;
public sealed class SceneBookmark
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public UserProfile? Profile { get; set; }
    public int? MovieFileId { get; set; }
    public MovieFile? MovieFile { get; set; }
    public int? EpisodeFileId { get; set; }
    public EpisodeFile? EpisodeFile { get; set; }
    public double PositionSeconds { get; set; }
    public string Category { get; set; } = "Favorite Scene";
    public string? Note { get; set; }
    public string? ThumbnailPath { get; set; }
    public bool IsShared { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
