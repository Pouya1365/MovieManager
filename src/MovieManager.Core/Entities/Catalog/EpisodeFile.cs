using System.IO;
namespace MovieManager.Core.Entities;

public sealed class EpisodeFile
{
    public int Id { get; set; }
    public int EpisodeId { get; set; }
    public Episode? Episode { get; set; }
    public string FilePath { get; set; } = "";
    public long? SizeBytes { get; set; }
    public string? Container { get; set; }
    public string? Resolution { get; set; }
    public string? VideoCodec { get; set; }
    public string? AudioCodec { get; set; }
    public int? DurationMinutes { get; set; }
    public string? DynamicRange { get; set; }
    public string VersionLabel { get; set; } = "Original";
    public bool IsPreferred { get; set; }
    public DateTime ImportedUtc { get; set; } = DateTime.UtcNow;
}
