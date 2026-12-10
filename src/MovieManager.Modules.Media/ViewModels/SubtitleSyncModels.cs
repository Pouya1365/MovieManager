using System;

namespace MovieManager.Modules.Media.ViewModels;

public sealed record SubtitleSyncAnchor(
    double SubtitleSeconds,
    double MediaSeconds,
    string Label);

public sealed record SubtitleSyncAnalysis(
    bool IsValid,
    double DelaySeconds,
    double SpeedFactor,
    double Slope,
    double DriftSecondsPerHour,
    double MeanAbsoluteErrorSeconds,
    double MaximumErrorSeconds,
    bool HasDrift,
    string Summary,
    string Details)
{
    public static SubtitleSyncAnalysis Invalid(string message) =>
        new(false, 0, 1, 1, 0, 0, 0, false, message, message);
}

public sealed record SubtitleSyncProfile(
    int ProfileId,
    int MediaFileId,
    string SubtitleKey,
    double DelaySeconds,
    double SpeedFactor,
    DateTime UpdatedUtc);
