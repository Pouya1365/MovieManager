namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class MetadataFieldSource
{
    public int Id { get; set; }
    public string EntityType { get; set; } = "Movie";
    public int EntityId { get; set; }
    public string FieldName { get; set; } = "";
    public string Provider { get; set; } = "Manual";
    public string? ProviderItemId { get; set; }
    public bool IsUserLocked { get; set; }
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
