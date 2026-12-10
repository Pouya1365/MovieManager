using System;
using System.Collections.Generic;
using System.Linq;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class MediaOptimizerRow
{
    public string Category { get; set; } = "";
    public string Recommendation { get; set; } = "";
    public string MediaKind { get; init; } = "";
    public string Title { get; init; } = "";
    public string FilePath { get; init; } = "";
    public long SizeBytes { get; set; }
    public long PotentialSavingsBytes { get; set; }
    public string GroupKey { get; init; } = "";
    public string Sha256 { get; set; } = "";
    public string Details { get; set; } = "";

    public string SizeDisplay => FormatSize(SizeBytes);
    public string SavingsDisplay => PotentialSavingsBytes > 0
        ? FormatSize(PotentialSavingsBytes) : "—";

    private static string FormatSize(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024d / 1024 / 1024:0.00} GB"
        : bytes >= 1024L * 1024
            ? $"{bytes / 1024d / 1024:0.0} MB"
            : $"{bytes:N0} B";
}

public sealed class MediaOptimizerReport
{
    public IReadOnlyList<MediaOptimizerRow> Rows { get; init; } = [];
    public int RegisteredFiles => Rows.Count(x => x.Category is "Exact duplicate" or "Alternative version" or "Registered file");
    public int DuplicateGroups { get; init; }
    public IReadOnlyList<MediaOptimizerGroup> Groups { get; init; } = [];
    public int ExactDuplicateCount => Rows.Count(x => x.Category == "Exact duplicate");
    public int AlternativeCount => Rows.Count(x => x.Category == "Alternative version");
    public int UnregisteredCount => Rows.Count(x => x.Category == "Unregistered file");
    public long ExactDuplicateSavingsBytes => Rows.Where(x => x.Category == "Exact duplicate")
        .Sum(x => x.PotentialSavingsBytes);
    public long AlternativeSavingsBytes => Rows.Where(x => x.Category == "Alternative version")
        .Sum(x => x.PotentialSavingsBytes);
    public long UnregisteredBytes => Rows.Where(x => x.Category == "Unregistered file")
        .Sum(x => x.SizeBytes);
}


public sealed class MediaOptimizerGroup
{
    public string GroupType { get; init; } = "";
    public string Title { get; init; } = "";
    public string GroupId { get; init; } = "";
    public int FileCount { get; init; }
    public long TotalBytes { get; init; }
    public long PotentialSavingsBytes { get; init; }
    public string Summary { get; init; } = "";
    public IReadOnlyList<string> FilePaths { get; init; } = [];
    public string TotalSizeDisplay => FormatSize(TotalBytes);
    public string SavingsDisplay => FormatSize(PotentialSavingsBytes);

    private static string FormatSize(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024d / 1024 / 1024:0.00} GB"
        : bytes >= 1024L * 1024
            ? $"{bytes / 1024d / 1024:0.0} MB"
            : $"{bytes:N0} B";
}
