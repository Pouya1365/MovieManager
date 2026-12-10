namespace MovieManager.Core.Entities;

/// <summary>Explicit relationship between movie, series or episode catalogue records.</summary>
public sealed class CatalogRelationship
{
    public long Id { get; set; }
    public string SourceCatalogType { get; set; } = "Movie";
    public int SourceCatalogId { get; set; }
    public string TargetCatalogType { get; set; } = "Movie";
    public int TargetCatalogId { get; set; }
    public string RelationshipType { get; set; } = "Related";
    public string Source { get; set; } = "User";
    public double Confidence { get; set; } = 1.0;
    public string? Notes { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
