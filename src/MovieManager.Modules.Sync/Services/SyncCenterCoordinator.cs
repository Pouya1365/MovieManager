using MovieManager.Infrastructure.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MovieManager.Modules.Sync.Services;

public enum SyncCenterStage
{
    Starting, RegisteringDevice, UploadingChanges, DownloadingChanges,
    ApplyingChanges, RefreshingStatus, Completed, Failed
}

public sealed class SyncCenterProgress : EventArgs
{
    public SyncCenterProgress(SyncCenterStage stage, string message, DateTime timestampUtc)
    { Stage = stage; Message = message; TimestampUtc = timestampUtc; }
    public SyncCenterStage Stage { get; }
    public string Message { get; }
    public DateTime TimestampUtc { get; }
}

public sealed record SyncCenterSnapshot(
    string DeviceId,
    string? ProfileSyncKey,
    DateTime? LastSuccessfulSyncUtc,
    long PendingChanges,
    long AppliedChanges,
    long Conflicts,
    long RejectedChanges,
    long UnknownChanges,
    int RegisteredDevices,
    int ActiveDevices,
    int PendingServerConflicts,
    long LastServerSequence,
    bool IsRunning,
    string Status,
    string? LastError);

public sealed record SyncCenterRunResult(
    DateTime StartedUtc,
    DateTime CompletedUtc,
    int UploadedAccepted,
    int UploadedDuplicates,
    int UploadConflicts,
    int DownloadedChanges,
    long ServerSequence,
    SyncJournalSummary Journal,
    IReadOnlyList<SyncDeviceResult> Devices,
    IReadOnlyList<SyncConflictRecord> PendingConflicts);

/// <summary>
/// Orchestrates a complete profile-scoped sync cycle using the existing durable journal,
/// authenticated transport, transactional applier, device registry and conflict workflow.
/// It intentionally does not create a second sync engine or a second cursor store.
/// </summary>
public sealed class SyncCenterCoordinator
{
    private readonly SyncTransportClient _transport;
    private readonly DeviceSyncJournalService _journal;
    private readonly SyncDomainChangeApplier _applier;
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private readonly object _stateGate = new();
    private DateTime? _lastSuccessfulSyncUtc;
    private bool _isRunning;
    private string _status = "Not started";
    private string? _lastError;
    private long _lastServerSequence;
    private readonly string _statePath;
    private static readonly JsonSerializerOptions StateJsonOptions = new(JsonSerializerDefaults.Web);

    public event EventHandler<SyncCenterProgress>? ProgressChanged;

    public SyncCenterCoordinator(SyncTransportClient transport,
        DeviceSyncJournalService? journal = null, SyncDomainChangeApplier? applier = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _journal = journal ?? new DeviceSyncJournalService();
        _applier = applier ?? new SyncDomainChangeApplier();
        var scope = _transport.DeviceId + "|" + (_transport.ProfileSyncKey ?? "unscoped");
        var scopeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)))[..20].ToLowerInvariant();
        _statePath = Path.Combine(DatabaseBootstrapper.DataDirectory, "Sync", "Center", scopeHash + ".json");
        LoadPersistedState();
    }

    public async Task<SyncCenterRunResult> RunOnceAsync(string displayName,
        CancellationToken cancellationToken = default)
    {
        if (!await _runGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("A sync operation is already running for this coordinator.");

        var started = DateTime.UtcNow;
        lock (_stateGate)
        {
            _isRunning = true;
            _status = "Synchronizing";
            _lastError = null;
        }

        try
        {
            Report(SyncCenterStage.Starting, "Starting synchronization.");
            Report(SyncCenterStage.RegisteringDevice, "Registering this device.");
            await _transport.RegisterAsync(CleanDisplayName(displayName), cancellationToken).ConfigureAwait(false);

            Report(SyncCenterStage.UploadingChanges, "Uploading pending local changes.");
            var push = await _transport.PushPendingAsync(500, cancellationToken).ConfigureAwait(false);

            Report(SyncCenterStage.DownloadingChanges, "Downloading remote changes.");
            // PullAndApplyAsync commits the cursor only after the local transaction succeeds.
            var pull = await _transport.PullAndApplyAsync(_applier, 500, cancellationToken).ConfigureAwait(false);

            Report(SyncCenterStage.RefreshingStatus, "Refreshing devices, conflicts and local journal status.");
            var devices = await _transport.GetDevicesAsync(cancellationToken).ConfigureAwait(false);
            var conflicts = await _transport.GetPendingConflictsAsync(cancellationToken).ConfigureAwait(false);
            var journal = await _journal.GetSummaryForProfileAsync(_transport.ProfileSyncKey, cancellationToken)
                .ConfigureAwait(false);

            var completed = DateTime.UtcNow;
            var sequence = Math.Max(push.ServerSequence, pull.ToSequence);
            lock (_stateGate)
            {
                _lastSuccessfulSyncUtc = completed;
                _lastServerSequence = sequence;
                _isRunning = false;
                _status = conflicts.Count == 0 ? "Synchronized" : "Synchronized with conflicts";
                _lastError = null;
            }
            await SavePersistedStateAsync(cancellationToken).ConfigureAwait(false);

            Report(SyncCenterStage.Completed, "Synchronization completed.");
            return new SyncCenterRunResult(started, completed, push.Accepted, push.Duplicate,
                push.Conflicts.Count, pull.Changes.Count, sequence, journal, devices, conflicts);
        }
        catch (Exception ex)
        {
            lock (_stateGate)
            {
                _isRunning = false;
                _status = "Synchronization failed";
                _lastError = ex.Message;
            }
            Report(SyncCenterStage.Failed, ex.Message);
            throw;
        }
        finally
        {
            _runGate.Release();
        }
    }

    public async Task<SyncCenterSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var journal = await _journal.GetSummaryForProfileAsync(_transport.ProfileSyncKey, cancellationToken)
            .ConfigureAwait(false);
        IReadOnlyList<SyncDeviceResult> devices = [];
        IReadOnlyList<SyncConflictRecord> conflicts = [];
        string? error = null;
        try
        {
            devices = await _transport.GetDevicesAsync(cancellationToken).ConfigureAwait(false);
            conflicts = await _transport.GetPendingConflictsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            error = ex.Message;
        }

        lock (_stateGate)
        {
            return new SyncCenterSnapshot(
                _transport.DeviceId, _transport.ProfileSyncKey, _lastSuccessfulSyncUtc,
                journal.Pending, journal.Applied, journal.Conflicts, journal.Rejected, journal.Unknown,
                devices.Count, devices.Count(x => !x.IsRevoked), conflicts.Count,
                _lastServerSequence, _isRunning, _status, _lastError ?? error);
        }
    }

    public Task<IReadOnlyList<SyncDeviceResult>> GetDevicesAsync(CancellationToken ct = default) =>
        _transport.GetDevicesAsync(ct);

    public Task RevokeDeviceAsync(string deviceId, CancellationToken ct = default) =>
        _transport.RevokeDeviceAsync(deviceId, ct);

    public Task<IReadOnlyList<SyncConflictRecord>> GetPendingConflictsAsync(CancellationToken ct = default) =>
        _transport.GetPendingConflictsAsync(ct);

    public Task ResolveConflictAsync(long conflictId, bool acceptClientChange, CancellationToken ct = default) =>
        _transport.ResolveConflictAsync(conflictId, acceptClientChange, ct);

    private void Report(SyncCenterStage stage, string message)
    {
        var handlers = ProgressChanged;
        if (handlers is null) return;
        var args = new SyncCenterProgress(stage, message, DateTime.UtcNow);
        foreach (EventHandler<SyncCenterProgress> handler in handlers.GetInvocationList())
        {
            try { handler(this, args); }
            catch { /* UI observers must never interrupt a durable sync operation. */ }
        }
    }

    private void LoadPersistedState()
    {
        try
        {
            if (!File.Exists(_statePath)) return;
            var state = JsonSerializer.Deserialize<PersistedSyncCenterState>(File.ReadAllText(_statePath), StateJsonOptions);
            if (state is null) return;
            _lastSuccessfulSyncUtc = state.LastSuccessfulSyncUtc;
            _lastServerSequence = Math.Max(0, state.LastServerSequence);
            _status = string.IsNullOrWhiteSpace(state.Status) ? "Not started" : state.Status;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _status = "Previous Sync Center state could not be read";
            _lastError = ex.Message;
        }
    }

    private async Task SavePersistedStateAsync(CancellationToken ct)
    {
        PersistedSyncCenterState state;
        lock (_stateGate)
            state = new PersistedSyncCenterState(_lastSuccessfulSyncUtc, _lastServerSequence, _status);
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        var temp = _statePath + ".tmp";
        await using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, true))
            await JsonSerializer.SerializeAsync(stream, state, StateJsonOptions, ct).ConfigureAwait(false);
        File.Move(temp, _statePath, true);
    }

    private sealed record PersistedSyncCenterState(DateTime? LastSuccessfulSyncUtc, long LastServerSequence, string Status);

    private static string CleanDisplayName(string? displayName)
    {
        var value = string.IsNullOrWhiteSpace(displayName) ? Environment.MachineName : displayName.Trim();
        value = new string(value.Where(c => !char.IsControl(c)).ToArray());
        return value.Length <= 80 ? value : value[..80];
    }
}
