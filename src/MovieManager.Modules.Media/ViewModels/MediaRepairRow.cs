namespace MovieManager.Modules.Media.ViewModels;

public sealed class MediaRepairRow
{
    public string Kind { get; init; } = "";
    public string Owner { get; init; } = "";
    public string Asset { get; init; } = "";
    public string MissingPath { get; init; } = "";
    public int RecordId { get; init; }
    public string? SuggestedPath { get; set; }
    public string Status => string.IsNullOrWhiteSpace(SuggestedPath) ? "Needs relink" : "Ready to relink";
}
