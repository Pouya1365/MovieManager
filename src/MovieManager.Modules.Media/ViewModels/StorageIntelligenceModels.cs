using System;
using System.Collections.Generic;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class StorageTierRoot
{
    public string RootPath { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Tier { get; set; } = "Unclassified";
    public string VolumeKey { get; set; } = "";
    public long FreeBytes { get; set; }
    public string FreeDisplay => StorageDashboardSnapshot.FormatBytes(FreeBytes);
}

public sealed class StorageRecommendation
{
    public string RecommendationId { get; set; } = Guid.NewGuid().ToString("N");
    public string MediaKind { get; set; } = "";
    public int FileId { get; set; }
    public string Title { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string SourceRoot { get; set; } = "";
    public string SourceTier { get; set; } = "";
    public string TargetTier { get; set; } = "";
    public string SuggestedDestinationRoot { get; set; } = "";
    public long SizeBytes { get; set; }
    public string SizeDisplay => StorageDashboardSnapshot.FormatBytes(SizeBytes);
    public string UsageClass { get; set; } = "Warm";
    public int UsageScore { get; set; }
    public DateTime? LastPlayedUtc { get; set; }
    public int PlayCount { get; set; }
    public string Reason { get; set; } = "";
    public string Status { get; set; } = "Suggested";
    public string DestinationDisplay => string.IsNullOrWhiteSpace(SuggestedDestinationRoot)
        ? "No matching destination tier"
        : SuggestedDestinationRoot;
}

public sealed class StorageBenchmarkResult
{
    public string RootPath { get; init; } = "";
    public string FilePath { get; init; } = "";
    public long BytesRead { get; init; }
    public double ElapsedSeconds { get; init; }
    public double ReadMegabytesPerSecond { get; init; }
    public string Classification => ReadMegabytesPerSecond < 20 ? "Slow read" :
        ReadMegabytesPerSecond < 80 ? "Moderate" : "Good";
    public string ThroughputDisplay => $"{ReadMegabytesPerSecond:0.0} MB/s";
    public string Note { get; init; } = "";
}

public sealed class StorageIntelligenceReport
{
    public DateTime GeneratedUtc { get; init; } = DateTime.UtcNow;
    public IReadOnlyList<StorageTierRoot> Roots { get; init; } = [];
    public IReadOnlyList<StorageRecommendation> Recommendations { get; init; } = [];
    public int HotCount { get; init; }
    public int WarmCount { get; init; }
    public int ColdCount { get; init; }
    public int UnplacedCount { get; init; }
    public string GeneratedDisplay => GeneratedUtc.ToLocalTime().ToString("g");
}
