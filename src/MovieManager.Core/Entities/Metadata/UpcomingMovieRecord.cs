namespace MovieManager.Core.Entities;

/// <summary>Locally tracked upcoming movie release discovered from a metadata provider.</summary>
public sealed class UpcomingMovieRecord
{
    public long Id { get; set; }
    public int TmdbId { get; set; }
    public string Title { get; set; } = "";
    public string OriginalTitle { get; set; } = "";
    public string? Overview { get; set; }
    public DateTime? ReleaseDate { get; set; }
    public string? PosterPath { get; set; }
    public string RegionCode { get; set; } = "US";
    public string Status { get; set; } = "Upcoming";
    public DateTime LastSyncedUtc { get; set; } = DateTime.UtcNow;
}
