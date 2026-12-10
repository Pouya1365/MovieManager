namespace MovieManager.Modules.Media.ViewModels;

public sealed class MediaLibraryIntelligenceRow
{
    public string Category { get; init; } = "";
    public string Status { get; set; } = "";
    public string Owner { get; init; } = "";
    public string FilePath { get; init; } = "";
    public string Details { get; set; } = "";
    public string Quality { get; init; } = "";
    public int? QualityScore { get; init; }
    public string Recommendation { get; init; } = "";
    public string RecommendationReason { get; init; } = "";
    public long AlternativeSavingsBytes { get; init; }
    public string AlternativeSavingsDisplay => AlternativeSavingsBytes > 0
        ? FormatBytes(AlternativeSavingsBytes) : "—";
    public long SizeBytes { get; init; }
    public long PotentialSavingsBytes { get; init; }
    public string SizeDisplay => FormatBytes(SizeBytes);
    public string PotentialSavingsDisplay => PotentialSavingsBytes > 0
        ? FormatBytes(PotentialSavingsBytes) : "—";
    private static string FormatBytes(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024d / 1024 / 1024:0.00} GB"
        : bytes >= 1024L * 1024 ? $"{bytes / 1024d / 1024:0.0} MB" : $"{bytes:N0} B";
}

public sealed class MediaLibraryIntelligenceReport
{
    public IReadOnlyList<MediaLibraryIntelligenceRow> Rows { get; init; } = [];
    public int MediaFileCount { get; init; }
    public int AnalyzedFileCount { get; init; }
    public int HealthyAssetCount { get; init; }
    public int MissingAssetCount { get; init; }
    public int ChangedAssetCount { get; init; }
    public int UnavailableAssetCount { get; init; }
    public int InvalidMediaCount { get; init; }
    public long TotalIndexedBytes { get; init; }
    public int HealthScore { get; init; }
    public bool HasAssetData { get; init; }
    public string HealthLabel => !HasAssetData ? "No indexed assets" :
        HealthScore >= 90 ? "Excellent" :
        HealthScore >= 75 ? "Good" : HealthScore >= 55 ? "Needs attention" : "Critical";
}

public sealed class MediaLibraryDuplicateReport
{
    public IReadOnlyList<MediaLibraryIntelligenceRow> Rows { get; init; } = [];
    public int GroupCount { get; init; }
    public int DuplicateFileCount { get; init; }
    public long ReclaimableBytes { get; init; }
}
