using System.IO;
namespace MovieManager.Core.Entities;

public sealed class LibraryScanItem
{
    public int Id { get; set; }
    public int ScanRunId { get; set; }
    public string FilePath { get; set; } = "";
    public string Status { get; set; } = "";
    public string? Sha256 { get; set; }
    public long? SizeBytes { get; set; }
    public DateTime DetectedUtc { get; set; } = DateTime.UtcNow;
}
