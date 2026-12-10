namespace MovieManager.Modules.Metadata.Models;

public sealed class MetadataRepairProposal
{
    public int MovieId { get; init; }
    public string MovieTitle { get; init; } = "";
    public string FieldName { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string? CurrentValue { get; init; }
    public string ProposedValue { get; init; } = "";
    public string SourceProvider { get; init; } = "";
    public int Confidence { get; init; }
    public bool IsSelected { get; set; } = true;
    public string Preview => $"{CurrentValue ?? "(empty)"}  →  {ProposedValue}";
}
