using System.IO;
namespace MovieManager.Core.Entities;
public sealed class ProfileWatchHistory
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public string CatalogType { get; set; } = "Movie";
    public int CatalogItemId { get; set; }
    public DateTime WatchedAtUtc { get; set; } = DateTime.UtcNow;
    public double? DurationSeconds { get; set; }
}
