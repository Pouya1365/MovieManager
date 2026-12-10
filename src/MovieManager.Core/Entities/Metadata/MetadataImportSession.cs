namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class MetadataImportSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string EntityType { get; set; } = "Movie";
    public string Query { get; set; } = "";
    public string Status { get; set; } = "Draft"; // Draft, Ready, Imported, Cancelled, Failed
    public string ProviderPayloadsJson { get; set; } = "{}";
    public string FieldSelectionsJson { get; set; } = "{}";
    public string? ResolvedPreviewJson { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresUtc { get; set; } = DateTime.UtcNow.AddHours(24);
}
