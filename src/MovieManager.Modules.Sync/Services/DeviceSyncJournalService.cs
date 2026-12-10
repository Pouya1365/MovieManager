using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Sync;

namespace MovieManager.Modules.Sync.Services;

public sealed record DeviceSyncEnvelope(int ProtocolVersion, string DeviceId, DateTime CreatedUtc,
    IReadOnlyList<DeviceSyncChange> Changes);

/// <summary>
/// Durable outbound change journal and versioned export contract used by the authenticated sync transport.

/// </summary>
public sealed class DeviceSyncJournalService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    { WriteIndented = true };
    private static readonly HashSet<string> SupportedEntities = new(StringComparer.OrdinalIgnoreCase)
    { "Movie", "TvSeries", "WatchHistory", "ProfileFavorite", "ProfileCatalogWatchState", "WatchSchedule" };

    public string DeviceId => DeviceIdentityProvider.GetOrCreateDeviceId();

    public async Task<long> RecordChangeAsync(string entityType, string entityKey, string operation,
        string payloadJson, CancellationToken ct = default)
    {
        if (!SupportedEntities.Contains(entityType)) throw new ArgumentException("Entity type is not sync-enabled.", nameof(entityType));
        if (string.IsNullOrWhiteSpace(entityKey) || entityKey.Length > 200) throw new ArgumentException("Invalid entity key.", nameof(entityKey));
        if (operation is not ("Upsert" or "Delete")) throw new ArgumentException("Unsupported sync operation.", nameof(operation));
        if (string.IsNullOrWhiteSpace(payloadJson) || payloadJson.Length > 1_000_000)
            throw new ArgumentException("Payload is empty or exceeds the 1 MB limit.", nameof(payloadJson));
        using (JsonDocument.Parse(payloadJson)) { }
        await using var db = DatabaseBootstrapper.CreateContext();
        var row = new DeviceSyncChange
        {
            DeviceId = DeviceId, EntityType = entityType, EntityKey = entityKey,
            Operation = operation, PayloadJson = payloadJson, State = "Pending", ChangedUtc = DateTime.UtcNow
        };
        db.DeviceSyncChanges.Add(row);
        await db.SaveChangesAsync(ct);
        return row.Id;
    }

    public async Task<DeviceSyncEnvelope> ExportPendingAsync(int take = 500, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var changes = await db.DeviceSyncChanges.AsNoTracking()
            .Where(x => x.DeviceId == DeviceId && x.State == "Pending")
            .OrderBy(x => x.Id).Take(Math.Clamp(take, 1, 2000)).ToListAsync(ct);
        return new DeviceSyncEnvelope(1, DeviceId, DateTime.UtcNow, changes);
    }

    /// <summary>
    /// Exports only global catalog rows and profile-scoped rows belonging to the selected stable profile.
    /// When no profile key is supplied, profile-scoped records are withheld rather than leaked to another account.
    /// </summary>
    public async Task<DeviceSyncEnvelope> ExportPendingForProfileAsync(string? profileSyncKey,
        int take = 500, CancellationToken ct = default)
    {
        var limit = Math.Clamp(take, 1, 500);
        await using var db = DatabaseBootstrapper.CreateContext();
        var baseQuery = db.DeviceSyncChanges.AsNoTracking()
            .Where(x => x.DeviceId == DeviceId && x.State == "Pending");
        var global = await baseQuery.Where(x => x.EntityType == "Movie" || x.EntityType == "TvSeries")
            .OrderBy(x => x.Id).Take(limit).ToListAsync(ct);
        var scopedRows = await baseQuery.Where(x => x.EntityType == "WatchHistory" ||
                x.EntityType == "ProfileFavorite" || x.EntityType == "ProfileCatalogWatchState" ||
                x.EntityType == "WatchSchedule")
            .OrderBy(x => x.Id).ToListAsync(ct);
        var scoped = new List<DeviceSyncChange>();
        if (!string.IsNullOrWhiteSpace(profileSyncKey))
        {
            foreach (var row in scopedRows)
            {
                try
                {
                    using var payload = JsonDocument.Parse(row.PayloadJson);
                    if (payload.RootElement.ValueKind != JsonValueKind.Object) continue;
                    if (payload.RootElement.TryGetProperty("profileSyncKey", out var key) &&
                        key.ValueKind == JsonValueKind.String &&
                        string.Equals(key.GetString(), profileSyncKey, StringComparison.Ordinal))
                        scoped.Add(row);
                }
                catch (JsonException) { /* malformed rows remain pending for diagnosis */ }
            }
        }
        var changes = global.Concat(scoped).OrderBy(x => x.Id).Take(limit).ToList();
        return new DeviceSyncEnvelope(1, DeviceId, DateTime.UtcNow, changes);
    }

    public async Task MarkStateAsync(IEnumerable<long> changeIds, string state, CancellationToken ct = default)
    {
        if (state is not ("Applied" or "Conflict" or "Rejected")) throw new ArgumentException("Invalid sync state.", nameof(state));
        var ids = changeIds.Where(x => x > 0).Distinct().Take(2000).ToArray();
        if (ids.Length == 0) return;
        await using var db = DatabaseBootstrapper.CreateContext();
        var rows = await db.DeviceSyncChanges.Where(x => x.DeviceId == DeviceId && ids.Contains(x.Id)).ToListAsync(ct);
        foreach (var row in rows) row.State = state;
        await db.SaveChangesAsync(ct);
    }

    public async Task RequeueAsync(IEnumerable<long> changeIds, CancellationToken ct = default)
    {
        var ids = changeIds.Where(x => x > 0).Distinct().Take(2000).ToArray();
        if (ids.Length == 0) return;
        await using var db = DatabaseBootstrapper.CreateContext();
        var rows = await db.DeviceSyncChanges.Where(x => x.DeviceId == DeviceId && ids.Contains(x.Id)).ToListAsync(ct);
        foreach (var row in rows) row.State = "Pending";
        await db.SaveChangesAsync(ct);
    }

    public async Task<SyncJournalSummary> GetSummaryForProfileAsync(string? profileSyncKey,
        CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var rows = await db.DeviceSyncChanges.AsNoTracking()
            .Where(x => x.DeviceId == DeviceId).ToListAsync(ct);
        var scopedKey = string.IsNullOrWhiteSpace(profileSyncKey) ? null : profileSyncKey;
        bool Belongs(DeviceSyncChange row)
        {
            if (row.EntityType is "Movie" or "TvSeries") return true;
            if (scopedKey is null) return false;
            try
            {
                using var payload = JsonDocument.Parse(row.PayloadJson);
                return payload.RootElement.ValueKind == JsonValueKind.Object &&
                    payload.RootElement.TryGetProperty("profileSyncKey", out var key) &&
                    key.ValueKind == JsonValueKind.String &&
                    string.Equals(key.GetString(), scopedKey, StringComparison.Ordinal);
            }
            catch (JsonException) { return false; }
        }
        var visible = rows.Where(Belongs).ToArray();
        return new SyncJournalSummary(
            visible.LongCount(x => x.State == "Pending"),
            visible.LongCount(x => x.State == "Applied"),
            visible.LongCount(x => x.State == "Conflict"),
            visible.LongCount(x => x.State == "Rejected"),
            visible.LongCount(x => x.State is not ("Pending" or "Applied" or "Conflict" or "Rejected")));
    }

}

public sealed record SyncJournalSummary(long Pending, long Applied, long Conflicts, long Rejected, long Unknown);
