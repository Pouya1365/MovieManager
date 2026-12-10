using System.IO;

namespace MovieManager.Modules.Series.Models;

public sealed record SeriesFileChoice(int Id, string Title, int? Year)
{
    public string DisplayTitle => Year.HasValue ? $"{Title} ({Year})" : Title;
}

public sealed class ScannedEpisodeFile
{
    public string FilePath { get; init; } = "";
    public string FileName => Path.GetFileName(FilePath);
    public long SizeBytes { get; init; }
    public string SizeDisplay => SizeBytes >= 1024L * 1024 * 1024
        ? $"{SizeBytes / 1024d / 1024 / 1024:0.00} GB" : $"{SizeBytes / 1024d / 1024:0.0} MB";
    public int? ParsedSeason { get; init; }
    public int? ParsedEpisode { get; init; }
    public string ParsedSeriesTitle { get; init; } = "";
    public int? MatchedSeriesId { get; set; }
    public string? MatchedSeriesTitle { get; set; }
    public int? MatchedEpisodeId { get; set; }
    public string? MatchedEpisodeTitle { get; set; }
    public int MatchScore { get; set; }
    public string? Resolution { get; init; }
    public string? VideoCodec { get; init; }
    public string? AudioCodec { get; init; }
    public string? Container { get; init; }
    public int? DurationMinutes { get; init; }
    public string? DynamicRange { get; init; }
    public string SubtitleSummary { get; set; } = "Not inspected";
    public string AudioSummary { get; set; } = "Not inspected";
    public List<EpisodeSubtitleInfo> SubtitleTracks { get; init; } = [];
    public List<EpisodeAudioInfo> AudioTracks { get; init; } = [];
    public string Status { get; set; } = "Ready";
    public bool IsAlreadyImported { get; init; }
    public IReadOnlyList<SeriesFileChoice> SeriesOptions { get; init; } = [];
}


public sealed record EpisodeSubtitleInfo(
    string LanguageCode, string? Label, string? Codec, string? FilePath,
    int? StreamIndex, bool IsDefault, bool IsForced, bool IsExternal);

public sealed record EpisodeAudioInfo(
    string LanguageCode, string? Label, string? Codec,
    int? StreamIndex, bool IsDubbed, bool IsDefault);
