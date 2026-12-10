namespace MovieManager.Core.Entities;
public sealed class MediaPreservationRecord
{
    public int Id { get; set; }
    public string CatalogType { get; set; } = "Movie";
    public int MediaFileId { get; set; }
    public string FilePathAtCapture { get; set; } = "";
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
    public DateTime CapturedUtc { get; set; } = DateTime.UtcNow;
    public string Status { get; set; } = "Verified";
    public string? Notes { get; set; }
}
