using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

public sealed class StorageDashboardService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string SnapshotPath => Path.Combine(DatabaseBootstrapper.DataDirectory,
        "Reports", "StorageDashboard", "daily-snapshots.json");

    public async Task<StorageDashboardReport> BuildReportAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var roots = await db.LibraryRoots.AsNoTracking()
            .Where(x => x.IsEnabled)
            .OrderBy(x => x.Path)
            .Select(x => new RootRecord
            {
                Path = x.Path,
                DisplayName = x.DisplayName
            }).ToListAsync(ct);

        var movieFiles = await db.MovieFiles.AsNoTracking()
            .Select(x => new FileRecord { Path = x.FilePath, SizeBytes = x.SizeBytes ?? 0, Kind = "Movie" })
            .ToListAsync(ct);
        var episodeFiles = await db.EpisodeFiles.AsNoTracking()
            .Select(x => new FileRecord { Path = x.FilePath, SizeBytes = x.SizeBytes ?? 0, Kind = "Episode" })
            .ToListAsync(ct);

        var allFiles = movieFiles.Concat(episodeFiles).ToList();
        var aggregates = roots.Select(root => new RootAggregate
        {
            Path = NormalizePath(root.Path),
            DisplayName = string.IsNullOrWhiteSpace(root.DisplayName) ? root.Path : root.DisplayName
        }).Where(x => !string.IsNullOrWhiteSpace(x.Path)).ToList();

        foreach (var file in allFiles)
        {
            ct.ThrowIfCancellationRequested();
            var normalizedFile = NormalizePath(file.Path);
            var owner = aggregates
                .Where(x => IsWithin(normalizedFile, x.Path))
                .OrderByDescending(x => x.Path.Length)
                .FirstOrDefault();

            if (owner is null) continue;
            var exists = File.Exists(file.Path);
            if (!exists) owner.MissingFileCount++;
            var bytes = file.SizeBytes > 0 ? file.SizeBytes : TryGetFileLength(file.Path);
            if (file.Kind == "Movie")
            {
                owner.MovieBytes += bytes;
                owner.MovieFileCount++;
            }
            else
            {
                owner.EpisodeBytes += bytes;
                owner.EpisodeFileCount++;
            }
        }

        var snapshots = new List<StorageDashboardSnapshot>();
        foreach (var aggregate in aggregates)
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = ReadVolume(aggregate);
            snapshots.Add(snapshot);
        }

        var history = await LoadSnapshotsAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var snapshot in snapshots)
        {
            var key = NormalizePath(snapshot.RootPath);
            var today = history.FindIndex(x =>
                NormalizePath(x.RootPath) == key &&
                x.CapturedUtc.Date == now.Date);
            if (today >= 0) history[today] = snapshot;
            else history.Add(snapshot);
        }
        history = history.OrderBy(x => x.CapturedUtc)
            .TakeLast(4000).ToList();
        await SaveSnapshotsAsync(history, ct);

        var forecasts = snapshots.Select(snapshot =>
        {
            var samples = history.Where(x =>
                    NormalizePath(x.RootPath) == NormalizePath(snapshot.RootPath) &&
                    x.CapturedUtc >= now.AddDays(-30) &&
                    x.CapturedUtc <= now)
                .OrderBy(x => x.CapturedUtc).ToList();

            double? days = null;
            long monthlyGrowth = 0;
            if (samples.Count >= 2)
            {
                var first = samples[0];
                var elapsedDays = (snapshot.CapturedUtc - first.CapturedUtc).TotalDays;
                var growth = snapshot.LibraryBytes - first.LibraryBytes;
                if (elapsedDays >= 1 && growth > 0)
                {
                    monthlyGrowth = (long)(growth / elapsedDays * 30d);
                    var dailyGrowth = growth / elapsedDays;
                    if (snapshot.IsReady && dailyGrowth > 0)
                        days = Math.Max(0, snapshot.FreeBytes / dailyGrowth);
                }
            }

            return new StorageGrowthForecast
            {
                RootPath = snapshot.RootPath,
                DisplayName = snapshot.DisplayName,
                CurrentLibraryBytes = snapshot.LibraryBytes,
                MonthlyGrowthBytes = monthlyGrowth,
                DaysUntilFull = days
            };
        }).ToList();

        // Count each physical volume once for capacity totals, even if multiple library roots share it.
        var distinctVolumes = snapshots
            .Where(x => x.IsReady)
            .GroupBy(x => string.IsNullOrWhiteSpace(x.VolumeName)
                ? NormalizePath(x.RootPath)
                : x.VolumeName + "|" + x.TotalBytes)
            .Select(x => x.First()).ToList();

        return new StorageDashboardReport
        {
            GeneratedUtc = now,
            Volumes = snapshots,
            Forecasts = forecasts,
            TotalCapacityBytes = distinctVolumes.Sum(x => x.TotalBytes),
            TotalFreeBytes = distinctVolumes.Sum(x => x.FreeBytes),
            TotalLibraryBytes = snapshots.Sum(x => x.LibraryBytes),
            MovieBytes = snapshots.Sum(x => x.MovieBytes),
            EpisodeBytes = snapshots.Sum(x => x.EpisodeBytes),
            MissingFileCount = snapshots.Sum(x => x.MissingFileCount),
            WarningCount = snapshots.Count(x => x.Health == "Low space"),
            CriticalCount = snapshots.Count(x => x.Health == "Critical" || x.Health == "Unavailable")
        };
    }

    private static StorageDashboardSnapshot ReadVolume(RootAggregate aggregate)
    {
        var result = new StorageDashboardSnapshot
        {
            RootPath = aggregate.Path,
            DisplayName = aggregate.DisplayName,
            LibraryBytes = aggregate.MovieBytes + aggregate.EpisodeBytes,
            MovieBytes = aggregate.MovieBytes,
            EpisodeBytes = aggregate.EpisodeBytes,
            MovieFileCount = aggregate.MovieFileCount,
            EpisodeFileCount = aggregate.EpisodeFileCount,
            MissingFileCount = aggregate.MissingFileCount
        };

        try
        {
            var volumeRoot = Path.GetPathRoot(aggregate.Path);
            if (string.IsNullOrWhiteSpace(volumeRoot))
                throw new ArgumentException("Storage root has no volume root.", nameof(aggregate));
            var drive = new DriveInfo(volumeRoot);
            result.IsReady = drive.IsReady;
            if (!drive.IsReady) return result;
            result.VolumeName = drive.Name;
            result.DriveFormat = drive.DriveFormat;
            result.DriveType = drive.DriveType.ToString();
            result.TotalBytes = drive.TotalSize;
            result.FreeBytes = drive.AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            result.IsReady = false;
        }

        return result;
    }

    private async Task<List<StorageDashboardSnapshot>> LoadSnapshotsAsync(CancellationToken ct)
    {
        if (!File.Exists(SnapshotPath)) return [];
        try
        {
            var json = await File.ReadAllTextAsync(SnapshotPath, ct);
            return JsonSerializer.Deserialize<List<StorageDashboardSnapshot>>(json) ?? [];
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Storage dashboard history is invalid. Preserve the snapshot file and repair it before continuing.", ex);
        }
    }

    private async Task SaveSnapshotsAsync(List<StorageDashboardSnapshot> snapshots, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SnapshotPath)!);
        var temp = SnapshotPath + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(snapshots, JsonOptions), ct);
        File.Move(temp, SnapshotPath, true);
    }

    private static long TryGetFileLength(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return path.Trim(); }
    }

    private static bool IsWithin(string filePath, string rootPath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(rootPath)) return false;
        if (string.Equals(filePath, rootPath, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        return filePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class RootRecord
    {
        public string Path { get; init; } = "";
        public string DisplayName { get; init; } = "";
    }

    private sealed class FileRecord
    {
        public string Path { get; init; } = "";
        public long SizeBytes { get; init; }
        public string Kind { get; init; } = "";
    }

    private sealed class RootAggregate
    {
        public string Path { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public long MovieBytes { get; set; }
        public long EpisodeBytes { get; set; }
        public int MovieFileCount { get; set; }
        public int EpisodeFileCount { get; set; }
        public int MissingFileCount { get; set; }
    }
}
