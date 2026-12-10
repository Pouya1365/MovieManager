using System.IO;
namespace MovieManager.Core.Entities;
public sealed class ProfileCatalogWatchState
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public string CatalogType { get; set; } = "Movie";
    public int CatalogItemId { get; set; }
    public int MediaFileId { get; set; }
    public string Status { get; set; } = "PlanToWatch";
    public int Priority { get; set; } = 0;
    public bool IsWatched { get; set; }
    public double PositionSeconds { get; set; }
    public double DurationSeconds { get; set; }
    public double TotalWatchedSeconds { get; set; }
    public DateTime LastPlayedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? WatchedAtUtc { get; set; }
}
