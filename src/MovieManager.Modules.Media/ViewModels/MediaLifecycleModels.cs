using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class MediaLifecycleRow
{
    public string MediaKind { get; init; } = "";
    public string Title { get; init; } = "";
    public string FilePath { get; init; } = "";
    public string GroupKey { get; init; } = "";
    public DateTime IndexedUtc { get; init; }
    public int VersionNumber { get; init; }
    public long SizeBytes { get; init; }
    public string LifecycleTier { get; init; } = "";
    public string Recommendation { get; init; } = "";
    public string ProposedArchivePath { get; init; } = "";
    public bool IsArchiveCandidate { get; init; }
    public string AgeDisplay => $"{Math.Max(0, (DateTime.UtcNow - IndexedUtc).TotalDays):N0} days";
    public string SizeDisplay => SizeBytes >= 1024L * 1024 * 1024
        ? $"{SizeBytes / 1024d / 1024 / 1024:0.00} GB"
        : SizeBytes >= 1024L * 1024 ? $"{SizeBytes / 1024d / 1024:0.0} MB" : $"{SizeBytes:N0} B";
}

public sealed class MediaLifecyclePlan
{
    public DateTime GeneratedUtc { get; init; } = DateTime.UtcNow;
    public int HotCount => Rows.Count(x => x.LifecycleTier == "Hot");
    public int WarmCount => Rows.Count(x => x.LifecycleTier == "Warm");
    public int ColdCount => Rows.Count(x => x.LifecycleTier == "Cold");
    public int ArchiveCandidateCount => Rows.Count(x => x.IsArchiveCandidate);
    public long ArchiveCandidateBytes => Rows.Where(x => x.IsArchiveCandidate).Sum(x => x.SizeBytes);
    public string DestinationRoot { get; init; } = "";
    public IReadOnlyList<MediaLifecycleRow> Rows { get; init; } = [];
}

public sealed class MediaLifecyclePolicy
{
    public int HotDays { get; set; } = 30;
    public int ColdDays { get; set; } = 180;
    public int ArchiveAfterDays { get; set; } = 365;
    public int KeepNewestVersions { get; set; } = 1;
    public string? ArchiveRoot { get; set; }
}
