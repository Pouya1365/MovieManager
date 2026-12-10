using System.IO;
namespace MovieManager.Core.Entities;

public sealed class MetadataChangeLog
{
    public int Id { get; set; }
    public string CatalogType { get; set; } = "Movie";
    public int CatalogItemId { get; set; }
    public string FieldName { get; set; } = "";
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string SourceProvider { get; set; } = "Manual";
    public string ChangeType { get; set; } = "Update";
    public int? ActorProfileId { get; set; }
    public DateTime ChangedUtc { get; set; } = DateTime.UtcNow;
}
