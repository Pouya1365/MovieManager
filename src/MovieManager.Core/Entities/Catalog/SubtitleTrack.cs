using System.IO;
namespace MovieManager.Core.Entities;

public sealed class SubtitleTrack
{
    public int Id { get; set; }
    public int MovieFileId { get; set; }
    public string LanguageCode { get; set; } = "fa";
    public string? Label { get; set; }
    public string FilePath { get; set; } = "";
    public bool IsDefault { get; set; }
    public bool IsForced { get; set; }
    public MovieFile? MovieFile { get; set; }
}
