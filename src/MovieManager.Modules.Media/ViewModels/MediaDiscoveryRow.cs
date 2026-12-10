using System.IO;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class MediaDiscoveryRow
{
    public string FilePath { get; init; } = "";
    public string FileName => Path.GetFileName(FilePath);
    public string MediaType { get; init; } = "";
    public string ParsedTitle { get; init; } = "";
    public int? ParsedYear { get; init; }
    public int? SeasonNumber { get; init; }
    public int? EpisodeNumber { get; init; }
    public int? MovieId { get; init; }
    public int? EpisodeId { get; init; }
    public string? MatchedTitle { get; init; }
    public int MatchScore { get; init; }
    public string MatchReason { get; init; } = "";
    public string Resolution { get; init; } = "";
    public string VideoCodec { get; init; } = "";
    public string AudioSummary { get; init; } = "";
    public string SubtitleSummary { get; init; } = "";
    public List<DiscoveredTrack> AudioTracks { get; init; } = [];
    public List<DiscoveredTrack> SubtitleTracks { get; init; } = [];
    public string DynamicRange { get; init; } = "";
    public string VersionLabel { get; init; } = "Theatrical";
    public string? Edition { get; init; }
    public int QualityScore { get; init; }
    public string QualitySummary { get; init; } = "";
    public bool IsDubbedCandidate { get; init; }
    public long SizeBytes { get; init; }
    public int? DurationMinutes { get; init; }
    public string Container { get; init; } = "";
    public bool IsSelected { get; set; }
    public string Status { get; set; } = "Review";
    public string DisplayMatch => MatchedTitle is null ? "No confident match" : $"{MatchedTitle} ({MatchScore}%)";
}

public sealed record MediaDiscoveryReport(
    int FilesScanned, int MatchedMovies, int MatchedEpisodes,
    int Unmatched, IReadOnlyList<MediaDiscoveryRow> Rows);

public sealed record DiscoveredTrack(int StreamIndex, string Language, string Codec, bool IsDubbedCandidate = false);
