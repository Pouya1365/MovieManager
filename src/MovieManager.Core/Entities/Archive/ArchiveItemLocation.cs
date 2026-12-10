namespace MovieManager.Core.Entities;
public sealed class ArchiveItemLocation
{
    public int Id { get; set; }
    public string InventoryNumber { get; set; } = "";
    public int? MovieFileId { get; set; }
    public MovieFile? MovieFile { get; set; }
    public int? EpisodeFileId { get; set; }
    public EpisodeFile? EpisodeFile { get; set; }
    public int StorageUnitId { get; set; }
    public ArchiveStorageUnit? StorageUnit { get; set; }
    public int? ContainerId { get; set; }
    public ArchiveContainer? Container { get; set; }
    public string? SlotLabel { get; set; }
    public string? FolderPath { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
