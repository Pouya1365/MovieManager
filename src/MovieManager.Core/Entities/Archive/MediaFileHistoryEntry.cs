namespace MovieManager.Core.Entities;
public sealed class MediaFileHistoryEntry
{
    public long Id { get; set; }
    public string CatalogType { get; set; } = "Movie";
    public int MediaFileId { get; set; }
    public string Operation { get; set; } = "Scanned";
    public string? OldPath { get; set; }
    public string? NewPath { get; set; }
    public string? Sha256 { get; set; }
    public string? Details { get; set; }
    public DateTime OccurredUtc { get; set; } = DateTime.UtcNow;
}
