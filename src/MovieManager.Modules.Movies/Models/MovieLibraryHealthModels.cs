namespace MovieManager.Modules.Movies.Models;

public sealed class MovieLibraryHealthRow
{
    public int MovieFileId { get; init; }
    public int MovieId { get; init; }
    public string MovieTitle { get; init; } = "";
    public int? ReleaseYear { get; init; }
    public string FilePath { get; set; } = "";
    public long? SizeBytes { get; init; }
    public string? Resolution { get; init; }
    public string? Container { get; init; }
    public string Status { get; set; } = "Unknown";
    public string? Sha256 { get; set; }
    public string? DuplicateGroup { get; set; }
    public string SizeDisplay => SizeBytes is null ? "—" :
        SizeBytes >= 1024L * 1024 * 1024
            ? $"{SizeBytes / 1024d / 1024 / 1024:0.00} GB"
            : $"{SizeBytes / 1024d / 1024:0.0} MB";
}

public sealed class MovieLibraryHealthReport
{
    public IReadOnlyList<MovieLibraryHealthRow> Rows { get; init; } = [];
    public int HealthyCount => Rows.Count(x => x.Status == "Healthy");
    public int MissingCount => Rows.Count(x => x.Status == "Missing");
    public int DuplicateCount => Rows.Count(x => x.Status == "Duplicate");
    public int UnavailableCount => Rows.Count(x => x.Status == "Unavailable");
    public long TotalBytes => Rows.Where(x => x.Status != "Missing" && x.Status != "Unavailable")
        .Sum(x => x.SizeBytes ?? 0);
}
