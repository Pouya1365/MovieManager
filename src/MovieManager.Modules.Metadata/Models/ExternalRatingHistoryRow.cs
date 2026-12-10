namespace MovieManager.Modules.Metadata.Models;

public sealed class ExternalRatingHistoryRow
{
    public string Provider { get; init; } = "";
    public string ScoreType { get; init; } = "";
    public double Score { get; init; }
    public double ScaleMaximum { get; init; }
    public string? SourceUrl { get; init; }
    public DateTime CapturedUtc { get; init; }
    public string DisplayScore => $"{Score:0.##}/{ScaleMaximum:0.##}";
}
