namespace MovieManager.Core.Entities;
public sealed class CollectionMarketplacePackage
{
    public long Id { get; set; }
    public Guid PackageGuid { get; set; } = Guid.NewGuid();
    public int OwnerProfileId { get; set; }
    public int? SourceCollectionId { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public string Visibility { get; set; } = "Private"; // Private, LocalNetwork, PublicExport
    public string PackageJson { get; set; } = "{}";
    public string PackageVersion { get; set; } = "1.0";
    public string Status { get; set; } = "Draft";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? PublishedUtc { get; set; }
}
