namespace MovieManager.SyncServer.Contracts;
public sealed record IncomingSyncChange(long ClientChangeId, string EntityType, string EntityKey, string Operation, string PayloadJson, long BaseVersion, DateTime ChangedUtc);
public sealed record PushChangesRequest(int ProtocolVersion, string DeviceId, IReadOnlyList<IncomingSyncChange> Changes);
public sealed record AcceptedSyncChange(long ClientChangeId, string EntityType, string EntityKey, long Version);
public sealed record PushChangesResponse(int Accepted, int Duplicate, IReadOnlyList<AcceptedSyncChange> AcceptedChanges,
    IReadOnlyList<SyncConflictDto> Conflicts, long ServerSequence);
public sealed record SyncConflictDto(long ClientChangeId, string EntityType, string EntityKey,
    string Operation, string CurrentOperation, long ExpectedVersion, long ActualVersion, string CurrentPayloadJson);
public sealed record PullChangesResponse(int ProtocolVersion, string DeviceId, long FromSequence, long ToSequence, IReadOnlyList<ServerChangeDto> Changes);
public sealed record ServerChangeDto(long Sequence, string OriginDeviceId, long ClientChangeId, string EntityType, string EntityKey, string Operation, string PayloadJson, long Version, DateTime ChangedUtc);
public sealed record DeviceDto(string DeviceId, string DisplayName, DateTime FirstSeenUtc, DateTime LastSeenUtc, long LastPulledSequence, bool IsRevoked);
public sealed record DeviceRegistrationRequest(string DeviceId, string DisplayName);
public sealed record ResolveConflictRequest(string Strategy);
public sealed record SyncConflictRecordDto(long Id, string DeviceId, long ClientChangeId, string EntityType,
    string EntityKey, string Operation, string CurrentOperation, long ExpectedVersion, long ActualVersion, string IncomingPayloadJson,
    string CurrentPayloadJson, DateTime DetectedUtc, string Resolution);
public sealed record CreateDeviceCredentialRequest(string Name, IReadOnlyList<string> Permissions);
public sealed record ApiCredentialDto(long Id, int ProfileId, string Name, string Permissions, DateTime CreatedUtc, DateTime? LastUsedUtc);
public sealed record CreatedApiCredentialDto(ApiCredentialDto Credential, string Token);
public sealed record ResolveConflictResponse(long ConflictId, string Resolution, long Version,
    string CurrentOperation, string CurrentPayloadJson);
