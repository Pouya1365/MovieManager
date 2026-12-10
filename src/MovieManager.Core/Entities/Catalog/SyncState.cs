using System.IO;
namespace MovieManager.Core.Entities;

public sealed class SyncState
{
    public int Id { get; set; }
    public string EntityName { get; set; } = "";
    public string LocalEntityId { get; set; } = "";
    public string ChangeType { get; set; } = "Upsert";
    public DateTime ChangedUtc { get; set; } = DateTime.UtcNow;
    public bool IsSynced { get; set; }
}
