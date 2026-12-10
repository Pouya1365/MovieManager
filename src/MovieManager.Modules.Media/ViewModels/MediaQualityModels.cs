using System;
using System.Collections.Generic;
using System.Linq;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class MediaQualityRow
{
    public string MediaKind { get; init; } = "";
    public string GroupKey { get; init; } = "";
    public string Title { get; init; } = "";
    public string FilePath { get; init; } = "";
    public string Resolution { get; set; } = "Unknown";
    public string VideoCodec { get; set; } = "Unknown";
    public string AudioCodec { get; set; } = "Unknown";
    public string Container { get; set; } = "Unknown";
    public int VideoStreamCount { get; set; }
    public int AudioStreamCount { get; set; }
    public int SubtitleStreamCount { get; set; }
    public int? AudioChannels { get; set; }
    public string AudioLayout { get; set; } = "";
    public string AudioSampleRate { get; set; } = "—";
    public string AudioBitrate { get; set; } = "—";
    public string VideoBitrateDisplay { get; set; } = "—";
    public string AudioTrackDetails { get; set; } = "";
    public string SubtitleTrackDetails { get; set; } = "";
    public string AudioStartOffset { get; set; } = "—";
    public string SubtitleStartOffset { get; set; } = "—";
    public string VideoProfile { get; set; } = "";
    public string PixelFormat { get; set; } = "";
    public int? BitDepth { get; set; }
    public string ColorPrimaries { get; set; } = "";
    public string ColorTransfer { get; set; } = "";
    public string DynamicRange { get; set; } = "SDR / Unknown";
    public string FrameRate { get; set; } = "—";
    public string BitrateDisplay { get; set; } = "—";
    public int? DurationSeconds { get; set; }
    public long FileSizeBytes { get; set; }
    public string ExactHash { get; set; } = "";
    public string DuplicateGroup { get; set; } = "";
    public int DuplicateCount { get; set; }
    public int QualityScore { get; set; }
    public string QualityLabel { get; set; } = "Unanalyzed";
    public bool IsRecommended { get; set; }
    public bool IsBalancedRecommended { get; set; }
    public double QualityPerGb { get; set; }
    public string RecommendationLabel { get; set; } = "Pending";
    public string RecommendationReason { get; set; } = "";
    public long PotentialSavingsBytes { get; set; }
    public string PotentialSavingsDisplay => PotentialSavingsBytes >= 1024L * 1024 * 1024
        ? $"{PotentialSavingsBytes / 1024d / 1024 / 1024:0.00} GB"
        : PotentialSavingsBytes >= 1024L * 1024
            ? $"{PotentialSavingsBytes / 1024d / 1024:0.0} MB" : "—";
    public string QualityPerGbDisplay => QualityPerGb > 0 ? $"{QualityPerGb:0.0}" : "—";
    public string AnalysisStatus { get; set; } = "Pending";
    public string DeepCheckStatus { get; set; } = "Not run";
    public string Notes { get; set; } = "";

    public string SizeDisplay => FileSizeBytes >= 1024L * 1024 * 1024
        ? $"{FileSizeBytes / 1024d / 1024 / 1024:0.00} GB"
        : $"{FileSizeBytes / 1024d / 1024:0.0} MB";
}

public sealed class MediaQualityReport
{
    public IReadOnlyList<MediaQualityRow> Rows { get; init; } = [];
    public int TotalCount => Rows.Count;
    public int AnalyzedCount => Rows.Count(x => x.AnalysisStatus == "Analyzed");
    public int RecommendedCount => Rows.Count(x => x.IsRecommended);
    public int PoorCount => Rows.Count(x => x.QualityLabel == "Poor");
    public int InvalidCount => Rows.Count(x => x.QualityLabel == "Invalid");
    public int UnavailableCount => Rows.Count(x => x.AnalysisStatus == "Unavailable");
    public int ComparedGroupCount => Rows.Where(x => x.AnalysisStatus == "Analyzed" && x.QualityLabel != "Invalid")
        .Select(x => x.GroupKey).Distinct().Count();
    public int BalancedRecommendationCount => Rows.Count(x => x.IsBalancedRecommended);
    public long PotentialSavingsBytes => Rows.Where(x => x.IsBalancedRecommended)
        .Sum(x => x.PotentialSavingsBytes);
    public string PotentialSavingsDisplay => PotentialSavingsBytes >= 1024L * 1024 * 1024
        ? $"{PotentialSavingsBytes / 1024d / 1024 / 1024:0.00} GB"
        : PotentialSavingsBytes >= 1024L * 1024
            ? $"{PotentialSavingsBytes / 1024d / 1024:0.0} MB" : "0 MB";
}

public sealed class MediaDuplicateGroup
{
    public string Sha256 { get; init; } = "";
    public long SizeBytes { get; init; }
    public IReadOnlyList<string> FilePaths { get; init; } = [];
    public int Count => FilePaths.Count;
    public string SizeDisplay => SizeBytes >= 1024L * 1024 * 1024
        ? $"{SizeBytes / 1024d / 1024 / 1024:0.00} GB"
        : $"{SizeBytes / 1024d / 1024:0.0} MB";
}
