using System.IO;

namespace MovieManager.Modules.Movies.Models;

public sealed class ScannedMediaFile
{
    public string FilePath { get; init; } = "";
    public string FileName => Path.GetFileName(FilePath);
    public long SizeBytes { get; init; }
    public string SizeDisplay => SizeBytes >= 1024L * 1024 * 1024
        ? $"{SizeBytes / 1024d / 1024 / 1024:0.00} GB"
        : $"{SizeBytes / 1024d / 1024:0.0} MB";
    public string? Container { get; init; }
    public string? Resolution { get; init; }
    public string? VideoCodec { get; init; }
    public string? AudioCodec { get; init; }
    public int? DurationMinutes { get; init; }
    public string? DynamicRange { get; init; }
    public string ParsedTitle { get; init; } = "";
    public int? ParsedYear { get; init; }
    public string? ParsedImdbId { get; init; }
    public int? ParsedTmdbId { get; init; }
    public string? DetectedVersion { get; init; }
    public string? SubtitleSummary { get; init; }
    public List<string> SubtitleFiles { get; init; } = [];
    public IReadOnlyList<ScannerMovieChoice> MovieOptions { get; init; } = [];
    public int? MatchedMovieId { get; set; }
    public string? MatchedMovieTitle { get; set; }
    public int MatchScore { get; set; }
    public string? DuplicateWarning { get; set; }
    public string? ScanStatus { get; set; } = "Ready";
    public bool IsAlreadyImported { get; init; }
}

public sealed record ScannerMovieChoice(
    int Id, string Title, string OriginalTitle, int? ReleaseYear, string? ImdbId, int? TmdbId)
{
    public string DisplayTitle => ReleaseYear.HasValue
        ? $"{Title} ({ReleaseYear})" : Title;
}
