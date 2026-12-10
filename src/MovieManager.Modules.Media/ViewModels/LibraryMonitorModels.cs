using System.IO;
using System;
using System.Collections.Generic;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class LibraryMonitorFile
{
    public string Path { get; set; } = "";
    public string RootPath { get; set; } = "";
    public string Kind { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTime LastWriteUtc { get; set; }
    public DateTime FirstSeenUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }
    public string? Sha256 { get; set; }
    public string Status { get; set; } = "Ready";
    public string Details { get; set; } = "";
    public bool IsCatalogued { get; set; }
    public bool IsAcknowledged { get; set; }
    public bool NeedsHashVerification { get; set; }
    public string SizeDisplay => SizeBytes >= 1024L * 1024 * 1024
        ? $"{SizeBytes / 1024d / 1024 / 1024:0.00} GB"
        : SizeBytes >= 1024L * 1024 ? $"{SizeBytes / 1024d / 1024:0.0} MB" : $"{SizeBytes:N0} B";
}

public sealed class LibraryMonitorEvent
{
    public string EventId { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime OccurredUtc { get; set; } = DateTime.UtcNow;
    public string ChangeType { get; set; } = "";
    public string Path { get; set; } = "";
    public string? OldPath { get; set; }
    public string RootPath { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Message { get; set; } = "";
}

public sealed class LibraryDailyReport
{
    public DateTime ReportDate { get; set; } = DateTime.UtcNow.Date;
    public DateTime GeneratedUtc { get; set; } = DateTime.UtcNow;
    public int RootsScanned { get; set; }
    public int FilesScanned { get; set; }
    public int NewFiles { get; set; }
    public int NewSubtitles { get; set; }
    public int MissingFiles { get; set; }
    public int ChangedFiles { get; set; }
    public int UnstableFiles { get; set; }
    public int UnavailableFiles { get; set; }
    public int UntrackedFiles { get; set; }
    public int IncompleteTransfers { get; set; }
    public int ScanErrors { get; set; }
    public string Summary { get; set; } = "";
}

public sealed class LibraryMonitorDashboard
{
    public bool IsMonitoring { get; set; }
    public DateTime? LastScanUtc { get; set; }
    public string Status { get; set; } = "";
    public IReadOnlyList<LibraryMonitorFile> Files { get; set; } = [];
    public IReadOnlyList<LibraryMonitorEvent> Events { get; set; } = [];
    public IReadOnlyList<LibraryDailyReport> Reports { get; set; } = [];
    public int IssueCount { get; set; }
    public int NewFileCount { get; set; }
    public int MissingCount { get; set; }
    public int ChangedCount { get; set; }
    public int SubtitleCount { get; set; }
}

public sealed class LibraryMonitorState
{
    public int Version { get; set; } = 1;
    public bool MonitoringEnabled { get; set; }
    public DateTime? LastScanUtc { get; set; }
    public List<LibraryMonitorFile> Files { get; set; } = [];
    public List<LibraryMonitorEvent> Events { get; set; } = [];
    public List<LibraryDailyReport> Reports { get; set; } = [];
    public List<LibraryStorageSnapshot> StorageSnapshots { get; set; } = [];
}


public sealed class LibraryStorageSnapshot
{
    public DateTime CapturedUtc { get; set; } = DateTime.UtcNow;
    public string RootPath { get; set; } = "";
    public string DriveName { get; set; } = "";
    public long TotalBytes { get; set; }
    public long AvailableBytes { get; set; }
    public long LibraryBytes { get; set; }
    public int FileCount { get; set; }
}

public sealed class LibraryRootHealthInsight
{
    public string RootPath { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string DriveName { get; set; } = "";
    public long TotalBytes { get; set; }
    public long AvailableBytes { get; set; }
    public long LibraryBytes { get; set; }
    public int FileCount { get; set; }
    public double FreePercent { get; set; }
    public double? DailyGrowthBytes { get; set; }
    public double? EstimatedDaysUntilLowSpace { get; set; }
    public string CapacityStatus { get; set; } = "Unknown";
    public string Recommendation { get; set; } = "";
    public string DailyGrowthDisplay => DailyGrowthBytes.HasValue
        ? $"{DailyGrowthBytes.Value / 1024d / 1024:0.0} MB/day" : "Insufficient data";
    public string DaysToThresholdDisplay => EstimatedDaysUntilLowSpace.HasValue
        ? $"{EstimatedDaysUntilLowSpace.Value:0} days" : "Not forecast";
    public string LibrarySizeDisplay => LibraryBytes >= 1024L * 1024 * 1024
        ? $"{LibraryBytes / 1024d / 1024 / 1024:0.0} GB" : $"{LibraryBytes / 1024d / 1024:0.0} MB";
}

public sealed class LibraryHealthFinding
{
    public string Severity { get; set; } = "Info";
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public string Details { get; set; } = "";
    public string Recommendation { get; set; } = "";
    public string? RootPath { get; set; }
    public int ScoreImpact { get; set; }
}

public sealed class LibraryIntelligenceReport
{
    public DateTime GeneratedUtc { get; set; } = DateTime.UtcNow;
    public int HealthScore { get; set; } = 100;
    public string HealthLabel { get; set; } = "Healthy";
    public string Summary { get; set; } = "";
    public int CriticalFindings { get; set; }
    public int WarningFindings { get; set; }
    public int InfoFindings { get; set; }
    public long TotalLibraryBytes { get; set; }
    public long TotalAvailableBytes { get; set; }
    public IReadOnlyList<LibraryRootHealthInsight> Roots { get; set; } = [];
    public IReadOnlyList<LibraryHealthFinding> Findings { get; set; } = [];
    public IReadOnlyList<string> Limitations { get; set; } = [];
}
