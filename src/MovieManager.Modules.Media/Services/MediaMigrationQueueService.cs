using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Durable, sequential migration queue. Pause takes effect between files so an in-flight
/// copy/verify/catalog switch is not interrupted. One worker avoids concurrent journal races.
/// </summary>
public sealed class MediaMigrationQueueService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly MediaMigrationService _migration = new();
    private readonly SemaphoreSlim _stateGate = new(1, 1);
    private volatile bool _pauseRequested;

    public string QueuePath => Path.Combine(DatabaseBootstrapper.DataDirectory,
        "Reports", "StorageMigration", "migration-queue.json");

    public async Task<MediaMigrationQueueState> LoadAsync(CancellationToken ct = default)
    {
        await _stateGate.WaitAsync(ct);
        try
        {
            var state = await ReadStateCoreAsync(ct);
            var changed = false;
            foreach (var item in state.Items.Where(x => x.Status == "Running"))
            {
                item.Status = "NeedsReview";
                item.Error = "Application stopped during this item. Inspect migration history, source and destination before manually re-queueing.";
                changed = true;
            }
            if (state.Status == "Running" || state.Status == "Pausing")
            {
                state.Status = "Interrupted";
                changed = true;
            }
            if (changed) await SaveCoreAsync(state, ct);
            return state;
        }
        finally { _stateGate.Release(); }
    }

    public async Task AddAsync(IEnumerable<MediaMigrationCandidate> candidates, string destinationRoot,
        CancellationToken ct = default)
    {
        if (!Path.IsPathFullyQualified(destinationRoot))
            throw new ArgumentException("Destination root must be an absolute path.", nameof(destinationRoot));
        var root = Path.GetFullPath(destinationRoot);
        await _stateGate.WaitAsync(ct);
        try
        {
            var state = await ReadStateCoreAsync(ct);
            foreach (var candidate in candidates)
            {
                var exists = state.Items.Any(x =>
                    string.Equals(Path.GetFullPath(x.SourcePath), Path.GetFullPath(candidate.SourcePath),
                        StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Path.GetFullPath(x.DestinationRoot), root, StringComparison.OrdinalIgnoreCase) &&
                    x.Status is "Pending" or "Running" or "Completed");
                if (exists) continue;
                state.Items = state.Items.Append(new MediaMigrationQueueItem
                {
                    MediaKind = candidate.MediaKind,
                    FileId = candidate.FileId,
                    Title = candidate.Title,
                    SourcePath = candidate.SourcePath,
                    SizeBytes = candidate.SizeBytes,
                    DestinationRoot = root
                }).ToList();
            }
            state.Status = "Queued";
            await SaveCoreAsync(state, ct);
        }
        finally { _stateGate.Release(); }
    }

    public async Task SetPriorityAsync(string queueId, int priority, CancellationToken ct = default)
    {
        await _stateGate.WaitAsync(ct);
        try
        {
            var state = await ReadStateCoreAsync(ct);
            var item = state.Items.FirstOrDefault(x => x.QueueId == queueId)
                ?? throw new InvalidOperationException("Queue item was not found.");
            if (item.Status != "Pending") throw new InvalidOperationException("Only pending items can be reprioritized.");
            item.Priority = priority;
            await SaveCoreAsync(state, ct);
        }
        finally { _stateGate.Release(); }
    }

    public async Task PauseAsync(CancellationToken ct = default)
    {
        _pauseRequested = true;
        await _stateGate.WaitAsync(ct);
        try
        {
            var state = await ReadStateCoreAsync(ct);
            state.Status = "Pausing";
            await SaveCoreAsync(state, ct);
        }
        finally { _stateGate.Release(); }
    }

    public void Resume() => _pauseRequested = false;

    public Task MarkCancelledAsync(CancellationToken ct = default) =>
        SetQueueStatusAsync("Cancelled", ct);

    public async Task<MediaMigrationQueueState> RunAsync(long maxBytesPerSecond = 0,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        _pauseRequested = false;
        await SetQueueStatusAsync("Running", ct);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            await WaitIfPausedAsync(progress, ct);
            var item = await TakeNextAsync(ct);
            if (item is null) break;

            var migrationStarted = false;
            try
            {
                item.Attempts++;
                await UpdateItemAsync(item, "Running", null, ct);
                progress?.Report($"Preparing {item.Title}…");
                EnsureAvailableSpace(item.DestinationRoot, item.SizeBytes);
                var candidate = new MediaMigrationCandidate
                {
                    MediaKind = item.MediaKind, FileId = item.FileId, Title = item.Title,
                    SourcePath = item.SourcePath, SizeBytes = item.SizeBytes
                };
                var plan = await _migration.CreatePlanAsync(candidate, item.DestinationRoot, ct);
                item.OperationId = plan.OperationId;
                await UpdateItemAsync(item, "Running", null, ct);

                var itemProgress = new Progress<string>(message =>
                    progress?.Report($"{item.Title}: {message}"));
                migrationStarted = true;
                await _migration.ExecuteAsync(plan, itemProgress, ct, maxBytesPerSecond);
                await UpdateItemAsync(item, "Completed", null, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await UpdateItemAsync(item, migrationStarted ? "NeedsReview" : "Pending",
                    migrationStarted
                        ? "Cancellation occurred during migration. Inspect migration history and both paths before retrying."
                        : "Queue cancelled before file migration started; safe to resume.",
                    CancellationToken.None);
                await SetQueueStatusAsync("Cancelled", CancellationToken.None);
                throw;
            }
            catch (Exception ex)
            {
                if (!migrationStarted && item.Attempts < 3 && IsRetryable(ex))
                {
                    await UpdateItemAsync(item, "Pending", $"Retry {item.Attempts}/2: {ex.Message}", ct);
                    progress?.Report($"{item.Title}: transient failure; queued for retry.");
                }
                else
                {
                    await UpdateItemAsync(item, migrationStarted ? "NeedsReview" : "Failed", ex.Message, ct);
                    progress?.Report($"{item.Title}: {(migrationStarted ? "needs review" : "failed")} — {ex.Message}");
                }
            }
        }

        var finalState = await LoadAsync(ct);
        var pending = finalState.Items.Count(x => x.Status == "Pending");
        var failed = finalState.Items.Count(x => x.Status == "Failed" || x.Status == "NeedsReview");
        await SetQueueStatusAsync(pending > 0 ? "Paused" : failed > 0 ? "CompletedWithErrors" : "Completed", ct);
        return await LoadAsync(ct);
    }

    private async Task WaitIfPausedAsync(IProgress<string>? progress, CancellationToken ct)
    {
        while (_pauseRequested)
        {
            progress?.Report("Queue paused. Resume to continue; the current file, if any, finishes safely first.");
            await Task.Delay(300, ct);
        }
    }

    private async Task<MediaMigrationQueueItem?> TakeNextAsync(CancellationToken ct)
    {
        await _stateGate.WaitAsync(ct);
        try
        {
            var state = await ReadStateCoreAsync(ct);
            var item = state.Items.Where(x => x.Status == "Pending")
                .OrderByDescending(x => x.Priority).ThenBy(x => x.QueueId, StringComparer.Ordinal).FirstOrDefault();
            if (item is null) return null;
            item.Status = "Running";
            item.Error = null;
            await SaveCoreAsync(state, ct);
            return item;
        }
        finally { _stateGate.Release(); }
    }

    private async Task UpdateItemAsync(MediaMigrationQueueItem item, string status, string? error, CancellationToken ct)
    {
        await _stateGate.WaitAsync(ct);
        try
        {
            var state = await ReadStateCoreAsync(ct);
            var current = state.Items.FirstOrDefault(x => x.QueueId == item.QueueId);
            if (current is null) return;
            current.Status = status;
            current.Error = error;
            current.Attempts = item.Attempts;
            current.OperationId = item.OperationId;
            await SaveCoreAsync(state, ct);
        }
        finally { _stateGate.Release(); }
    }

    private async Task SetQueueStatusAsync(string status, CancellationToken ct)
    {
        await _stateGate.WaitAsync(ct);
        try
        {
            var state = await ReadStateCoreAsync(ct);
            state.Status = status;
            await SaveCoreAsync(state, ct);
        }
        finally { _stateGate.Release(); }
    }

    private async Task<MediaMigrationQueueState> ReadStateCoreAsync(CancellationToken ct)
    {
        if (!File.Exists(QueuePath)) return new MediaMigrationQueueState();
        try
        {
            var json = await File.ReadAllTextAsync(QueuePath, ct);
            return JsonSerializer.Deserialize<MediaMigrationQueueState>(json) ?? new MediaMigrationQueueState();
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Migration queue file is invalid; preserve it and repair it before continuing.", ex);
        }
    }

    private async Task SaveCoreAsync(MediaMigrationQueueState state, CancellationToken ct)
    {
        state.UpdatedUtc = DateTime.UtcNow;
        Directory.CreateDirectory(Path.GetDirectoryName(QueuePath)!);
        var temp = QueuePath + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(state, JsonOptions), ct);
        File.Move(temp, QueuePath, true);
    }

    private static void EnsureAvailableSpace(string destinationRoot, long requiredBytes)
    {
        var full = Path.GetFullPath(destinationRoot);
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrWhiteSpace(root)) throw new IOException("Could not determine destination volume.");
        try
        {
            var drive = new DriveInfo(root);
            if (drive.IsReady && drive.AvailableFreeSpace < requiredBytes)
                throw new IOException($"Insufficient free space. Required: {requiredBytes:N0} bytes; available: {drive.AvailableFreeSpace:N0} bytes.");
        }
        catch (ArgumentException) { /* Some SMB providers do not expose DriveInfo; actual copy will report access/capacity errors. */ }
        catch (NotSupportedException) { /* Network provider does not expose capacity metadata. */ }
    }

    private static bool IsRetryable(Exception ex) =>
        ex is IOException or TimeoutException;
}
