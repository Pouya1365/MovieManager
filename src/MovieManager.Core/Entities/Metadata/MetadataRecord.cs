using System.IO;
namespace MovieManager.Core.Entities;

public sealed class MetadataRecord
{
    public int Id { get; set; }
    public string CatalogType { get; set; } = "Movie";
    public int CatalogItemId { get; set; }
    public string Provider { get; set; } = "";
    public string ProviderItemId { get; set; } = "";
    public string FieldName { get; set; } = "";
    public string? FieldValue { get; set; }
    public DateTime RetrievedUtc { get; set; } = DateTime.UtcNow;
}
