namespace MovieManager.Core.Entities;

public sealed class SyncServerChange
{
    public long Id { get; set; }
    public int ProfileId { get; set; }
    public string DeviceId { get; set; } = "";
    public long ClientChangeId { get; set; }
    public string EntityType { get; set; } = "";
    public string EntityKey { get; set; } = "";
    public string Operation { get; set; } = "Upsert";
    public string PayloadJson { get; set; } = "{}";
    public long BaseVersion { get; set; }
    public long Version { get; set; }
    public DateTime ChangedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class SyncServerDevice
{
    public int ProfileId { get; set; }
    public string DeviceId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public DateTime FirstSeenUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
    public long LastPulledSequence { get; set; }
    public bool IsRevoked { get; set; }
}

public sealed class SyncServerConflict
{
    public long Id { get; set; }
    public int ProfileId { get; set; }
    public string DeviceId { get; set; } = "";
    public long ClientChangeId { get; set; }
    public string EntityType { get; set; } = "";
    public string EntityKey { get; set; } = "";
    public string Operation { get; set; } = "Upsert";
    public string CurrentOperation { get; set; } = "Delete";
    public long ExpectedVersion { get; set; }
    public long ActualVersion { get; set; }
    public string IncomingPayloadJson { get; set; } = "{}";
    public string CurrentPayloadJson { get; set; } = "{}";
    public DateTime DetectedUtc { get; set; } = DateTime.UtcNow;
    public string Resolution { get; set; } = "Pending";
}
