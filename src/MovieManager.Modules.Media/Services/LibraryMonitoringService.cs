using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Monitors enabled library roots, persists filesystem observations and produces read-only
/// health reports. It never moves, renames, overwrites or deletes user media.
/// </summary>
public sealed class LibraryMonitoringService : IDisposable
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".m4v", ".mpg", ".mpeg",
        ".ts", ".m2ts", ".webm", ".flv", ".ogv", ".3gp"
    };

    private static readonly HashSet<string> SubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".sub", ".idx", ".vtt", ".sup"
    };

    private static readonly HashSet<string> TemporaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".part", ".partial", ".tmp", ".download", ".crdownload"
    };

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly SemaphoreSlim _stateGate = new(1, 1);
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly ConcurrentQueue<string> _watcherErrors = new();
    private readonly ConcurrentQueue<LibraryMonitorEvent> _pendingEvents = new();
    private CancellationTokenSource? _monitorCts;
    private Task? _monitorTask;
    private bool _disposed;

    public string StatePath => Path.Combine(DatabaseBootstrapper.DataDirectory,
        "Reports", "LibraryMonitoring", "library-monitor-state.json");

    public string DailyReportsDirectory => Path.Combine(DatabaseBootstrapper.DataDirectory,
        "Reports", "LibraryMonitoring", "Daily");

    public async Task<bool> GetMonitoringPreferenceAsync(CancellationToken ct = default)
    {
        await _stateGate.WaitAsync(ct);
        try { return (await ReadStateCoreAsync(ct)).MonitoringEnabled; }
        finally { _stateGate.Release(); }
    }

    public async Task StartMonitoringAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (_monitorTask is { IsCompleted: false }) return;
        if (_monitorCts is not null)
        {
            _monitorCts.Cancel();
            _monitorCts.Dispose();
            _monitorCts = null;
            _monitorTask = null;
        }

        var roots = await GetEnabledRootsAsync(ct);
        if (roots.Count == 0)
        {
            await StopMonitoringAsync(CancellationToken.None);
            throw new InvalidOperationException("No enabled library folders were found. Add a folder in Library Manager first.");
        }

        StopWatchers();
        var errors = new List<string>();
        foreach (var root in roots)
        {
            if (!Directory.Exists(root.Path))
            {
                errors.Add($"Folder is unavailable: {root.Path}");
                continue;
            }

            try
            {
                var watcher = new FileSystemWatcher(root.Path)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                                   NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                    InternalBufferSize = 64 * 1024,
                    EnableRaisingEvents = false
                };
                watcher.Created += (_, e) => RecordWatcherEvent(root.Path, "Created", e.FullPath);
                watcher.Changed += (_, e) => RecordWatcherEvent(root.Path, "Changed", e.FullPath);
                watcher.Deleted += (_, e) => RecordWatcherEvent(root.Path, "Deleted", e.FullPath);
                watcher.Renamed += (_, e) => RecordRenameEvent(root.Path, e);
                watcher.Error += (_, e) => RecordWatcherError(root.Path, e.GetException());
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                errors.Add($"{root.DisplayName}: {ex.Message}");
            }
        }

        if (_watchers.Count == 0)
        {
            await StopMonitoringAsync(CancellationToken.None);
            throw new IOException("Monitoring could not start for any enabled library folder. " + string.Join(" | ", errors));
        }
        foreach (var error in errors) _watcherErrors.Enqueue(error);

        await _stateGate.WaitAsync(ct);
        try
        {
            var state = await ReadStateCoreAsync(ct);
            state.MonitoringEnabled = true;
            await SaveStateCoreAsync(state, ct);
        }
        finally { _stateGate.Release(); }

        _monitorCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _monitorTask = RunPeriodicScansAsync(_monitorCts.Token);
        progress?.Report($"Watching {_watchers.Count} library folder(s). Running the initial reconciliation scan…");
        try
        {
            await ScanNowAsync(progress, ct);
        }
        catch
        {
            await StopMonitoringAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task StopMonitoringAsync(CancellationToken ct = default)
    {
        StopWatchers();
        var cancellation = _monitorCts;
        var task = _monitorTask;
        _monitorCts = null;
        _monitorTask = null;
        if (cancellation is not null)
        {
            cancellation.Cancel();
            if (task is not null)
            {
                try { await task; }
                catch (OperationCanceledException) { }
            }
            cancellation.Dispose();
        }

        await _stateGate.WaitAsync(ct);
        try
        {
            var state = await ReadStateCoreAsync(ct);
            MergePendingEventsCore(state);
            state.MonitoringEnabled = false;
            await SaveStateCoreAsync(state, ct);
        }
        finally { _stateGate.Release(); }
    }

    public async Task<LibraryMonitorDashboard> ScanNowAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await _scanGate.WaitAsync(ct);
        try
        {
            var roots = await GetEnabledRootsAsync(ct);
            var state = await ReadStateAsync(ct);
            var previous = state.Files.GroupBy(x => NormalizePath(x.Path), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
            var catalogPaths = await GetCatalogPathsAsync(ct);
            var current = new List<LibraryMonitorFile>();
            var errors = 0;
            var now = DateTime.UtcNow;
            var discovered = 0;
            var scannedRootPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unavailableDirectories = new List<string>();
            var observedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var root in roots)
            {
                ct.ThrowIfCancellationRequested();
                if (!Directory.Exists(root.Path))
                {
                    errors++;
                    _watcherErrors.Enqueue($"Library folder unavailable: {root.Path}");
                    continue;
                }

                scannedRootPaths.Add(NormalizePath(root.Path));
                progress?.Report($"Scanning {root.DisplayName}…");
                foreach (var path in EnumerateCandidateFiles(root.Path, ct, (directory, message) =>
                         {
                             errors++;
                             unavailableDirectories.Add(NormalizePath(directory));
                             _watcherErrors.Enqueue(message);
                         }))
                {
                    ct.ThrowIfCancellationRequested();
                    var kind = Classify(path);
                    if (kind is null) continue;
                    if (!observedPaths.Add(NormalizePath(path))) continue;

                    try
                    {
                        var info = new FileInfo(path);
                        if (!info.Exists) continue;
                        var normalized = NormalizePath(path);
                        previous.TryGetValue(normalized, out var old);
                        var isCatalogued = catalogPaths.Contains(normalized);
                        var isTemporary = kind == "Incomplete transfer";
                        var stable = now - info.LastWriteTimeUtc >= TimeSpan.FromSeconds(90);
                        var changedMetadata = old is not null &&
                            (old.SizeBytes != info.Length || old.LastWriteUtc != info.LastWriteTimeUtc);
                        var row = new LibraryMonitorFile
                        {
                            Path = info.FullName,
                            RootPath = root.Path,
                            Kind = kind,
                            SizeBytes = info.Length,
                            LastWriteUtc = info.LastWriteTimeUtc,
                            FirstSeenUtc = old?.FirstSeenUtc ?? now,
                            LastSeenUtc = now,
                            Sha256 = old?.Sha256,
                            IsCatalogued = isCatalogued,
                            IsAcknowledged = old?.IsAcknowledged ?? false,
                            NeedsHashVerification = old?.NeedsHashVerification ?? false
                        };

                        if (isTemporary)
                        {
                            if (changedMetadata) row.IsAcknowledged = false;
                            row.Status = "Incomplete transfer";
                            row.Details = "A temporary or partial-download file was found. Review it; no cleanup was performed.";
                        }
                        else if (!stable)
                        {
                            row.Status = "Changing";
                            row.NeedsHashVerification = true;
                            if (changedMetadata) row.IsAcknowledged = false;
                            row.Details = "The file was modified within the last 90 seconds. Hashing is deferred until it becomes stable.";
                        }
                        else
                        {
                            var needsHash = old is null || changedMetadata ||
                                row.NeedsHashVerification || string.IsNullOrWhiteSpace(row.Sha256);
                            if (needsHash)
                            {
                                progress?.Report($"Verifying {Path.GetFileName(path)}…");
                                row.Sha256 = await ComputeSha256Async(path, ct);
                            }
                            row.NeedsHashVerification = false;

                            if (old is null)
                            {
                                row.Status = isCatalogued ? "Indexed" : kind == "Subtitle" ? "New subtitle" : "New file";
                                row.Details = isCatalogued
                                    ? "Catalogued file discovered during the baseline scan."
                                    : "New file discovered. It has not been imported into the catalog.";
                            }
                            else if (changedMetadata || old.NeedsHashVerification)
                            {
                                row.IsAcknowledged = false;
                                row.Status = old.Sha256 is not null &&
                                    !string.Equals(old.Sha256, row.Sha256, StringComparison.OrdinalIgnoreCase)
                                    ? "Hash changed" : "Changed";
                                row.Details = row.Status == "Hash changed"
                                    ? "The file content hash changed since the previous stable scan."
                                    : "File size or last-write time changed since the previous scan.";
                                if (old.Status == "Changing" && old.Sha256 is null)
                                {
                                    row.Status = isCatalogued ? "Indexed" : kind == "Subtitle" ? "New subtitle" : "New file";
                                    row.Details = "File has stabilized and was added to the monitoring baseline.";
                                }
                            }
                            else if (old.Status is "Hash changed" or "Changed")
                            {
                                row.Status = old.Status;
                                row.Details = old.Details;
                            }
                            else if (isCatalogued)
                            {
                                row.IsAcknowledged = false;
                                row.Status = "Ready";
                                row.Details = "File is present and matches the current catalog path.";
                            }
                            else if (old.IsAcknowledged)
                            {
                                row.Status = "Reviewed";
                                row.Details = "This observation was acknowledged. A new filesystem change will reopen it.";
                            }
                            else if (old.Status == "Changing")
                            {
                                row.Status = kind == "Subtitle" ? "New subtitle" : "New file";
                                row.Details = "File has stabilized and is ready for catalog review.";
                            }
                            else
                            {
                                row.Status = (old.Status is "New file" or "New subtitle" or "Untracked" or "Orphan subtitle")
                                    ? old.Status : "Untracked";
                                row.Details = old.Details;
                            }
                        }

                        current.Add(row);
                        discovered++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                               ArgumentException or NotSupportedException)
                    {
                        errors++;
                        current.Add(new LibraryMonitorFile
                        {
                            Path = path, RootPath = root.Path, Kind = kind, Status = "Unavailable",
                            FirstSeenUtc = now, LastSeenUtc = now, Details = ex.Message
                        });
                    }
                }
            }

            var currentPaths = current.Select(x => NormalizePath(x.Path))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var old in state.Files.Where(x =>
                         scannedRootPaths.Contains(NormalizePath(x.RootPath)) &&
                         !unavailableDirectories.Any(directory => IsWithin(x.Path, directory)) &&
                         !currentPaths.Contains(NormalizePath(x.Path))))
            {
                current.Add(new LibraryMonitorFile
                {
                    Path = old.Path, RootPath = old.RootPath, Kind = old.Kind,
                    SizeBytes = old.SizeBytes, LastWriteUtc = old.LastWriteUtc,
                    FirstSeenUtc = old.FirstSeenUtc, LastSeenUtc = now, Sha256 = old.Sha256,
                    IsCatalogued = old.IsCatalogued, Status = "Missing",
                    Details = "Previously observed file is no longer present in its monitored folder."
                });
            }

            foreach (var old in state.Files.Where(x =>
                         (!scannedRootPaths.Contains(NormalizePath(x.RootPath)) ||
                          unavailableDirectories.Any(directory => IsWithin(x.Path, directory))) &&
                         !currentPaths.Contains(NormalizePath(x.Path))))
            {
                current.Add(new LibraryMonitorFile
                {
                    Path = old.Path, RootPath = old.RootPath, Kind = old.Kind,
                    SizeBytes = old.SizeBytes, LastWriteUtc = old.LastWriteUtc,
                    FirstSeenUtc = old.FirstSeenUtc, LastSeenUtc = now, Sha256 = old.Sha256,
                    IsCatalogued = old.IsCatalogued, Status = "Unavailable",
                    Details = "The containing folder could not be inspected. The previous observation was preserved; this is not marked missing."
                });
            }

            foreach (var catalogPath in catalogPaths)
            {
                if (currentPaths.Contains(catalogPath) || current.Any(x =>
                    string.Equals(NormalizePath(x.Path), catalogPath, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var root = roots.FirstOrDefault(x => scannedRootPaths.Contains(NormalizePath(x.Path)) &&
                    IsWithin(catalogPath, x.Path));
                if (root is null) continue;
                current.Add(new LibraryMonitorFile
                {
                    Path = catalogPath, RootPath = root.Path, Kind = Classify(catalogPath) ?? "Catalog reference",
                    IsCatalogued = true, FirstSeenUtc = now, LastSeenUtc = now,
                    Status = "Missing", Details = "Catalog references a file that is absent from the monitored folder."
                });
            }

            MarkOrphanSubtitles(current);
            var reports = state.Reports;
            var report = BuildDailyReport(now, roots.Count, discovered, current, errors);
            var today = reports.FirstOrDefault(x => x.ReportDate.Date == now.Date);
            if (today is null) reports.Add(report);
            else
            {
                var index = reports.IndexOf(today);
                reports[index] = report;
            }

            state.Files = current.OrderBy(x => StatusOrder(x.Status))
                .ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList();
            state.LastScanUtc = now;
            state.Reports = reports.OrderByDescending(x => x.ReportDate).Take(365).ToList();

            await _stateGate.WaitAsync(ct);
            try
            {
                var latest = await ReadStateCoreAsync(ct);
                latest.Files = state.Files;
                latest.LastScanUtc = state.LastScanUtc;
                latest.Reports = state.Reports;
                latest.MonitoringEnabled = _monitorCts is not null;
                MergePendingEventsCore(latest);
                await SaveStateCoreAsync(latest, ct);
                state = latest;
            }
            finally { _stateGate.Release(); }

            await SaveDailyReportAsync(report, ct);
            progress?.Report($"Scan complete: {discovered:N0} files inspected, {report.MissingFiles:N0} missing, {report.ChangedFiles:N0} changed.");
            return ToDashboard(state);
        }
        finally { _scanGate.Release(); }
    }

    public async Task<LibraryIntelligenceReport> GetLibraryIntelligenceAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        var roots = await GetEnabledRootsAsync(ct);
        var state = await ReadStateAsync(ct);
        var now = DateTime.UtcNow;
        var insights = new List<LibraryRootHealthInsight>();
        var findings = new List<LibraryHealthFinding>();
        var snapshots = state.StorageSnapshots;
        var totalLibraryBytes = 0L;
        var totalAvailableBytes = 0L;
        var seenDrives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var countedLibraryFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            var files = state.Files.Where(x => IsWithin(x.Path, root.Path) &&
                x.Status != "Missing" && x.Status != "Unavailable").ToList();
            var libraryBytes = files.Sum(x => Math.Max(0, x.SizeBytes));
            foreach (var file in files)
                if (countedLibraryFiles.Add(NormalizePath(file.Path)))
                    totalLibraryBytes = SaturatingAdd(totalLibraryBytes, Math.Max(0, file.SizeBytes));

            try
            {
                var driveRoot = Path.GetPathRoot(Path.GetFullPath(root.Path));
                if (string.IsNullOrWhiteSpace(driveRoot))
                    throw new IOException("The library path does not resolve to a storage volume.");

                var drive = new DriveInfo(driveRoot);
                if (!drive.IsReady)
                    throw new IOException($"Storage volume {driveRoot} is not ready.");

                var total = drive.TotalSize;
                var available = drive.AvailableFreeSpace;
                var freePercent = total > 0 ? available * 100d / total : 0;
                if (seenDrives.Add(drive.Name))
                    totalAvailableBytes = SaturatingAdd(totalAvailableBytes, available);

                var rootSnapshots = snapshots.Where(x =>
                    string.Equals(NormalizePath(x.RootPath), NormalizePath(root.Path),
                        StringComparison.OrdinalIgnoreCase))
                    .OrderBy(x => x.CapturedUtc).ToList();
                var latestSnapshot = rootSnapshots.LastOrDefault();
                if (latestSnapshot is null || latestSnapshot.CapturedUtc.Date != now.Date)
                {
                    snapshots.Add(new LibraryStorageSnapshot
                    {
                        CapturedUtc = now, RootPath = root.Path, DriveName = drive.Name,
                        TotalBytes = total, AvailableBytes = available,
                        LibraryBytes = libraryBytes, FileCount = files.Count
                    });
                    rootSnapshots.Add(snapshots[^1]);
                }
                else
                {
                    latestSnapshot.TotalBytes = total;
                    latestSnapshot.AvailableBytes = available;
                    latestSnapshot.LibraryBytes = libraryBytes;
                    latestSnapshot.FileCount = files.Count;
                    latestSnapshot.DriveName = drive.Name;
                }

                var trend = CalculateDailyGrowth(rootSnapshots);
                var lowSpaceThreshold = Math.Max(50L * 1024 * 1024 * 1024, (long)(total * 0.15));
                double? daysUntilLowSpace = trend.HasValue && trend.Value > 0
                    ? Math.Max(0, (available - lowSpaceThreshold) / trend.Value) : null;

                var capacityStatus = freePercent < 5 ? "Critical"
                    : freePercent < 15 ? "Low"
                    : daysUntilLowSpace is < 30 ? "Forecast risk" : "Healthy";
                var recommendation = capacityStatus switch
                {
                    "Critical" => "Free space urgently. Review large files and expand storage before adding more media.",
                    "Low" => "Plan storage expansion or archive review. Keep a safety margin for downloads and metadata.",
                    "Forecast risk" => "At the observed growth rate, the low-space threshold may be reached within 30 days.",
                    _ => trend.HasValue
                        ? "Capacity is currently comfortable. Continue monitoring the storage growth trend."
                        : "Capacity is currently comfortable. More daily snapshots are needed for a reliable growth estimate."
                };

                insights.Add(new LibraryRootHealthInsight
                {
                    RootPath = root.Path, DisplayName = root.DisplayName, DriveName = drive.Name,
                    TotalBytes = total, AvailableBytes = available, LibraryBytes = libraryBytes,
                    FileCount = files.Count, FreePercent = freePercent,
                    DailyGrowthBytes = trend, EstimatedDaysUntilLowSpace = daysUntilLowSpace,
                    CapacityStatus = capacityStatus, Recommendation = recommendation
                });

                if (freePercent < 5)
                    findings.Add(new LibraryHealthFinding
                    {
                        Severity = "Critical", Category = "Storage capacity",
                        Title = $"{root.DisplayName}: critically low free space",
                        Details = $"Only {freePercent:0.0}% ({FormatBytes(available)}) is available on {drive.Name}.",
                        Recommendation = recommendation, RootPath = root.Path, ScoreImpact = 35
                    });
                else if (freePercent < 15)
                    findings.Add(new LibraryHealthFinding
                    {
                        Severity = "Warning", Category = "Storage capacity",
                        Title = $"{root.DisplayName}: low free space",
                        Details = $"{freePercent:0.0}% ({FormatBytes(available)}) remains available on {drive.Name}.",
                        Recommendation = recommendation, RootPath = root.Path, ScoreImpact = 18
                    });
                else if (daysUntilLowSpace is < 30)
                    findings.Add(new LibraryHealthFinding
                    {
                        Severity = "Warning", Category = "Capacity forecast",
                        Title = $"{root.DisplayName}: capacity threshold approaching",
                        Details = $"Based on observed growth, the 15% free-space threshold may be reached in about {daysUntilLowSpace.Value:0} days.",
                        Recommendation = recommendation, RootPath = root.Path, ScoreImpact = 12
                    });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       ArgumentException or NotSupportedException)
            {
                findings.Add(new LibraryHealthFinding
                {
                    Severity = "Warning", Category = "Storage availability",
                    Title = $"{root.DisplayName}: storage metrics unavailable",
                    Details = ex.Message,
                    Recommendation = "Check that the drive or network share is connected and accessible.",
                    RootPath = root.Path, ScoreImpact = 15
                });
            }
        }

        var missing = state.Files.Count(x => x.Status == "Missing" && x.IsCatalogued && !x.IsAcknowledged);
        var changed = state.Files.Count(x => (x.Status is "Changed" or "Hash changed") && !x.IsAcknowledged);
        var unavailable = state.Files.Count(x => x.Status == "Unavailable" && !x.IsAcknowledged);
        var incomplete = state.Files.Count(x => x.Status == "Incomplete transfer" && !x.IsAcknowledged);
        var orphanSubtitles = state.Files.Count(x => x.Status == "Orphan subtitle" && !x.IsAcknowledged);

        AddCountFinding(findings, missing, "Critical", "Catalog integrity",
            "Catalogued media files are missing",
            "One or more database records point to files that were not found during the latest accessible scan.",
            "Reconnect the storage volume or verify the file location before changing catalog records.", 25);
        AddCountFinding(findings, changed, "Warning", "File integrity",
            "Media files changed since the previous scan",
            "Stable file metadata or SHA-256 values differ from the stored observation.",
            "Review the affected files and confirm whether the change was expected.", 15);
        AddCountFinding(findings, unavailable, "Warning", "Scan coverage",
            "Some library paths could not be inspected",
            "The monitoring service retained previous observations instead of treating inaccessible folders as deleted.",
            "Restore access to the affected folders and run another scan.", 12);
        AddCountFinding(findings, incomplete, "Warning", "Transfer health",
            "Incomplete transfers detected",
            "Temporary or partial-download files remain in monitored folders.",
            "Check the download client and verify completion before importing these files.", 8);
        AddCountFinding(findings, orphanSubtitles, "Info", "Subtitle matching",
            "Subtitles without a matching video detected",
            "Some untracked subtitle files do not match a video filename in the same folder.",
            "Check language suffixes and media filenames before linking or moving subtitles.", 3);

        if (state.LastScanUtc is null)
            findings.Add(new LibraryHealthFinding
            {
                Severity = "Warning", Category = "Monitoring coverage",
                Title = "No successful monitoring scan recorded",
                Details = "There is no baseline snapshot from which to assess library integrity.",
                Recommendation = "Run a scan from Smart Library Monitoring.", ScoreImpact = 15
            });
        else if (now - state.LastScanUtc.Value > TimeSpan.FromHours(24))
            findings.Add(new LibraryHealthFinding
            {
                Severity = "Warning", Category = "Monitoring coverage",
                Title = "Library snapshot is older than 24 hours",
                Details = $"The last scan completed at {state.LastScanUtc.Value.ToLocalTime():g} UTC.",
                Recommendation = "Open Smart Library Monitoring and run a fresh reconciliation scan.", ScoreImpact = 10
            });

        var latestDaily = state.Reports.OrderByDescending(x => x.ReportDate).FirstOrDefault();
        if (latestDaily?.ScanErrors > 0)
            findings.Add(new LibraryHealthFinding
            {
                Severity = "Warning", Category = "Scan reliability",
                Title = "Errors occurred during the latest daily scan",
                Details = $"{latestDaily.ScanErrors:N0} scan error(s) were recorded.",
                Recommendation = "Inspect filesystem events and restore access to affected folders.", ScoreImpact = 8
            });

        var score = Math.Clamp(100 - findings.Sum(x => x.ScoreImpact), 0, 100);
        var label = score >= 90 ? "Healthy" : score >= 75 ? "Good"
            : score >= 55 ? "Needs attention" : "At risk";
        var criticalCount = findings.Count(x => x.Severity == "Critical");
        var warningCount = findings.Count(x => x.Severity == "Warning");
        var infoCount = findings.Count(x => x.Severity == "Info");

        await _stateGate.WaitAsync(ct);
        try
        {
            var latest = await ReadStateCoreAsync(ct);
            latest.StorageSnapshots = snapshots
                .OrderByDescending(x => x.CapturedUtc).Take(roots.Count * 45 + 90).ToList();
            await SaveStateCoreAsync(latest, ct);
        }
        finally { _stateGate.Release(); }

        return new LibraryIntelligenceReport
        {
            GeneratedUtc = now, HealthScore = score, HealthLabel = label,
            Summary = findings.Count == 0
                ? "No capacity or integrity warnings were found in the available monitoring data."
                : $"{criticalCount} critical, {warningCount} warning and {infoCount} informational finding(s) require review.",
            CriticalFindings = criticalCount, WarningFindings = warningCount, InfoFindings = infoCount,
            TotalLibraryBytes = totalLibraryBytes, TotalAvailableBytes = totalAvailableBytes,
            Roots = insights, Findings = findings.OrderByDescending(x =>
                x.Severity == "Critical" ? 3 : x.Severity == "Warning" ? 2 : 1).ToList(),
            Limitations =
            [
                "This is a rule-based health score, not a machine-learning prediction or a diagnosis of physical drive failure.",
                "Capacity forecasts require at least two snapshots separated by one day and assume recent linear growth continues.",
                "SMART/NVMe hardware telemetry, temperature, bad-sector counts and vendor diagnostics are not queried.",
                "Storage metrics may be unavailable for disconnected or permission-restricted network shares."
            ]
        };
    }

    private static void AddCountFinding(List<LibraryHealthFinding> findings, int count,
        string severity, string category, string title, string details,
        string recommendation, int impactPerItem)
    {
        if (count <= 0) return;
        findings.Add(new LibraryHealthFinding
        {
            Severity = severity, Category = category, Title = $"{title} ({count:N0})",
            Details = details, Recommendation = recommendation,
            ScoreImpact = Math.Min(severity == "Critical" ? 40 : 25, count * impactPerItem)
        });
    }

    private static double? CalculateDailyGrowth(IReadOnlyList<LibraryStorageSnapshot> snapshots)
    {
        var samples = snapshots.Where(x => x.LibraryBytes >= 0)
            .OrderBy(x => x.CapturedUtc).ToList();
        if (samples.Count < 2) return null;
        var first = samples[0];
        var last = samples[^1];
        var days = (last.CapturedUtc - first.CapturedUtc).TotalDays;
        if (days < 1 || last.LibraryBytes <= first.LibraryBytes) return null;
        return (last.LibraryBytes - first.LibraryBytes) / days;
    }

    private static long SaturatingAdd(long left, long right) =>
        right > 0 && left > long.MaxValue - right ? long.MaxValue : left + right;

    private static string FormatBytes(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024d / 1024 / 1024:0.0} GB"
        : $"{bytes / 1024d / 1024:0.0} MB";

    public async Task<LibraryMonitorDashboard> GetDashboardAsync(CancellationToken ct = default)
    {
        await _stateGate.WaitAsync(ct);
        try
        {
            var state = await ReadStateCoreAsync(ct);
            var hadPending = !_pendingEvents.IsEmpty || !_watcherErrors.IsEmpty;
            if (hadPending)
            {
                MergePendingEventsCore(state);
                await SaveStateCoreAsync(state, ct);
            }
            return ToDashboard(state);
        }
        finally { _stateGate.Release(); }
    }

    public async Task AcknowledgeIssueAsync(string path, CancellationToken ct = default)
    {
        var normalized = NormalizePath(path);
        await _stateGate.WaitAsync(ct);
        try
        {
            var state = await ReadStateCoreAsync(ct);
            var item = state.Files.FirstOrDefault(x =>
                string.Equals(NormalizePath(x.Path), normalized, StringComparison.OrdinalIgnoreCase));
            if (item is null) throw new InvalidOperationException("The selected observation is no longer in the monitoring snapshot.");
            item.IsAcknowledged = true;
            if (item.Status is not "Ready" and not "Indexed")
            {
                item.Status = "Reviewed";
                item.Details = "Reviewed by the user. A later filesystem change will reopen this item.";
            }
            await SaveStateCoreAsync(state, ct);
        }
        finally { _stateGate.Release(); }
    }

    public void OpenSelectedFileLocation(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var target = File.Exists(path) ? path : Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(target) || !Directory.Exists(target) && !File.Exists(target))
            throw new FileNotFoundException("The file or containing folder is no longer available.", path);
        var args = File.Exists(target) ? $"/select,\"{target}\"" : $"\"{target}\"";
        Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
    }

    private async Task RunPeriodicScansAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try { await ScanNowAsync(null, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { _watcherErrors.Enqueue("Scheduled scan failed: " + ex.Message); }
        }
    }

    private async Task<IReadOnlyList<LibraryRoot>> GetEnabledRootsAsync(CancellationToken ct)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.LibraryRoots.AsNoTracking().Where(x => x.IsEnabled)
            .OrderBy(x => x.DisplayName).ToListAsync(ct);
    }

    private static async Task<HashSet<string>> GetCatalogPathsAsync(CancellationToken ct)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var paths = new List<string>();
        paths.AddRange(await db.MovieFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct));
        paths.AddRange(await db.EpisodeFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct));
        paths.AddRange(await db.SubtitleTracks.AsNoTracking().Where(x => x.FilePath != null && x.FilePath != "")
            .Select(x => x.FilePath!).ToListAsync(ct));
        paths.AddRange(await db.EpisodeSubtitleTracks.AsNoTracking().Where(x => x.IsExternal &&
            x.FilePath != null && x.FilePath != "").Select(x => x.FilePath!).ToListAsync(ct));
        return paths.Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(NormalizePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> EnumerateCandidateFiles(string root, CancellationToken ct, Action<string, string> onError)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(directory).ToArray(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                onError(directory, $"Cannot enumerate {directory}: {ex.Message}");
                continue;
            }

            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                if (Classify(file) is not null) yield return file;
            }

            IEnumerable<string> subdirectories;
            try { subdirectories = Directory.EnumerateDirectories(directory).ToArray(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                onError(directory, $"Cannot enumerate folders under {directory}: {ex.Message}");
                continue;
            }

            foreach (var subdirectory in subdirectories)
            {
                try
                {
                    if ((File.GetAttributes(subdirectory) & FileAttributes.ReparsePoint) == 0)
                        pending.Push(subdirectory);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { onError(subdirectory, $"Cannot inspect {subdirectory}: {ex.Message}"); }
            }
        }
    }

    private static string? Classify(string path)
    {
        var name = Path.GetFileName(path);
        var extension = Path.GetExtension(path);
        if (TemporaryExtensions.Contains(extension) ||
            name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".download", StringComparison.OrdinalIgnoreCase))
            return "Incomplete transfer";
        if (VideoExtensions.Contains(extension)) return "Video";
        if (SubtitleExtensions.Contains(extension)) return "Subtitle";
        return null;
    }

    private static void MarkOrphanSubtitles(List<LibraryMonitorFile> files)
    {
        var videos = files.Where(x => x.Kind == "Video" && x.Status != "Missing")
            .Select(x => NormalizePath(Path.Combine(
                Path.GetDirectoryName(x.Path) ?? "", Path.GetFileNameWithoutExtension(x.Path))))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var subtitle in files.Where(x => x.Kind == "Subtitle" && x.Status is not "Missing"))
        {
            if (subtitle.IsCatalogued) continue;
            var directory = Path.GetDirectoryName(subtitle.Path) ?? "";
            var stem = Path.GetFileNameWithoutExtension(subtitle.Path);
            var candidate = stem;
            if (candidate.EndsWith(".forced", StringComparison.OrdinalIgnoreCase))
                candidate = candidate[..^7];
            var lastDot = candidate.LastIndexOf('.');
            if (lastDot > 0) candidate = candidate[..lastDot];

            var exactKey = NormalizePath(Path.Combine(directory, stem));
            var candidateKey = NormalizePath(Path.Combine(directory, candidate));
            if (!videos.Contains(exactKey) && !videos.Contains(candidateKey) &&
                (subtitle.Status is "New subtitle" or "Untracked"))
            {
                subtitle.Status = "Orphan subtitle";
                subtitle.Details = "No video with a matching base name was found in the same folder.";
            }
        }
    }

    private static LibraryDailyReport BuildDailyReport(DateTime now, int roots,
        int discovered, IReadOnlyList<LibraryMonitorFile> files, int errors)
    {
        var report = new LibraryDailyReport
        {
            ReportDate = now.Date, GeneratedUtc = now, RootsScanned = roots,
            FilesScanned = discovered, ScanErrors = errors,
            NewFiles = files.Count(x => x.Status == "New file"),
            NewSubtitles = files.Count(x => x.Status is "New subtitle" or "Orphan subtitle"),
            MissingFiles = files.Count(x => x.Status == "Missing"),
            ChangedFiles = files.Count(x => x.Status is "Changed" or "Hash changed"),
            UnstableFiles = files.Count(x => x.Status == "Changing"),
            UnavailableFiles = files.Count(x => x.Status == "Unavailable"),
            UntrackedFiles = files.Count(x => x.Status == "Untracked"),
            IncompleteTransfers = files.Count(x => x.Status == "Incomplete transfer")
        };
        report.Summary = $"{report.FilesScanned:N0} files inspected · {report.MissingFiles:N0} missing · " +
            $"{report.ChangedFiles:N0} changed · {report.NewFiles + report.NewSubtitles:N0} new media/subtitle items · " +
            $"{report.ScanErrors:N0} scan errors";
        return report;
    }

    private async Task SaveDailyReportAsync(LibraryDailyReport report, CancellationToken ct)
    {
        Directory.CreateDirectory(DailyReportsDirectory);
        var path = Path.Combine(DailyReportsDirectory, $"{report.ReportDate:yyyy-MM-dd}.json");
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(report, JsonOptions), ct);
        File.Move(temp, path, true);
    }

    private void QueueWatcherEvent(LibraryMonitorEvent item) => _pendingEvents.Enqueue(item);

    private void MergePendingEventsCore(LibraryMonitorState state)
    {
        while (_pendingEvents.TryDequeue(out var item))
            state.Events.Add(item);
        while (_watcherErrors.TryDequeue(out var error))
            state.Events.Add(new LibraryMonitorEvent
            {
                ChangeType = "Watcher error", Kind = "System", Message = error
            });
        state.Events = state.Events.OrderByDescending(x => x.OccurredUtc).Take(500).ToList();
    }

    private void RecordWatcherEvent(string root, string type, string path)
    {
        if (Directory.Exists(path)) return;
        var kind = Classify(path) ?? "Other";
        QueueWatcherEvent(new LibraryMonitorEvent
        {
            RootPath = root, ChangeType = type, Path = path, Kind = kind,
            Message = $"{type}: {Path.GetFileName(path)}"
        });
    }

    private void RecordRenameEvent(string root, RenamedEventArgs e)
    {
        if (Directory.Exists(e.FullPath)) return;
        QueueWatcherEvent(new LibraryMonitorEvent
        {
            RootPath = root, ChangeType = "Renamed", Path = e.FullPath,
            OldPath = e.OldFullPath, Kind = Classify(e.FullPath) ?? "Other",
            Message = $"{Path.GetFileName(e.OldFullPath)} → {Path.GetFileName(e.FullPath)}"
        });
    }

    private void RecordWatcherError(string root, Exception exception) =>
        _watcherErrors.Enqueue($"{root}: watcher overflow or error: {exception.Message}");

    private async Task<LibraryMonitorState> ReadStateAsync(CancellationToken ct)
    {
        await _stateGate.WaitAsync(ct);
        try { return await ReadStateCoreAsync(ct); }
        finally { _stateGate.Release(); }
    }

    private async Task<LibraryMonitorState> ReadStateCoreAsync(CancellationToken ct)
    {
        if (!File.Exists(StatePath)) return new LibraryMonitorState();
        try
        {
            var json = await File.ReadAllTextAsync(StatePath, ct);
            return JsonSerializer.Deserialize<LibraryMonitorState>(json) ?? new LibraryMonitorState();
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Library monitoring state is invalid. Preserve the file before repair.", ex);
        }
    }

    private async Task SaveStateCoreAsync(LibraryMonitorState state, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        var temp = StatePath + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(state, JsonOptions), ct);
        File.Move(temp, StatePath, true);
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
    }

    private static LibraryMonitorDashboard ToDashboard(LibraryMonitorState state)
    {
        var active = state.Files.Where(x => !x.IsAcknowledged &&
            x.Status is not "Ready" and not "Indexed").ToList();
        return new LibraryMonitorDashboard
        {
            IsMonitoring = state.MonitoringEnabled,
            LastScanUtc = state.LastScanUtc,
            Status = state.MonitoringEnabled ? "Monitoring enabled · periodic reconciliation every 15 minutes"
                : "Monitoring stopped · last saved scan is available",
            Files = state.Files,
            Events = state.Events.OrderByDescending(x => x.OccurredUtc).Take(200).ToList(),
            Reports = state.Reports.OrderByDescending(x => x.ReportDate).Take(90).ToList(),
            IssueCount = active.Count,
            NewFileCount = state.Files.Count(x => !x.IsAcknowledged && x.Status == "New file"),
            MissingCount = state.Files.Count(x => !x.IsAcknowledged && x.Status == "Missing"),
            ChangedCount = state.Files.Count(x => !x.IsAcknowledged && (x.Status is "Changed" or "Hash changed")),
            SubtitleCount = state.Files.Count(x => x.Kind == "Subtitle")
        };
    }

    private static string NormalizePath(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        { return path.Trim(); }
    }

    private static bool IsWithin(string path, string root)
    {
        var normalizedRoot = NormalizePath(root);
        var normalizedPath = NormalizePath(path);
        return normalizedPath.StartsWith(normalizedRoot + Path.DirectorySeparatorChar,
                   StringComparison.OrdinalIgnoreCase) ||
               string.Equals(normalizedPath, normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static int StatusOrder(string status) => status switch
    {
        "Missing" => 0, "Unavailable" => 1, "Hash changed" => 2, "Changed" => 3,
        "Incomplete transfer" => 4, "Changing" => 5, "Orphan subtitle" => 6,
        "New file" => 7, "New subtitle" => 8, "Untracked" => 9, _ => 10
    };

    private void StopWatchers()
    {
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }
        _watchers.Clear();
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(LibraryMonitoringService));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopWatchers();
        _monitorCts?.Cancel();
        _monitorCts?.Dispose();
        _stateGate.Dispose();
        _scanGate.Dispose();
    }
}
