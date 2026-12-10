namespace MovieManager.Core.Entities;
public sealed class ArchiveContainer
{
    public int Id { get; set; }
    public int StorageUnitId { get; set; }
    public ArchiveStorageUnit? StorageUnit { get; set; }
    public int? ParentContainerId { get; set; }
    public string ContainerType { get; set; } = "Box";
    public string Code { get; set; } = "";
    public string? Label { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
