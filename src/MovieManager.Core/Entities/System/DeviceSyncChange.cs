namespace MovieManager.Core.Entities;
public sealed class DeviceSyncChange
{
    public long Id { get; set; }
    public string DeviceId { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string EntityKey { get; set; } = "";
    public string Operation { get; set; } = "Upsert";
    public string PayloadJson { get; set; } = "{}";
    public string State { get; set; } = "Pending"; // Pending, Applied, Conflict, Rejected
    public DateTime ChangedUtc { get; set; } = DateTime.UtcNow;
}
