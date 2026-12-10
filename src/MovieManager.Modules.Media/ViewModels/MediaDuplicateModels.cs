using System;
using System.Collections.Generic;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class DuplicateAnalysisCandidate
{
    public string Kind { get; set; } = "";
    public string MediaLabel { get; set; } = "";
    public string FilePath { get; set; } = "";
    public long SizeBytes { get; set; }
    public string SizeDisplay => SizeBytes >= 1024L * 1024 * 1024
        ? $"{SizeBytes / 1024d / 1024 / 1024:0.00} GB"
        : SizeBytes >= 1024L * 1024 ? $"{SizeBytes / 1024d / 1024:0.0} MB" : $"{SizeBytes:N0} B";
    public string? Sha256 { get; set; }
    public string? Resolution { get; set; }
    public string? VideoCodec { get; set; }
    public bool IsCatalogued { get; set; }
    public bool IsPreferred { get; set; }
    public bool RecommendedToKeep { get; set; }
    public string RecommendationReason { get; set; } = "";
    public string Status { get; set; } = "Ready";
}

public sealed class DuplicateAnalysisGroup
{
    public string GroupId { get; set; } = Guid.NewGuid().ToString("N");
    public string GroupType { get; set; } = "";
    public string Title { get; set; } = "";
    public string Confidence { get; set; } = "Exact";
    public int FileCount { get; set; }
    public long TotalBytes { get; set; }
    public long ReclaimableBytes { get; set; }
    public string ReclaimableDisplay => ReclaimableBytes >= 1024L * 1024 * 1024
        ? $"{ReclaimableBytes / 1024d / 1024 / 1024:0.00} GB"
        : $"{ReclaimableBytes / 1024d / 1024:0.0} MB";
    public string RecommendedKeepPath { get; set; } = "";
    public string Recommendation { get; set; } = "";
    public List<DuplicateAnalysisCandidate> Files { get; set; } = [];
}

public sealed class DuplicateAnalysisReport
{
    public DateTime GeneratedUtc { get; set; } = DateTime.UtcNow;
    public int FilesInspected { get; set; }
    public int HashesReused { get; set; }
    public int ExactVideoDuplicateGroups { get; set; }
    public int AlternateVersionGroups { get; set; }
    public int DuplicateSubtitleGroups { get; set; }
    public int UncataloguedFiles { get; set; }
    public int ScanErrors { get; set; }
    public long TotalReclaimableBytes { get; set; }
    public string Summary { get; set; } = "";
    public IReadOnlyList<DuplicateAnalysisGroup> Groups { get; set; } = [];
    public IReadOnlyList<DuplicateAnalysisCandidate> Uncatalogued { get; set; } = [];
    public IReadOnlyList<string> Warnings { get; set; } = [];
}
