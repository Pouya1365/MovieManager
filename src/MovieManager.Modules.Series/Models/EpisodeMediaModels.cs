namespace MovieManager.Modules.Series.Models;

public sealed class EpisodeMediaFileRow
{
    public int Id { get; init; }
    public string FilePath { get; init; } = "";
    public string? Resolution { get; init; }
    public string? VideoCodec { get; init; }
    public long? SizeBytes { get; init; }
    public string VersionLabel { get; set; } = "Original";
    public bool IsPreferred { get; set; }
}

public sealed class EpisodeSubtitleTrackRow
{
    public int Id { get; init; }
    public string LanguageCode { get; set; } = "und";
    public string? Label { get; set; }
    public bool IsDefault { get; set; }
    public bool IsForced { get; set; }
    public bool IsExternal { get; init; }
    public string? FilePath { get; init; }
}

public sealed class EpisodeAudioTrackRow
{
    public int Id { get; init; }
    public string LanguageCode { get; set; } = "und";
    public string? Label { get; set; }
    public bool IsDubbed { get; set; }
    public bool IsDefault { get; set; }
}
