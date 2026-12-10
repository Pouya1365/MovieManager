using System.IO;
using System.Collections.Generic;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class SubtitleManagerTargetRow
{
    public string MediaKind { get; init; } = "";
    public int MediaFileId { get; init; }
    public string DisplayName { get; init; } = "";
    public string MediaPath { get; init; } = "";
    public int? SeasonNumber { get; init; }
    public int? EpisodeNumber { get; init; }
    public string SearchTitle { get; init; } = "";
    public string Resolution { get; init; } = "";
    public int? ReleaseYear { get; init; }
    public string MediaFileName { get; init; } = "";
    public long? FileSizeBytes { get; init; }
    public string TargetKey => $"{MediaKind}:{MediaFileId}";
}

public sealed class SubtitleManagerRow
{
    public string MediaKind { get; init; } = "";
    public int TrackId { get; init; }
    public int MediaFileId { get; init; }
    public string Owner { get; init; } = "";
    public string LanguageCode { get; set; } = "und";
    public string Label { get; set; } = "";
    public string FilePath { get; init; } = "";
    public string Codec { get; set; } = "";
    public bool IsDefault { get; set; }
    public bool IsForced { get; init; }
    public bool IsExternal { get; init; }
    public string Availability { get; set; } = "";
    public string FileName => System.IO.Path.GetFileName(FilePath);
    public string TargetKey => $"{MediaKind}:{MediaFileId}";
}

public sealed class SubtitlePreviewData
{
    public string Title { get; init; } = "";
    public string FilePath { get; init; } = "";
    public string Content { get; init; } = "";
}


public sealed class OnlineSubtitleResult
{
    public long FileId { get; init; }
    public string FileName { get; init; } = "";
    public string LanguageCode { get; init; } = "";
    public string Release { get; init; } = "";
    public string Uploader { get; init; } = "";
    public string UploaderRank { get; init; } = "";
    public int DownloadCount { get; init; }
    public int Votes { get; init; }
    public double Rating { get; init; }
    public double FramesPerSecond { get; init; }
    public bool TrustedUploader { get; init; }
    public bool HearingImpaired { get; init; }
    public bool AiTranslated { get; init; }
    public string FeatureTitle { get; init; } = "";
    public int? Year { get; init; }
    public string WebUrl { get; init; } = "";
    public bool MovieHashMatch { get; init; }
    public int MatchScore { get; set; }
    public string MatchReason { get; set; } = "";
    public string MatchConfidence { get; set; } = "Unverified";
    public string MatchWarnings { get; set; } = "";
    public string ProviderId { get; init; } = "opensubtitles";
    public string Summary => $"{LanguageCode} · {DownloadCount:N0} downloads · " +
        (TrustedUploader ? "Trusted uploader" : "Community uploader");
}


public sealed class SubtitleAutomationRow
{
    public string MediaKind { get; init; } = "";
    public int MediaFileId { get; init; }
    public string MediaTitle { get; init; } = "";
    public string MediaPath { get; init; } = "";
    public string LanguageCode { get; init; } = "";
    public string Status { get; init; } = "";
    public string Details { get; init; } = "";
    public string TargetKey => $"{MediaKind}:{MediaFileId}";
    public bool IsMissing => Status == "Missing";
}

public sealed class SubtitleAutomationReport
{
    public DateTime StartedUtc { get; init; }
    public DateTime CompletedUtc { get; init; }
    public int ScannedMediaFiles { get; init; }
    public int MissingSubtitleSlots { get; init; }
    public int HealthySubtitleFiles { get; init; }
    public int MissingSubtitleFiles { get; init; }
    public int InvalidSubtitleFiles { get; init; }
    public int DuplicateSubtitleFiles { get; init; }
    public string ReportPath { get; init; } = "";
    public string CsvReportPath { get; init; } = "";
    public IReadOnlyList<SubtitleAutomationRow> Rows { get; init; } = [];
}
