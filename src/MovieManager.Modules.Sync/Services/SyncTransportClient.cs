using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Net.Http.Json;
using System.Text.Json;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Sync.Services;

public sealed record SyncPushChange(long ClientChangeId, string EntityType, string EntityKey,
    string Operation, string PayloadJson, long BaseVersion, DateTime ChangedUtc);
public sealed record SyncPushRequest(int ProtocolVersion, string DeviceId, IReadOnlyList<SyncPushChange> Changes);
public sealed record SyncConflictResult(long ClientChangeId, string EntityType, string EntityKey, string Operation, string CurrentOperation,
    long ExpectedVersion, long ActualVersion, string CurrentPayloadJson);
public sealed record SyncAcceptedChange(long ClientChangeId, string EntityType, string EntityKey, long Version);
public sealed record SyncPushResult(int Accepted, int Duplicate, IReadOnlyList<SyncAcceptedChange> AcceptedChanges,
    IReadOnlyList<SyncConflictResult> Conflicts, long ServerSequence);
public sealed record SyncServerChangeResult(long Sequence, string OriginDeviceId, long ClientChangeId,
    string EntityType, string EntityKey, string Operation, string PayloadJson, long Version, DateTime ChangedUtc);
public sealed record SyncPullResult(int ProtocolVersion, string DeviceId, long FromSequence,
    long ToSequence, IReadOnlyList<SyncServerChangeResult> Changes);
public sealed record SyncDeviceResult(string DeviceId, string DisplayName, DateTime FirstSeenUtc,
    DateTime LastSeenUtc, long LastPulledSequence, bool IsRevoked);
public sealed record SyncApiCredential(long Id, int ProfileId, string Name, string Permissions, DateTime CreatedUtc, DateTime? LastUsedUtc);
public sealed record CreatedSyncApiCredential(SyncApiCredential Credential, string Token);
public sealed record SyncConflictRecord(long Id, string DeviceId, long ClientChangeId, string EntityType,
    string EntityKey, string Operation, string CurrentOperation, long ExpectedVersion, long ActualVersion, string IncomingPayloadJson,
    string CurrentPayloadJson, DateTime DetectedUtc, string Resolution);
public sealed record SyncResolveConflictResult(long ConflictId, string Resolution, long Version,
    string CurrentOperation, string CurrentPayloadJson);

/// <summary>
/// HTTPS transport for the versioned sync protocol. Pull batches are applied through the
/// profile-aware transactional domain applier before their durable cursor is committed.
/// </summary>
public sealed class SyncTransportClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly DeviceSyncJournalService _journal;
    private readonly string _deviceId;
    private readonly string? _profileSyncKey;
    private readonly string _scopeKey;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private string ScopeDirectory => Path.Combine(DatabaseBootstrapper.DataDirectory, "Sync", "Scopes", _scopeKey);
    private string CursorPath => Path.Combine(ScopeDirectory, "server-cursor.json");
    private string VersionPath => Path.Combine(ScopeDirectory, "entity-versions.json");
    private static readonly SemaphoreSlim StateGate = new(1, 1);

    public SyncTransportClient(Uri serverBaseUri, string bearerToken, HttpClient? httpClient = null,
        DeviceSyncJournalService? journal = null, string? profileSyncKey = null)
    {
        if (serverBaseUri.Scheme != Uri.UriSchemeHttps && !serverBaseUri.IsLoopback)
            throw new ArgumentException("HTTPS is required for remote sync endpoints.", nameof(serverBaseUri));
        if (string.IsNullOrWhiteSpace(bearerToken)) throw new ArgumentException("A bearer token is required.", nameof(bearerToken));
        if (!string.IsNullOrWhiteSpace(profileSyncKey))
        {
            if (!Guid.TryParse(profileSyncKey, out var parsedProfileKey))
                throw new ArgumentException("Profile sync key must be a GUID.", nameof(profileSyncKey));
            _profileSyncKey = parsedProfileKey.ToString("N");
        }
        var scopeMaterial = serverBaseUri.GetLeftPart(UriPartial.Authority) + "|" +
            (_profileSyncKey ?? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(bearerToken))));
        _scopeKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scopeMaterial)))[..24].ToLowerInvariant();
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { BaseAddress = serverBaseUri, Timeout = TimeSpan.FromSeconds(45) };
        if (_http.BaseAddress is null) _http.BaseAddress = serverBaseUri;
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        _journal = journal ?? new DeviceSyncJournalService();
        _deviceId = _journal.DeviceId;
        _http.DefaultRequestHeaders.Remove("X-MovieManager-Device");
        _http.DefaultRequestHeaders.Add("X-MovieManager-Device", _deviceId);
    }

    public string DeviceId => _deviceId;
    public string? ProfileSyncKey => _profileSyncKey;

    /// <summary>Checks reachability of the configured sync endpoint without sending user data.</summary>
    public async Task<bool> ProbeServerAsync(CancellationToken ct = default)
    {
        using var response = await _http.GetAsync("health", HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }

    public async Task<SyncDeviceResult> RegisterAsync(string displayName, CancellationToken ct = default)
    {
        using var response = await _http.PostAsJsonAsync("v1/devices/register",
            new { DeviceId = _deviceId, DisplayName = displayName }, JsonOptions, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SyncDeviceResult>(JsonOptions, ct))
            ?? throw new InvalidDataException("Server returned an empty device registration response.");
    }

    public async Task<SyncPushResult> PushPendingAsync(int take = 500, CancellationToken ct = default)
    {
        var pending = await _journal.ExportPendingForProfileAsync(_profileSyncKey, Math.Clamp(take, 1, 500), ct);
        var versions = await LoadVersionsAsync(ct);
        var workingVersions = new Dictionary<string, long>(versions, StringComparer.Ordinal);
        var outbound = new List<SyncPushChange>();
        foreach (var change in pending.Changes.OrderBy(x => x.Id))
        {
            var key = VersionKey(change.EntityType, change.EntityKey);
            var baseVersion = workingVersions.GetValueOrDefault(key);
            outbound.Add(new SyncPushChange(change.Id, change.EntityType, change.EntityKey,
                change.Operation, change.PayloadJson, baseVersion, change.ChangedUtc));
            workingVersions[key] = baseVersion + 1;
        }
        var request = new SyncPushRequest(1, _deviceId, outbound);
        using var response = await _http.PostAsJsonAsync("v1/sync/push", request, JsonOptions, ct);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<SyncPushResult>(JsonOptions, ct)
            ?? throw new InvalidDataException("Server returned an empty push response.");
        var conflicts = result.Conflicts.Select(x => x.ClientChangeId).ToHashSet();
        var acknowledged = result.AcceptedChanges.Select(x => x.ClientChangeId).Distinct().ToArray();
        foreach (var item in result.AcceptedChanges)
            versions[VersionKey(item.EntityType, item.EntityKey)] = item.Version;
        foreach (var item in result.Conflicts)
            versions[VersionKey(item.EntityType, item.EntityKey)] = item.ActualVersion;
        // Persist server versions before acknowledging local journal rows. A crash can then safely retry
        // the same idempotent request instead of losing the optimistic-concurrency version.
        await SaveVersionsAsync(versions, ct);
        await _journal.MarkStateAsync(acknowledged, "Applied", ct);
        await _journal.MarkStateAsync(conflicts, "Conflict", ct);
        return result;
    }

    public async Task<SyncPullResult> PullAsync(int take = 250, CancellationToken ct = default)
    {
        var cursor = await LoadCursorAsync(ct);
        var uri = $"v1/sync/pull?since={cursor}&take={Math.Clamp(take, 1, 500)}";
        using var response = await _http.GetAsync(uri, ct);
        response.EnsureSuccessStatusCode();
        var batch = await response.Content.ReadFromJsonAsync<SyncPullResult>(JsonOptions, ct)
            ?? throw new InvalidDataException("Server returned an empty pull response.");
        if (batch.ProtocolVersion != 1 || batch.DeviceId != _deviceId || batch.Changes is null ||
            batch.FromSequence != cursor || batch.ToSequence < cursor ||
            batch.Changes.Any(x => x.Sequence <= cursor || x.Sequence > batch.ToSequence) ||
            !batch.Changes.Select(x => x.Sequence).SequenceEqual(batch.Changes.Select(x => x.Sequence).OrderBy(x => x)))
            throw new InvalidDataException("Server returned an incompatible or malformed pull envelope.");
        // The server account can contain several local profiles. Filter profile envelopes before
        // domain application; each profile keeps its own cursor, so skipping another profile's
        // rows here cannot consume that other profile's stream.
        var filtered = batch.Changes.Where(BelongsToThisProfile).ToList();
        return batch with { Changes = filtered };
    }

    public async Task<SyncPullResult> PullAndApplyAsync(SyncDomainChangeApplier? applier = null,
        int take = 250, CancellationToken ct = default)
    {
        var batch = await PullAsync(take, ct);
        await (applier ?? new SyncDomainChangeApplier()).ApplyAndCommitAsync(this, batch, ct);
        return batch;
    }

    /// <summary>Call only after the caller has durably applied the returned batch.</summary>
    public async Task CommitPulledBatchAsync(SyncPullResult batch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.DeviceId != _deviceId) throw new InvalidOperationException("Pull batch belongs to another device.");
        var versions = await LoadVersionsAsync(ct);
        foreach (var change in batch.Changes)
        {
            var key = VersionKey(change.EntityType, change.EntityKey);
            versions[key] = Math.Max(versions.GetValueOrDefault(key), change.Version);
        }
        await SaveVersionsAsync(versions, ct);
        await SaveCursorAsync(batch.ToSequence, ct);
    }

    private async Task SaveCursorAsync(long sequence, CancellationToken ct = default)
    {
        var current = await LoadCursorAsync(ct);
        if (sequence < current) throw new InvalidOperationException("Sync cursor cannot move backwards.");
        var temp = CursorPath + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(CursorPath)!);
        await using (var stream = File.Create(temp))
            await JsonSerializer.SerializeAsync(stream, new { Sequence = sequence, UpdatedUtc = DateTime.UtcNow }, JsonOptions, ct);
        File.Move(temp, CursorPath, true);
    }

    public async Task<IReadOnlyList<SyncDeviceResult>> GetDevicesAsync(CancellationToken ct = default)
    {
        using var response = await _http.GetAsync("v1/devices", ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<SyncDeviceResult>>(JsonOptions, ct) ?? [];
    }

    public async Task<IReadOnlyList<SyncApiCredential>> GetCredentialsAsync(CancellationToken ct = default)
    {
        using var response = await _http.GetAsync("v1/credentials", ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<SyncApiCredential>>(JsonOptions, ct) ?? [];
    }

    public async Task<CreatedSyncApiCredential> CreateCredentialAsync(string name,
        IEnumerable<string> permissions, CancellationToken ct = default)
    {
        using var response = await _http.PostAsJsonAsync("v1/credentials",
            new { Name = name, Permissions = permissions.ToArray() }, JsonOptions, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CreatedSyncApiCredential>(JsonOptions, ct)
            ?? throw new InvalidDataException("Server returned an empty credential response.");
    }

    public async Task RevokeCredentialAsync(long credentialId, CancellationToken ct = default)
    {
        if (credentialId <= 0) throw new ArgumentOutOfRangeException(nameof(credentialId));
        using var response = await _http.DeleteAsync($"v1/credentials/{credentialId}", ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task<IReadOnlyList<SyncConflictRecord>> GetPendingConflictsAsync(CancellationToken ct = default)
    {
        using var response = await _http.GetAsync("v1/sync/conflicts", ct);
        response.EnsureSuccessStatusCode();
        var conflicts = await response.Content.ReadFromJsonAsync<List<SyncConflictRecord>>(JsonOptions, ct) ?? [];
        return conflicts.Where(x => x.EntityType is "Movie" or "TvSeries" ||
            BelongsToProfilePayload(x.EntityType, x.IncomingPayloadJson)).ToList();
    }

    public async Task ResolveConflictAsync(long conflictId, bool acceptClientChange, CancellationToken ct = default)
    {
        if (conflictId <= 0) throw new ArgumentOutOfRangeException(nameof(conflictId));
        var conflicts = await GetPendingConflictsAsync(ct);
        var conflict = conflicts.FirstOrDefault(x => x.Id == conflictId)
            ?? throw new KeyNotFoundException("Pending sync conflict was not found.");
        using var response = await _http.PostAsJsonAsync($"v1/sync/conflicts/{conflictId}/resolve",
            new { Strategy = acceptClientChange ? "accept-client" : "keep-server" }, JsonOptions, ct);
        response.EnsureSuccessStatusCode();
        var resolution = await response.Content.ReadFromJsonAsync<SyncResolveConflictResult>(JsonOptions, ct)
            ?? throw new InvalidDataException("Server returned an empty conflict resolution response.");
        var versions = await LoadVersionsAsync(ct);
        versions[VersionKey(conflict.EntityType, conflict.EntityKey)] = resolution.Version;
        await SaveVersionsAsync(versions, ct);
        if (acceptClientChange) await _journal.RequeueAsync([conflict.ClientChangeId], ct);
        else
        {
            var latest = conflict with
            {
                ActualVersion = resolution.Version,
                CurrentOperation = resolution.CurrentOperation,
                CurrentPayloadJson = resolution.CurrentPayloadJson
            };
            await new SyncDomainChangeApplier().ApplyConflictServerPayloadAsync(latest, ct);
            await _journal.MarkStateAsync([conflict.ClientChangeId], "Rejected", ct);
        }
    }

    public async Task RevokeDeviceAsync(string deviceId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(deviceId, out _)) throw new ArgumentException("Invalid device ID.", nameof(deviceId));
        using var response = await _http.PostAsync($"v1/devices/{Uri.EscapeDataString(deviceId)}/revoke", null, ct);
        response.EnsureSuccessStatusCode();
    }

    private bool BelongsToThisProfile(SyncServerChangeResult change)
    {
        if (change.EntityType is "Movie" or "TvSeries") return true;
        if (change.EntityType is not ("WatchHistory" or "ProfileFavorite" or
            "ProfileCatalogWatchState" or "WatchSchedule"))
            throw new NotSupportedException($"Sync entity type '{change.EntityType}' is not supported by this client.");
        return BelongsToProfilePayload(change.EntityType, change.PayloadJson);
    }

    private bool BelongsToProfilePayload(string entityType, string payloadJson)
    {
        if (entityType is "Movie" or "TvSeries") return true;
        if (string.IsNullOrWhiteSpace(_profileSyncKey)) return false;
        try
        {
            using var payload = JsonDocument.Parse(payloadJson);
            return payload.RootElement.ValueKind == JsonValueKind.Object &&
                payload.RootElement.TryGetProperty("profileSyncKey", out var key) &&
                key.ValueKind == JsonValueKind.String &&
                string.Equals(key.GetString(), _profileSyncKey, StringComparison.Ordinal);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Server returned an invalid profile-scoped sync payload.", ex);
        }
    }

    private static string VersionKey(string entityType, string entityKey) => entityType + "|" + entityKey;

    private async Task<Dictionary<string, long>> LoadVersionsAsync(CancellationToken ct)
    {
        if (!File.Exists(VersionPath)) return new Dictionary<string, long>(StringComparer.Ordinal);
        try
        {
            await using var stream = File.OpenRead(VersionPath);
            return await JsonSerializer.DeserializeAsync<Dictionary<string, long>>(stream, JsonOptions, ct)
                ?? new Dictionary<string, long>(StringComparer.Ordinal);
        }
        catch (JsonException) { return new Dictionary<string, long>(StringComparer.Ordinal); }
    }

    private async Task SaveVersionsAsync(Dictionary<string, long> versions, CancellationToken ct)
    {
        await StateGate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(VersionPath)!);
            var temp = VersionPath + ".tmp";
            await using (var stream = File.Create(temp))
                await JsonSerializer.SerializeAsync(stream, versions, JsonOptions, ct);
            File.Move(temp, VersionPath, true);
        }
        finally { StateGate.Release(); }
    }

    private async Task<long> LoadCursorAsync(CancellationToken ct)
    {
        if (!File.Exists(CursorPath)) return 0;
        try
        {
            await using var stream = File.OpenRead(CursorPath);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            return doc.RootElement.TryGetProperty("sequence", out var value) && value.TryGetInt64(out var cursor)
                ? Math.Max(0, cursor) : 0;
        }
        catch (JsonException) { return 0; }
    }
    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
