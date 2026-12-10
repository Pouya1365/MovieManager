using System.IO;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class MovieVersionCompareRow
{
    public int FileId { get; init; }
    public int? MovieVersionId { get; init; }
    public string FilePath { get; init; } = "";
    public string FileName => Path.GetFileName(FilePath);
    public string VersionLabel { get; init; } = "Theatrical";
    public string? Edition { get; init; }
    public string Resolution { get; init; } = "Unknown";
    public string VideoCodec { get; init; } = "Unknown";
    public string DynamicRange { get; init; } = "Unknown";
    public long SizeBytes { get; init; }
    public string AudioTracks { get; init; } = "";
    public string SubtitleTracks { get; init; } = "";
    public int TechnicalScore { get; init; }
    public bool IsPreferred { get; set; }
    public string PreferredLabel => IsPreferred ? "Preferred / منتخب" : "";
}

public sealed record MovieVersionCompareResult(
    int MovieId, string MovieTitle, string ProfileName,
    IReadOnlyList<MovieVersionCompareRow> Files);
