using System.IO;
namespace MovieManager.Core.Entities;

public sealed class EpisodeSubtitleTrack
{
    public int Id { get; set; }
    public int EpisodeFileId { get; set; }
    public EpisodeFile? EpisodeFile { get; set; }
    public string LanguageCode { get; set; } = "und";
    public string? Label { get; set; }
    public string? Codec { get; set; }
    public string? FilePath { get; set; }
    public int? StreamIndex { get; set; }
    public bool IsDefault { get; set; }
    public bool IsForced { get; set; }
    public bool IsExternal { get; set; }
}
