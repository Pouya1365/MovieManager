using System.Collections.Generic;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class SubtitleTranslationCue
{
    public int Number { get; init; }
    public string Prefix { get; init; } = "";
    public string Suffix { get; init; } = "\n\n";
    public string Timing { get; init; } = "";
    public string SourceText { get; init; } = "";
    public string TranslatedText { get; set; } = "";
}

public sealed record SubtitleTranslationDocument
{
    public string SourcePath { get; init; } = "";
    public string Header { get; init; } = "";
    public string Trailer { get; init; } = "";
    public string TargetLanguage { get; set; } = "";
    public bool IsWebVtt { get; init; }
    public List<SubtitleTranslationCue> Cues { get; init; } = [];
}


public sealed class SubtitleQualityFinding
{
    public int CueNumber { get; init; }
    public string Severity { get; init; } = "Info";
    public string Category { get; init; } = "";
    public string Message { get; init; } = "";
    public string SuggestedText { get; init; } = "";
    public string Source { get; init; } = "Rule";
    public string CurrentText { get; init; } = "";
}

public sealed class SubtitleQualityReport
{
    public int CueCount { get; init; }
    public int CheckedCueCount { get; init; }
    public int ErrorCount { get; init; }
    public int WarningCount { get; init; }
    public int InfoCount { get; init; }
    public double AverageCharactersPerSecond { get; init; }
    public double QualityScore { get; init; }
    public IReadOnlyList<SubtitleQualityFinding> Findings { get; init; } = [];
}
