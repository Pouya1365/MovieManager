using System.IO;
namespace MovieManager.Core.Entities;

public sealed class AudioTrack
{
    public int Id { get; set; }
    public int MovieFileId { get; set; }
    public string LanguageCode { get; set; } = "fa";
    public string? Label { get; set; }
    public string? Codec { get; set; }
    public bool IsDubbed { get; set; }
    public bool IsDefault { get; set; }
}
