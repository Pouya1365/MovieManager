using System.IO;
namespace MovieManager.Core.Entities;

public sealed class WatchHistory
{
    public int Id { get; set; }
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public int ProfileId { get; set; }
    public DateTime WatchedAtUtc { get; set; } = DateTime.UtcNow;
    public double? Rating { get; set; }
    public string? Notes { get; set; }
}
