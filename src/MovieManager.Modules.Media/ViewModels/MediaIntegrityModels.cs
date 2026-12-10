using System;
using System.Collections.Generic;
using System.Linq;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class MediaIntegrityRow
{
    public string Kind { get; init; } = "";
    public string Owner { get; init; } = "";
    public string FilePath { get; init; } = "";
    public string Status { get; set; } = "Unknown";
    public long? RecordedSizeBytes { get; init; }
    public long? ActualSizeBytes { get; set; }
    public DateTime? IndexedUtc { get; init; }
    public string Details { get; set; } = "";
    public string SizeDisplay => ActualSizeBytes.HasValue ? FormatSize(ActualSizeBytes.Value) : "—";
    public string RecordedSizeDisplay => RecordedSizeBytes.HasValue ? FormatSize(RecordedSizeBytes.Value) : "—";
    private static string FormatSize(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024d / 1024 / 1024:0.00} GB"
        : bytes >= 1024L * 1024 ? $"{bytes / 1024d / 1024:0.0} MB" : $"{bytes:N0} B";
}

public sealed class MediaIntegrityReport
{
    public IReadOnlyList<MediaIntegrityRow> Rows { get; init; } = [];
    public int TotalCount => Rows.Count;
    public int HealthyCount => Rows.Count(x => x.Status == "Healthy");
    public int MissingCount => Rows.Count(x => x.Status == "Missing");
    public int ChangedCount => Rows.Count(x => x.Status == "Changed");
    public int UnavailableCount => Rows.Count(x => x.Status == "Unavailable");
    public int DuplicatePathCount => Rows.Count(x => x.Status == "Duplicate path");
}
