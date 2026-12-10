namespace MovieManager.Modules.Series.Models;

public sealed class SeriesLibraryHealthRow
{
    public int EpisodeFileId { get; init; }
    public int EpisodeId { get; init; }
    public string SeriesTitle { get; init; } = "";
    public int SeasonNumber { get; init; }
    public int EpisodeNumber { get; init; }
    public string? EpisodeTitle { get; init; }
    public string FilePath { get; set; } = "";
    public long? SizeBytes { get; init; }
    public string? Resolution { get; init; }
    public string? VersionLabel { get; init; }
    public string Status { get; set; } = "Unknown";
    public string? Sha256 { get; set; }
    public string? DuplicateGroup { get; set; }
    public string SizeDisplay => SizeBytes is null ? "—" :
        SizeBytes >= 1024L * 1024 * 1024
            ? $"{SizeBytes / 1024d / 1024 / 1024:0.00} GB"
            : $"{SizeBytes / 1024d / 1024:0.0} MB";
}

public sealed class SeriesLibraryHealthReport
{
    public IReadOnlyList<SeriesLibraryHealthRow> Rows { get; init; } = [];
    public int HealthyCount => Rows.Count(x => x.Status == "Healthy");
    public int MissingCount => Rows.Count(x => x.Status == "Missing");
    public int DuplicateCount => Rows.Count(x => x.Status == "Duplicate");
    public long TotalBytes => Rows.Where(x => x.Status != "Missing").Sum(x => x.SizeBytes ?? 0);
}
