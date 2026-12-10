namespace MovieManager.Core.Entities;
public sealed class ArchiveDrivePresence
{
    public long Id { get; set; }
    public int StorageUnitId { get; set; }
    public string LastKnownRootPath { get; set; } = "";
    public bool IsOnline { get; set; }
    public long? FreeBytes { get; set; }
    public long? TotalBytes { get; set; }
    public DateTime LastCheckedUtc { get; set; } = DateTime.UtcNow;
}
