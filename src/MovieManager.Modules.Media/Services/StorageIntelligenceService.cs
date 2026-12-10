using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

public sealed class StorageIntelligenceService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private const long MinimumFreeReserveBytes = 2L * 1024 * 1024 * 1024;
    public string TierConfigPath => Path.Combine(DatabaseBootstrapper.DataDirectory,
        "Reports", "StorageIntelligence", "storage-tiers.json");

    public async Task<StorageIntelligenceReport> BuildReportAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var rootRecords = await db.LibraryRoots.AsNoTracking()
            .Where(x => x.IsEnabled)
            .Select(x => new RootInfo { Path = x.Path, DisplayName = x.DisplayName })
            .ToListAsync(ct);

        var tiers = await LoadTiersAsync(ct);
        var roots = rootRecords.Select(x =>
        {
            var path = Normalize(x.Path);
            var free = GetFreeBytes(path);
            return new StorageTierRoot
            {
                RootPath = path,
                DisplayName = string.IsNullOrWhiteSpace(x.DisplayName) ? path : x.DisplayName,
                Tier = tiers.TryGetValue(path, out var tier) ? tier : "Unclassified",
                VolumeKey = Path.GetPathRoot(path) ?? path,
                FreeBytes = free
            };
        }).ToList();

        var movieFiles = await db.MovieFiles.AsNoTracking()
            .Select(x => new MediaRecord
            {
                MediaKind = "Movie",
                FileId = x.Id,
                CatalogItemId = x.MovieId,
                Title = x.Movie == null ? $"Movie #{x.MovieId}" : x.Movie.TitleOriginal,
                Path = x.FilePath,
                SizeBytes = x.SizeBytes ?? 0
            }).ToListAsync(ct);

        var episodeFiles = await db.EpisodeFiles.AsNoTracking()
            .Select(x => new MediaRecord
            {
                MediaKind = "Episode",
                FileId = x.Id,
                CatalogItemId = x.EpisodeId,
                Title = x.Episode == null
                    ? $"Episode #{x.EpisodeId}"
                    : (x.Episode.Season != null && x.Episode.Season.TvSeries != null
                        ? x.Episode.Season.TvSeries.TitleOriginal + " · "
                        : "") + (x.Episode.Name ?? (x.Episode.Season == null
                            ? $"Episode {x.Episode.EpisodeNumber:00}"
                            : $"S{x.Episode.Season.SeasonNumber:00}E{x.Episode.EpisodeNumber:00}")),
                Path = x.FilePath,
                SizeBytes = x.SizeBytes ?? 0
            }).ToListAsync(ct);

        var watchStates = await db.ProfileCatalogWatchStates.AsNoTracking()
            .Select(x => new WatchRecord
            {
                CatalogType = x.CatalogType,
                CatalogItemId = x.CatalogItemId,
                MediaFileId = x.MediaFileId,
                LastPlayedUtc = x.LastPlayedUtc,
                TotalWatchedSeconds = x.TotalWatchedSeconds,
                IsWatched = x.IsWatched,
                Status = x.Status
            }).ToListAsync(ct);

        var watchHistory = await db.ProfileWatchHistory.AsNoTracking()
            .Select(x => new HistoryRecord
            {
                CatalogType = x.CatalogType,
                CatalogItemId = x.CatalogItemId,
                WatchedAtUtc = x.WatchedAtUtc
            }).ToListAsync(ct);

        var statesByFile = watchStates
            .GroupBy(x => (Type: x.CatalogType.ToUpperInvariant(), Id: x.MediaFileId))
            .ToDictionary(x => x.Key, x => x.ToList());
        var historyByItem = watchHistory
            .GroupBy(x => (Type: x.CatalogType.ToUpperInvariant(), Id: x.CatalogItemId))
            .ToDictionary(x => x.Key, x => x.ToList());

        var all = movieFiles.Concat(episodeFiles).ToList();
        var recommendations = new List<StorageRecommendation>();
        var now = DateTime.UtcNow;

        foreach (var file in all)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(file.Path) || !File.Exists(file.Path)) continue;
            var fullPath = Normalize(file.Path);
            var source = roots.Where(x => IsWithin(fullPath, x.RootPath))
                .OrderByDescending(x => x.RootPath.Length).FirstOrDefault();
            if (source is null) continue;

            var catalogType = file.MediaKind;
            statesByFile.TryGetValue((catalogType.ToUpperInvariant(), file.FileId), out var storedStates);
            var states = (storedStates ?? []).Where(x =>
                x.TotalWatchedSeconds > 0 || x.IsWatched ||
                string.Equals(x.Status, "Watching", StringComparison.OrdinalIgnoreCase)).ToList();
            historyByItem.TryGetValue((catalogType.ToUpperInvariant(), file.CatalogItemId), out var history);
            history ??= [];

            var lastPlayed = states.Select(x => (DateTime?)x.LastPlayedUtc)
                .Concat(history.Select(x => (DateTime?)x.WatchedAtUtc))
                .Where(x => x.HasValue).Max();
            var playCount = history.Count + states.Count(x => x.TotalWatchedSeconds > 0 || x.IsWatched);
            var daysSince = lastPlayed.HasValue ? Math.Max(0, (now - lastPlayed.Value).TotalDays) : double.PositiveInfinity;
            var usageClass = daysSince <= 30 || playCount >= 3 && daysSince <= 90
                ? "Hot"
                : daysSince <= 180 || playCount > 0 ? "Warm" : "Cold";
            var usageScore = ScoreUsage(daysSince, playCount);
            var targetTier = usageClass switch { "Hot" => "Fast", "Warm" => "Balanced", _ => "Archive" };

            var size = file.SizeBytes > 0 ? file.SizeBytes : TryLength(file.Path);
            var target = roots.Where(x =>
                    x.Tier == targetTier &&
                    !string.Equals(x.RootPath, source.RootPath, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(x.VolumeKey, source.VolumeKey, StringComparison.OrdinalIgnoreCase) &&
                    x.FreeBytes >= MinimumFreeReserveBytes &&
                    size <= x.FreeBytes - MinimumFreeReserveBytes)
                .OrderByDescending(x => x.FreeBytes)
                .FirstOrDefault();

            var needsMove = source.Tier != targetTier;
            if (!needsMove) continue;

            recommendations.Add(new StorageRecommendation
            {
                MediaKind = file.MediaKind,
                FileId = file.FileId,
                Title = file.Title,
                SourcePath = file.Path,
                SourceRoot = source.RootPath,
                SourceTier = source.Tier,
                TargetTier = targetTier,
                SuggestedDestinationRoot = target?.RootPath ?? "",
                SizeBytes = size,
                UsageClass = usageClass,
                UsageScore = usageScore,
                LastPlayedUtc = lastPlayed,
                PlayCount = playCount,
                Reason = BuildReason(usageClass, lastPlayed, playCount, source.Tier, targetTier),
                Status = target is null ? "No destination" : "Suggested"
            });
        }

        return new StorageIntelligenceReport
        {
            GeneratedUtc = now,
            Roots = roots,
            Recommendations = recommendations
                .OrderBy(x => x.SuggestedDestinationRoot.Length == 0 ? 1 : 0)
                .ThenBy(x => x.UsageClass == "Cold" ? 0 : x.UsageClass == "Warm" ? 1 : 2)
                .ThenByDescending(x => x.SizeBytes)
                .ToList(),
            HotCount = recommendations.Count(x => x.UsageClass == "Hot"),
            WarmCount = recommendations.Count(x => x.UsageClass == "Warm"),
            ColdCount = recommendations.Count(x => x.UsageClass == "Cold"),
            UnplacedCount = recommendations.Count(x => string.IsNullOrWhiteSpace(x.SuggestedDestinationRoot))
        };
    }

    public async Task SaveTierAsync(string rootPath, string tier, CancellationToken ct = default)
    {
        if (tier is not ("Fast" or "Balanced" or "Archive" or "Unclassified"))
            throw new ArgumentOutOfRangeException(nameof(tier), "Unknown storage tier.");
        var full = Normalize(rootPath);
        var tiers = await LoadTiersAsync(ct);
        tiers[full] = tier;
        Directory.CreateDirectory(Path.GetDirectoryName(TierConfigPath)!);
        var temp = TierConfigPath + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(tiers, JsonOptions), ct);
        File.Move(temp, TierConfigPath, true);
    }

    public async Task<StorageBenchmarkResult> BenchmarkReadAsync(string rootPath, CancellationToken ct = default)
    {
        var fullRoot = Normalize(rootPath);
        await using var db = DatabaseBootstrapper.CreateContext();
        var moviePaths = await db.MovieFiles.AsNoTracking()
            .Select(x => x.FilePath).ToListAsync(ct);
        var episodePaths = await db.EpisodeFiles.AsNoTracking()
            .Select(x => x.FilePath).ToListAsync(ct);
        var samplePath = moviePaths.Concat(episodePaths)
            .Where(x => !string.IsNullOrWhiteSpace(x) && IsWithin(Normalize(x), fullRoot) && File.Exists(x))
            .OrderByDescending(x => TryLength(x))
            .FirstOrDefault();

        if (samplePath is null)
            throw new InvalidOperationException("No accessible media file was found under this root for a read benchmark.");

        const int bufferSize = 1024 * 1024;
        const long maximumBytes = 128L * 1024 * 1024;
        var buffer = new byte[bufferSize];
        long total = 0;
        var clock = Stopwatch.StartNew();
        await using (var stream = new FileStream(samplePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            int read;
            while (total < maximumBytes &&
                   (read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, maximumBytes - total)), ct)) > 0)
                total += read;
        }
        clock.Stop();
        var seconds = Math.Max(clock.Elapsed.TotalSeconds, 0.001);
        return new StorageBenchmarkResult
        {
            RootPath = fullRoot,
            FilePath = samplePath,
            BytesRead = total,
            ElapsedSeconds = seconds,
            ReadMegabytesPerSecond = total / 1024d / 1024d / seconds,
            Note = "Read-only sample benchmark. Results depend on cache, file size, network and current system load."
        };
    }

    private async Task<Dictionary<string, string>> LoadTiersAsync(CancellationToken ct)
    {
        if (!File.Exists(TierConfigPath)) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var json = await File.ReadAllTextAsync(TierConfigPath, ct);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
            return new Dictionary<string, string>(loaded, StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Storage tier configuration is invalid. Preserve the file and repair it before continuing.", ex);
        }
    }

    private static int ScoreUsage(double daysSince, int playCount)
    {
        var recency = double.IsPositiveInfinity(daysSince) ? 0 : daysSince <= 7 ? 70 :
            daysSince <= 30 ? 55 : daysSince <= 90 ? 35 : daysSince <= 180 ? 20 : 5;
        return (int)Math.Clamp(recency + Math.Min(playCount * 5, 30), 0, 100);
    }

    private static string BuildReason(string usage, DateTime? lastPlayed, int plays, string currentTier, string targetTier)
    {
        var recency = lastPlayed.HasValue ? $"Last played {Math.Max(0, (DateTime.UtcNow - lastPlayed.Value).Days)} day(s) ago" : "No watch activity recorded";
        return $"{usage} usage ({plays} play event(s)); {recency}. Move from {currentTier} to {targetTier} tier.";
    }

    private static long GetFreeBytes(string path)
    {
        try
        {
            var volumeRoot = Path.GetPathRoot(path);
            if (string.IsNullOrWhiteSpace(volumeRoot)) return -1;
            var drive = new DriveInfo(volumeRoot);
            return drive.IsReady ? drive.AvailableFreeSpace : -1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return -1;
        }
    }

    private static long TryLength(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            var full = Path.GetFullPath(path);
            var volumeRoot = Path.GetPathRoot(full) ?? "";
            var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.Length < volumeRoot.Length ? volumeRoot : trimmed;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim();
        }
    }

    private static bool IsWithin(string file, string root)
    {
        if (string.Equals(file, root, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class RootInfo
    {
        public string Path { get; init; } = "";
        public string DisplayName { get; init; } = "";
    }
    private sealed class MediaRecord
    {
        public string MediaKind { get; init; } = "";
        public int FileId { get; init; }
        public int CatalogItemId { get; init; }
        public string Title { get; init; } = "";
        public string Path { get; init; } = "";
        public long SizeBytes { get; init; }
    }
    private sealed class WatchRecord
    {
        public string CatalogType { get; init; } = "";
        public int CatalogItemId { get; init; }
        public int MediaFileId { get; init; }
        public DateTime LastPlayedUtc { get; init; }
        public double TotalWatchedSeconds { get; init; }
        public bool IsWatched { get; init; }
        public string Status { get; init; } = "";
    }
    private sealed class HistoryRecord
    {
        public string CatalogType { get; init; } = "";
        public int CatalogItemId { get; init; }
        public DateTime WatchedAtUtc { get; init; }
    }
}
