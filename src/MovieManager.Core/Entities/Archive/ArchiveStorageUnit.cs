namespace MovieManager.Core.Entities;
public sealed class ArchiveStorageUnit
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string DeviceType { get; set; } = "ExternalHdd";
    public string? VolumeSerial { get; set; }
    public string? VolumeGuid { get; set; }
    public string? RootPath { get; set; }
    public long? CapacityBytes { get; set; }
    public string? PhysicalLocation { get; set; }
    public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
