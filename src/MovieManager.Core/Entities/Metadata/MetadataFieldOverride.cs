using System.IO;
namespace MovieManager.Core.Entities;

public sealed class MetadataFieldOverride
{
    public int Id { get; set; }
    public string CatalogType { get; set; } = "Movie";
    public int CatalogItemId { get; set; }
    public string FieldName { get; set; } = "";
    public string Value { get; set; } = "";
    public string SourceProvider { get; set; } = "Manual";
    public bool IsManual { get; set; }
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
