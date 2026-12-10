namespace MovieManager.Core.Entities;
public sealed class MetadataFieldPreference
{
    public long Id { get; set; }
    public string CatalogType { get; set; } = "Movie";
    public string FieldKey { get; set; } = "";
    public string PreferredProvider { get; set; } = "TMDB";
    public bool AllowOllamaFallback { get; set; } = true;
    public bool RequirePreviewApproval { get; set; } = true;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
