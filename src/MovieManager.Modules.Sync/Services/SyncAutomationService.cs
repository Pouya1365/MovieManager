using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MovieManager.Modules.Sync.Services;

public sealed record SyncAutomationOptions
{
    public bool Enabled { get; init; } = false;
    public int IntervalMinutes { get; init; } = 15;
    public int MaxRetryAttempts { get; init; } = 8;
    public int InitialRetrySeconds { get; init; } = 15;
    public int MaximumRetryMinutes { get; init; } = 30;
    public bool SyncOnStart { get; init; } = true;
    public bool SyncWhenIdleOnly { get; init; } = false;
    public string DisplayName { get; init; } = "";
}

public enum SyncAutomationEventKind
{
    Started, Paused, Resumed, Disabled, ConnectivityLost, RetryScheduled,
    SyncSucceeded, SyncFailed, Stopped
}

public sealed class SyncAutomationEventArgs : EventArgs
{
    public SyncAutomationEventArgs(SyncAutomationEventKind kind, string message,
        DateTime timestampUtc, TimeSpan? nextRetryDelay = null, Exception? exception = null)
    {
        Kind = kind; Message = message; TimestampUtc = timestampUtc;
        NextRetryDelay = nextRetryDelay; Exception = exception;
    }
    public SyncAutomationEventKind Kind { get; }
    public string Message { get; }
    public DateTime TimestampUtc { get; }
    public TimeSpan? NextRetryDelay { get; }
    public Exception? Exception { get; }
}

public sealed record SyncAutomationHistoryEntry(
    DateTime TimestampUtc, string Outcome, string Message, int Attempt, int Uploaded,
    int Downloaded, long ServerSequence);

public sealed record SyncAutomationStatus(
    bool IsRunning, bool IsPaused, bool IsEnabled, bool IsOnline,
    DateTime? LastAttemptUtc, DateTime? LastSuccessUtc, DateTime? NextRunUtc,
    int ConsecutiveFailures, string State, string? LastError,
    SyncAutomationOptions Options);

/// <summary>
/// Profile-scoped automatic sync loop. Uses the existing coordinator and transport; no second
/// journal, cursor, or conflict store is introduced. Disabled by default until explicitly enabled.
/// </summary>
public sealed class SyncAutomationService : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    private readonly SyncCenterCoordinator _coordinator;
    private readonly SyncTransportClient _transport;
    private readonly string _settingsPath;
    private readonly string _historyPath;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private readonly object _stateGate = new();
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private SyncAutomationOptions _options;
    private bool _paused;
    private bool _online;
    private DateTime? _lastAttemptUtc;
    private DateTime? _lastSuccessUtc;
    private DateTime? _nextRunUtc;
    private int _failures;
    private string _state = "Stopped";
    private string? _lastError;
    private bool _disposed;

    public event EventHandler<SyncAutomationEventArgs>? StateChanged;

    public SyncAutomationService(SyncCenterCoordinator coordinator, SyncTransportClient transport,
        string protectedDataDirectory, SyncAutomationOptions? initialOptions = null)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        if (string.IsNullOrWhiteSpace(protectedDataDirectory))
            throw new ArgumentException("A profile-scoped data directory is required.", nameof(protectedDataDirectory));
        var profileScope = string.IsNullOrWhiteSpace(transport.ProfileSyncKey)
            ? "unscoped"
            : transport.ProfileSyncKey!;
        var scope = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(profileScope)))[..20].ToLowerInvariant();
        var directory = Path.Combine(Path.GetFullPath(protectedDataDirectory), "SyncAutomation", scope);
        Directory.CreateDirectory(directory);
        _settingsPath = Path.Combine(directory, "settings.json");
        _historyPath = Path.Combine(directory, "history.json");
        _options = Normalize(initialOptions ?? new SyncAutomationOptions());
    }

    public async Task<SyncAutomationOptions> LoadOptionsAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_settingsPath)) return _options;
        try
        {
            await using var stream = File.OpenRead(_settingsPath);
            var loaded = await JsonSerializer.DeserializeAsync<SyncAutomationOptions>(stream, JsonOptions, ct)
                .ConfigureAwait(false);
            if (loaded is not null) _options = Normalize(loaded);
        }
        catch (JsonException) { /* keep safe defaults; malformed settings are not executed */ }
        return _options;
    }

    public async Task SaveOptionsAsync(SyncAutomationOptions options, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        var normalized = Normalize(options ?? throw new ArgumentNullException(nameof(options)));
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_loopTask is not null && ! _loopTask.IsCompleted)
                throw new InvalidOperationException("Stop automation before changing its schedule.");
            await WriteJsonAtomicallyAsync(_settingsPath, normalized, ct).ConfigureAwait(false);
            _options = normalized;
        }
        finally { _lifecycleGate.Release(); }
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_loopTask is { IsCompleted: false }) return;
            await LoadOptionsAsync(ct).ConfigureAwait(false);
            if (!_options.Enabled)
            {
                SetState("Disabled", "Automatic sync is disabled.");
                Raise(SyncAutomationEventKind.Disabled, "Automatic sync is disabled.");
                return;
            }
            _loopCts?.Dispose();
            _loopCts = new CancellationTokenSource();
            _loopTask = RunLoopAsync(_loopCts.Token);
            Raise(SyncAutomationEventKind.Started, "Automatic sync started.");
        }
        finally { _lifecycleGate.Release(); }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_loopCts is null) return;
            _loopCts.Cancel();
            var task = _loopTask;
            if (task is not null)
            {
                try { await task.WaitAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
            _loopCts.Dispose();
            _loopCts = null;
            _loopTask = null;
            SetState("Stopped", null);
            Raise(SyncAutomationEventKind.Stopped, "Automatic sync stopped.");
        }
        finally { _lifecycleGate.Release(); }
    }

    public void Pause()
    {
        lock (_stateGate) { _paused = true; _state = "Paused"; }
        Raise(SyncAutomationEventKind.Paused, "Automatic sync paused.");
    }

    public void Resume()
    {
        lock (_stateGate) { _paused = false; _state = "Waiting"; }
        Raise(SyncAutomationEventKind.Resumed, "Automatic sync resumed.");
    }

    public async Task<SyncAutomationStatus> GetStatusAsync(CancellationToken ct = default)
    {
        var options = await LoadOptionsAsync(ct).ConfigureAwait(false);
        lock (_stateGate)
            return new SyncAutomationStatus(_loopTask is { IsCompleted: false }, _paused,
                options.Enabled, _online, _lastAttemptUtc, _lastSuccessUtc, _nextRunUtc,
                _failures, _state, _lastError, options);
    }

    public async Task<IReadOnlyList<SyncAutomationHistoryEntry>> GetHistoryAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_historyPath)) return [];
        try
        {
            await using var stream = File.OpenRead(_historyPath);
            return await JsonSerializer.DeserializeAsync<List<SyncAutomationHistoryEntry>>(stream, JsonOptions, ct)
                .ConfigureAwait(false) ?? [];
        }
        catch (JsonException) { return []; }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var first = true;
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            if (_paused)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
                continue;
            }

            if (first && !_options.SyncOnStart)
            {
                first = false;
                await DelayUntilNextIntervalAsync(ct).ConfigureAwait(false);
                continue;
            }
            first = false;

            var attemptUtc = DateTime.UtcNow;
            lock (_stateGate) { _lastAttemptUtc = attemptUtc; _state = "Checking connection"; }
            var connectivityVerified = false;
            try
            {
                _online = await _transport.ProbeServerAsync(ct).ConfigureAwait(false);
                if (!_online)
                {
                    Raise(SyncAutomationEventKind.ConnectivityLost, "Sync server is not reachable.");
                    throw new HttpRequestException("Sync server is not reachable.");
                }
                connectivityVerified = true;

                await _runGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    lock (_stateGate) _state = "Synchronizing";
                    var result = await _coordinator.RunOnceAsync(
                        string.IsNullOrWhiteSpace(_options.DisplayName) ? Environment.MachineName : _options.DisplayName, ct)
                        .ConfigureAwait(false);
                    failures = 0;
                    lock (_stateGate)
                    {
                        _failures = 0; _lastSuccessUtc = DateTime.UtcNow;
                        _nextRunUtc = _lastSuccessUtc.Value.AddMinutes(_options.IntervalMinutes);
                        _state = result.PendingConflicts.Count > 0 ? "SynchronizedWithConflicts" : "Synchronized";
                        _lastError = null;
                    }
                    await AppendHistoryAsync(new SyncAutomationHistoryEntry(DateTime.UtcNow, "Success",
                        "Automatic sync completed.", 0, result.UploadedAccepted, result.DownloadedChanges,
                        result.ServerSequence), ct).ConfigureAwait(false);
                    Raise(SyncAutomationEventKind.SyncSucceeded, "Automatic sync completed.");
                }
                finally { _runGate.Release(); }

                await DelayUntilNextIntervalAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                failures++;
                var delay = CalculateRetryDelay(failures, _options);
                lock (_stateGate)
                {
                    if (!connectivityVerified) _online = false;
                    _failures = failures;
                    _lastError = ex.Message;
                    _state = failures > _options.MaxRetryAttempts ? "RetryLimitReached" : "RetryScheduled";
                    _nextRunUtc = DateTime.UtcNow + delay;
                }
                await AppendHistoryAsync(new SyncAutomationHistoryEntry(DateTime.UtcNow, "Failed",
                    ex.Message, failures, 0, 0, _lastServerSequencePlaceholder), ct).ConfigureAwait(false);
                Raise(SyncAutomationEventKind.RetryScheduled,
                    $"Sync failed. Retry {failures} is scheduled in {delay}.", delay, ex);
                if (failures > _options.MaxRetryAttempts)
                {
                    await Task.Delay(TimeSpan.FromMinutes(_options.IntervalMinutes), ct).ConfigureAwait(false);
                    failures = 0;
                }
                else await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
    }

    private const long _lastServerSequencePlaceholder = 0;

    private async Task DelayUntilNextIntervalAsync(CancellationToken ct)
    {
        var delay = TimeSpan.FromMinutes(_options.IntervalMinutes);
        lock (_stateGate) { _nextRunUtc = DateTime.UtcNow + delay; _state = "Waiting"; }
        await Task.Delay(delay, ct).ConfigureAwait(false);
    }

    private static TimeSpan CalculateRetryDelay(int attempt, SyncAutomationOptions options)
    {
        var exponent = Math.Min(Math.Max(0, attempt - 1), 20);
        var seconds = Math.Min(options.InitialRetrySeconds * Math.Pow(2, exponent),
            options.MaximumRetryMinutes * 60d);
        var jitter = 0.85 + Random.Shared.NextDouble() * 0.30;
        return TimeSpan.FromSeconds(Math.Max(1, seconds * jitter));
    }

    private async Task AppendHistoryAsync(SyncAutomationHistoryEntry entry, CancellationToken ct)
    {
        var history = (await GetHistoryAsync(ct).ConfigureAwait(false)).TakeLast(199).ToList();
        history.Add(entry);
        await WriteJsonAtomicallyAsync(_historyPath, history, ct).ConfigureAwait(false);
    }

    private static async Task WriteJsonAtomicallyAsync<T>(string path, T value, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None,
            4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            await JsonSerializer.SerializeAsync(stream, value, JsonOptions, ct).ConfigureAwait(false);
        File.Move(temp, path, true);
    }

    private static SyncAutomationOptions Normalize(SyncAutomationOptions options) => options with
    {
        IntervalMinutes = Math.Clamp(options.IntervalMinutes, 1, 1440),
        MaxRetryAttempts = Math.Clamp(options.MaxRetryAttempts, 1, 20),
        InitialRetrySeconds = Math.Clamp(options.InitialRetrySeconds, 5, 3600),
        MaximumRetryMinutes = Math.Clamp(options.MaximumRetryMinutes, 1, 1440),
        DisplayName = string.IsNullOrWhiteSpace(options.DisplayName) ? "" :
            new string(options.DisplayName.Where(c => !char.IsControl(c)).Take(80).ToArray())
    };

    private void SetState(string state, string? error)
    {
        lock (_stateGate) { _state = state; _lastError = error; }
    }

    private void Raise(SyncAutomationEventKind kind, string message,
        TimeSpan? delay = null, Exception? ex = null) =>
        StateChanged?.Invoke(this, new SyncAutomationEventArgs(kind, message, DateTime.UtcNow, delay, ex));

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(SyncAutomationService));
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        await StopAsync().ConfigureAwait(false);
        _disposed = true;
        _lifecycleGate.Dispose();
        _runGate.Dispose();
    }
}
