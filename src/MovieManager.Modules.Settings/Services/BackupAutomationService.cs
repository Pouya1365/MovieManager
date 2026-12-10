using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MovieManager.Modules.Settings.Services;

public sealed record BackupAutomationOptions
{
    public bool Enabled { get; init; } = false;
    public int IntervalHours { get; init; } = 24;
    public int RetentionCount { get; init; } = 20;
    public bool EncryptBackups { get; init; } = false;
    public bool BackupOnStart { get; init; } = true;
}

public sealed record BackupHistoryEntry(DateTime TimestampUtc, string Outcome,
    string? FilePath, long SizeBytes, string Message);

public sealed record BackupAutomationStatus(bool IsRunning, bool IsEnabled,
    DateTime? LastBackupUtc, DateTime? NextBackupUtc, int RetentionCount,
    string State, string? LastError, BackupAutomationOptions Options);

public sealed class BackupAutomationEventArgs : EventArgs
{
    public BackupAutomationEventArgs(string state, string message, DateTime timestampUtc)
    { State = state; Message = message; TimestampUtc = timestampUtc; }
    public string State { get; }
    public string Message { get; }
    public DateTime TimestampUtc { get; }
}

/// <summary>
/// Opt-in scheduled backup service. Passwords are never persisted: an optional provider can
/// obtain one from the app's secure credential UI when encrypted backups are requested.
/// </summary>
public sealed class BackupAutomationService : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    private readonly BackupService _backup;
    private readonly string _settingsPath;
    private readonly string _historyPath;
    private readonly Func<CancellationToken, Task<string?>>? _passwordProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _backupRunGate = new(1, 1);
    private readonly object _stateGate = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private BackupAutomationOptions _options;
    private DateTime? _lastBackupUtc;
    private DateTime? _nextBackupUtc;
    private string _state = "Stopped";
    private string? _lastError;
    private bool _disposed;

    public event EventHandler<BackupAutomationEventArgs>? StateChanged;

    public BackupAutomationService(BackupService backup, string protectedDataDirectory,
        Func<CancellationToken, Task<string?>>? passwordProvider = null)
    {
        _backup = backup ?? throw new ArgumentNullException(nameof(backup));
        if (string.IsNullOrWhiteSpace(protectedDataDirectory))
            throw new ArgumentException("A protected application data directory is required.");
        var directory = Path.Combine(Path.GetFullPath(protectedDataDirectory), "BackupAutomation");
        Directory.CreateDirectory(directory);
        _settingsPath = Path.Combine(directory, "settings.json");
        _historyPath = Path.Combine(directory, "history.json");
        _passwordProvider = passwordProvider;
        _options = new BackupAutomationOptions();
    }

    public async Task<BackupAutomationOptions> LoadOptionsAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_settingsPath)) return _options;
        try
        {
            await using var stream = File.OpenRead(_settingsPath);
            var value = await JsonSerializer.DeserializeAsync<BackupAutomationOptions>(stream, JsonOptions, ct);
            if (value is not null) _options = Normalize(value);
        }
        catch (JsonException) { _options = new BackupAutomationOptions(); }
        return _options;
    }

    public async Task SaveOptionsAsync(BackupAutomationOptions options, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(ct);
        try
        {
            if (_loop is { IsCompleted: false })
                throw new InvalidOperationException("Stop backup automation before changing settings.");
            _options = Normalize(options ?? throw new ArgumentNullException(nameof(options)));
            await WriteAtomicAsync(_settingsPath, _options, ct);
        }
        finally { _gate.Release(); }
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(ct);
        try
        {
            if (_loop is { IsCompleted: false }) return;
            await LoadOptionsAsync(ct);
            if (!_options.Enabled)
            {
                SetState("Disabled", null);
                Raise("Disabled", "Automatic backup is disabled.");
                return;
            }
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            _loop = RunLoopAsync(_cts.Token);
            Raise("Running", "Automatic backup scheduler started.");
        }
        finally { _gate.Release(); }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_cts is null) return;
            _cts.Cancel();
            if (_loop is not null)
            {
                try { await _loop.WaitAsync(ct); }
                catch (OperationCanceledException) { }
            }
            _cts.Dispose();
            _cts = null;
            _loop = null;
            SetState("Stopped", null);
            Raise("Stopped", "Automatic backup scheduler stopped.");
        }
        finally { _gate.Release(); }
    }

    public async Task<string> CreateBackupNowAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(ct);
        try { return await CreateBackupCoreAsync(ct); }
        finally { _gate.Release(); }
    }

    public async Task<BackupAutomationStatus> GetStatusAsync(CancellationToken ct = default)
    {
        await LoadOptionsAsync(ct);
        lock (_stateGate)
            return new BackupAutomationStatus(_loop is { IsCompleted: false }, _options.Enabled,
                _lastBackupUtc, _nextBackupUtc, _options.RetentionCount, _state, _lastError, _options);
    }

    public async Task<IReadOnlyList<BackupHistoryEntry>> GetHistoryAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_historyPath)) return [];
        try
        {
            await using var stream = File.OpenRead(_historyPath);
            return await JsonSerializer.DeserializeAsync<List<BackupHistoryEntry>>(stream, JsonOptions, ct) ?? [];
        }
        catch (JsonException) { return []; }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var first = true;
        while (!ct.IsCancellationRequested)
        {
            if (first && !_options.BackupOnStart)
            {
                first = false;
                await Task.Delay(TimeSpan.FromHours(_options.IntervalHours), ct);
                continue;
            }
            first = false;
            try { await CreateBackupCoreAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                SetState("Failed", ex.Message);
                await AppendHistoryAsync(new BackupHistoryEntry(DateTime.UtcNow, "Failed", null, 0, ex.Message), ct);
                Raise("Failed", ex.Message);
            }
            var next = TimeSpan.FromHours(_options.IntervalHours);
            lock (_stateGate) { _nextBackupUtc = DateTime.UtcNow + next; if (_state != "Failed") _state = "Waiting"; }
            await Task.Delay(next, ct);
        }
    }

    private async Task<string> CreateBackupCoreAsync(CancellationToken ct)
    {
        await _backupRunGate.WaitAsync(ct);
        try { return await CreateBackupExclusiveAsync(ct); }
        finally { _backupRunGate.Release(); }
    }

    private async Task<string> CreateBackupExclusiveAsync(CancellationToken ct)
    {
        SetState("Creating", null);
        Raise("Creating", "Creating and verifying backup.");
        string? password = null;
        if (_options.EncryptBackups)
        {
            password = _passwordProvider is null ? null : await _passwordProvider(ct);
            if (string.IsNullOrEmpty(password))
                throw new InvalidOperationException("Encrypted backups are enabled but no password was provided. No unencrypted fallback was created.");
        }
        var path = await _backup.CreateBackupAsync(password, ct);
        try
        {
            await _backup.VerifyAsync(path, password, ct);
            var info = new FileInfo(path);
            var removed = _backup.PruneOldBackups(_options.RetentionCount);
            var now = DateTime.UtcNow;
            lock (_stateGate) { _lastBackupUtc = now; _nextBackupUtc = now.AddHours(_options.IntervalHours); _state = "Succeeded"; _lastError = null; }
            await AppendHistoryAsync(new BackupHistoryEntry(now, "Success", path, info.Length,
                $"Backup verified successfully. Pruned {removed} older backup(s)."), ct);
            Raise("Succeeded", "Backup created, verified and retention applied.");
            return path;
        }
        catch
        {
            // Preserve the artifact for diagnosis; never delete a possibly recoverable backup automatically.
            throw;
        }
    }

    private async Task AppendHistoryAsync(BackupHistoryEntry entry, CancellationToken ct)
    {
        var list = (await GetHistoryAsync(ct)).TakeLast(199).ToList();
        list.Add(entry);
        await WriteAtomicAsync(_historyPath, list, ct);
    }

    private static async Task WriteAtomicAsync<T>(string path, T value, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
                await JsonSerializer.SerializeAsync(stream, value, JsonOptions, ct);
            File.Move(temp, path, true);
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
    }

    private static BackupAutomationOptions Normalize(BackupAutomationOptions value) => value with
    {
        IntervalHours = Math.Clamp(value.IntervalHours, 1, 24 * 30),
        RetentionCount = Math.Clamp(value.RetentionCount, 1, 100)
    };

    private void SetState(string state, string? error)
    { lock (_stateGate) { _state = state; _lastError = error; } }

    private void Raise(string state, string message) =>
        StateChanged?.Invoke(this, new BackupAutomationEventArgs(state, message, DateTime.UtcNow));

    private void ThrowIfDisposed()
    { if (_disposed) throw new ObjectDisposedException(nameof(BackupAutomationService)); }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        await StopAsync();
        _disposed = true;
        _gate.Dispose();
        _backupRunGate.Dispose();
    }
}
