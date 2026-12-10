using System;
using System.Collections.Generic;
using System.Linq;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class SubtitleIntelligenceRow
{
    public string MediaKind { get; init; } = "";
    public string Owner { get; init; } = "";
    public string LanguageStored { get; init; } = "";
    public string LanguageDetected { get; set; } = "Unknown";
    public string FilePath { get; init; } = "";
    public string Format { get; set; } = "Unknown";
    public string EncodingName { get; set; } = "Unknown";
    public int CueCount { get; set; }
    public int TextLineCount { get; set; }
    public string Status { get; set; } = "Pending";
    public string Recommendation { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Details { get; set; } = "";
    public bool IsDefault { get; init; }
    public bool IsForced { get; init; }
    public bool IsEmbedded { get; init; }
    public bool IsEmbeddedVerified { get; set; }
    public bool IsRegistered { get; init; } = true;
    public string RegistrationStatus => Status == "Missing" ? "Missing" :
        Status == "Unavailable" && !IsRegistered ? "Unverified" :
        IsEmbedded ? IsEmbeddedVerified ? "Embedded" : "Embedded (unverified)" :
        IsRegistered ? "Registered" : "Discovered";
    public bool IsHearingImpaired { get; init; }
    public int? StreamIndex { get; init; }
    public string TimingStatus { get; set; } = "Not checked";
    public string GroupKey { get; init; } = "";
}

public sealed class SubtitleIntelligenceReport
{
    public IReadOnlyList<SubtitleIntelligenceRow> Rows { get; init; } = [];
    public int TotalCount => Rows.Count;
    public int AnalyzedCount => Rows.Count(x => x.Status == "Analyzed");
    public int InvalidCount => Rows.Count(x => x.Status == "Invalid");
    public int DuplicateCount => Rows.Count(x => x.Status == "Duplicate");
    public int PersianCount => Rows.Count(x => x.LanguageDetected.Contains("Persian", StringComparison.OrdinalIgnoreCase));
    public int EnglishCount => Rows.Count(x => x.LanguageDetected.Contains("English", StringComparison.OrdinalIgnoreCase));
    public int EmbeddedCount => Rows.Count(x => x.IsEmbedded);
    public int DiscoveredCount => Rows.Count(x => !x.IsEmbedded && !x.IsRegistered);
    public int HearingImpairedCount => Rows.Count(x => x.IsHearingImpaired);
    public int ForcedCount => Rows.Count(x => x.IsForced);
    public int TimingWarningCount => Rows.Count(x => x.TimingStatus == "Warning");
    public int MissingCount => Rows.Count(x => x.Status == "Missing");
}
