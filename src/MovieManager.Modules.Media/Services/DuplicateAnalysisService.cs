using System;
using System.Collections.Generic;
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
/// Read-only duplicate and storage optimization analysis. It never deletes, moves,
/// renames or rewrites media files.
/// </summary>
public sealed class DuplicateAnalysisService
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

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    private sealed record CatalogEntry(
        string Kind, int FileId, int MediaId, string Label, string Path,
        string? Resolution, string? Codec, bool IsPreferred);

    public sealed class DuplicateHashCacheEntry
    {
        public DuplicateHashCacheEntry() { }
        public long Size { get; set; }
        public DateTime LastWriteUtc { get; set; }
        public string? Hash { get; set; }
    }

    private sealed class ScannedFile
    {
        public string Path { get; init; } = "";
        public string Kind { get; init; } = "";
        public long Size { get; init; }
        public DateTime LastWriteUtc { get; init; }
        public string? Hash { get; set; }
        public CatalogEntry? Catalog { get; init; }
        public string Status { get; set; } = "Ready";
    }

    public string CachePath => Path.Combine(DatabaseBootstrapper.DataDirectory,
        "Reports", "LibraryMonitoring", "duplicate-hash-cache.json");

    public async Task<DuplicateAnalysisReport> AnalyzeAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(ct);
        try
        {
            var roots = await LoadRootsAsync(ct);
            if (roots.Count == 0)
                throw new InvalidOperationException("No enabled library folders were found. Add or enable folders in Library Manager.");

            var catalog = await LoadCatalogAsync(ct);
            var catalogByPath = catalog.GroupBy(x => NormalizePath(x.Path),
                    StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
            var cached = await LoadCachedHashesAsync(ct);
            var scanned = new Dictionary<string, ScannedFile>(StringComparer.OrdinalIgnoreCase);
            var hashesReused = 0;
            var warnings = new List<string>();
            var errors = 0;

            foreach (var root in roots)
            {
                ct.ThrowIfCancellationRequested();
                if (!Directory.Exists(root.Path))
                {
                    errors++;
                    warnings.Add($"Library folder is unavailable: {root.DisplayName} ({root.Path})");
                    continue;
                }

                progress?.Report($"Inspecting {root.DisplayName}…");
                foreach (var path in EnumerateFiles(root.Path, ct, (directory, message) =>
                         {
                             errors++;
                             warnings.Add(message);
                         }))
                {
                    ct.ThrowIfCancellationRequested();
                    var extension = Path.GetExtension(path);
                    var kind = VideoExtensions.Contains(extension) ? "Video"
                        : SubtitleExtensions.Contains(extension) ? "Subtitle" : null;
                    if (kind is null) continue;

                    try
                    {
                        var info = new FileInfo(path);
                        if (!info.Exists) continue;
                        var normalized = NormalizePath(info.FullName);
                        catalogByPath.TryGetValue(normalized, out var entry);
                        var row = new ScannedFile
                        {
                            Path = info.FullName, Kind = kind, Size = info.Length,
                            LastWriteUtc = info.LastWriteTimeUtc, Catalog = entry
                        };

                        if (DateTime.UtcNow - info.LastWriteTimeUtc < TimeSpan.FromSeconds(90))
                        {
                            row.Status = "Changing";
                            warnings.Add($"Hash deferred because the file is still changing: {info.FullName}");
                        }
                        else if (cached.TryGetValue(normalized, out var cache) &&
                                 cache.Size == info.Length && cache.LastWriteUtc == info.LastWriteTimeUtc &&
                                 !string.IsNullOrWhiteSpace(cache.Hash))
                        {
                            row.Hash = cache.Hash;
                            hashesReused++;
                        }
                        else
                        {
                            progress?.Report($"Hashing {Path.GetFileName(path)}…");
                            row.Hash = await ComputeSha256Async(path, ct);
                        }

                        var finalInfo = new FileInfo(path);
                        finalInfo.Refresh();
                        if (!finalInfo.Exists || finalInfo.Length != info.Length ||
                            finalInfo.LastWriteTimeUtc != info.LastWriteTimeUtc)
                        {
                            row.Hash = null;
                            row.Status = "Changing";
                            warnings.Add($"File changed during duplicate analysis; hash was discarded: {info.FullName}");
                        }

                        scanned.TryAdd(normalized, row);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                               NotSupportedException or ArgumentException)
                    {
                        errors++;
                        warnings.Add($"Cannot inspect {path}: {ex.Message}");
                    }
                }
            }

            var files = scanned.Values.ToList();
            var groups = new List<DuplicateAnalysisGroup>();

            var exactVideoGroups = files.Where(x => x.Kind == "Video" && x.Hash is not null)
                .GroupBy(x => x.Hash!, StringComparer.OrdinalIgnoreCase)
                .Where(x => x.Count() > 1);
            foreach (var group in exactVideoGroups)
            {
                var candidates = group.Select(ToCandidate).ToList();
                var keep = ChooseBestCandidate(candidates);
                MarkKeep(candidates, keep, "Identical SHA-256 content. Keep one verified copy; other copies are byte-for-byte identical.");
                groups.Add(CreateGroup("Exact video duplicate", candidates,
                    "All files in this group have the same SHA-256 hash. This is an exact content match."));
            }

            var exactSubtitleGroups = files.Where(x => x.Kind == "Subtitle" && x.Hash is not null)
                .GroupBy(x => x.Hash!, StringComparer.OrdinalIgnoreCase)
                .Where(x => x.Count() > 1);
            foreach (var group in exactSubtitleGroups)
            {
                var candidates = group.Select(ToCandidate).ToList();
                var keep = ChooseBestCandidate(candidates);
                MarkKeep(candidates, keep, "Identical SHA-256 content. Keep one copy after checking all media links.");
                groups.Add(CreateGroup("Exact subtitle duplicate", candidates,
                    "All subtitle files in this group have the same SHA-256 hash."));
            }

            var alternateCatalogGroups = files.Where(x => x.Kind == "Video" && x.Catalog is not null && x.Hash is not null)
                .GroupBy(x => $"{x.Catalog!.Kind}:{x.Catalog.MediaId}", StringComparer.OrdinalIgnoreCase)
                .Where(x => x.Select(y => y.Hash).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1);
            foreach (var group in alternateCatalogGroups)
            {
                // Exact duplicate copies are accounted for in their own groups. Keep one
                // representative per distinct content hash here to avoid double-counting.
                var candidates = group.GroupBy(x => x.Hash!, StringComparer.OrdinalIgnoreCase)
                    .Select(contentGroup => ToCandidate(ChooseBestScannedFile(contentGroup.ToList())))
                    .ToList();
                var keep = ChooseBestCandidate(candidates);
                var title = group.First().Catalog!.Label;
                MarkKeep(candidates, keep,
                    "Suggested primary version based on preferred status, resolution and file size. Compare quality and audio before deciding.");
                groups.Add(new DuplicateAnalysisGroup
                {
                    GroupType = "Alternate versions", Title = $"{title} — alternate versions",
                    Confidence = "Catalog relationship", FileCount = candidates.Count,
                    TotalBytes = candidates.Sum(x => x.SizeBytes),
                    ReclaimableBytes = candidates.Where(x => !x.RecommendedToKeep).Sum(x => x.SizeBytes),
                    RecommendedKeepPath = keep.FilePath,
                    Recommendation = "These files belong to the same catalogued movie or episode but have different content. They are not exact duplicates. Review resolution, codec, HDR and audio before removing anything.",
                    Files = candidates
                });
            }

            var catalogPaths = catalogByPath.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var uncatalogued = files.Where(x => x.Kind == "Video" && !catalogPaths.Contains(NormalizePath(x.Path)))
                .Select(ToCandidate).ToList();

            var ordered = groups.OrderByDescending(x => x.ReclaimableBytes)
                .ThenBy(x => x.GroupType, StringComparer.Ordinal).ToList();
            var totalReclaimable = ordered.Sum(x => x.ReclaimableBytes);
            var exactVideoCount = ordered.Count(x => x.GroupType == "Exact video duplicate");
            var alternateCount = ordered.Count(x => x.GroupType == "Alternate versions");
            var subtitleCount = ordered.Count(x => x.GroupType == "Exact subtitle duplicate");

            var report = new DuplicateAnalysisReport
            {
                GeneratedUtc = DateTime.UtcNow,
                FilesInspected = files.Count,
                HashesReused = hashesReused,
                ExactVideoDuplicateGroups = exactVideoCount,
                AlternateVersionGroups = alternateCount,
                DuplicateSubtitleGroups = subtitleCount,
                UncataloguedFiles = uncatalogued.Count,
                ScanErrors = errors,
                TotalReclaimableBytes = totalReclaimable,
                Summary = $"{exactVideoCount} exact video duplicate group(s), {alternateCount} alternate-version group(s), {subtitleCount} duplicate subtitle group(s), and {uncatalogued.Count} uncatalogued video file(s).",
                Groups = ordered,
                Uncatalogued = uncatalogued,
                Warnings = warnings.Take(500).ToList()
            };

            await SaveHashCacheAsync(files, ct);
            progress?.Report($"Analysis complete: {files.Count:N0} files inspected, {ordered.Count:N0} groups found.");
            return report;
        }
        finally { _gate.Release(); }
    }

    public async Task<string> ExportPreviewAsync(DuplicateAnalysisReport report, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        var directory = Path.Combine(DatabaseBootstrapper.DataDirectory, "Reports", "DuplicateAnalysis");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"cleanup-preview-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json");
        var payload = new
        {
            report.GeneratedUtc,
            report.Summary,
            report.FilesInspected,
            report.TotalReclaimableBytes,
            report.Groups,
            report.Uncatalogued,
            report.Warnings,
            SafetyNotice = "Preview only. No media files were deleted, moved, renamed or modified."
        };
        await File.WriteAllTextAsync(path,
            JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }), ct);
        return path;
    }

    private static DuplicateAnalysisGroup CreateGroup(string type,
        List<DuplicateAnalysisCandidate> candidates, string recommendation)
    {
        var keep = candidates.First(x => x.RecommendedToKeep);
        return new DuplicateAnalysisGroup
        {
            GroupType = type, Title = $"{Path.GetFileNameWithoutExtension(keep.FilePath)} — {type}",
            Confidence = "Exact SHA-256", FileCount = candidates.Count,
            TotalBytes = candidates.Sum(x => x.SizeBytes),
            ReclaimableBytes = candidates.Where(x => !x.RecommendedToKeep).Sum(x => x.SizeBytes),
            RecommendedKeepPath = keep.FilePath, Recommendation = recommendation,
            Files = candidates
        };
    }

    private static DuplicateAnalysisCandidate ToCandidate(ScannedFile file) => new()
    {
        Kind = file.Kind, FilePath = file.Path, SizeBytes = file.Size, Sha256 = file.Hash,
        Resolution = file.Catalog?.Resolution, VideoCodec = file.Catalog?.Codec,
        IsCatalogued = file.Catalog is not null,
        IsPreferred = file.Catalog?.IsPreferred ?? false,
        MediaLabel = file.Catalog?.Label ?? Path.GetFileName(file.Path),
        Status = file.Status
    };

    private static ScannedFile ChooseBestScannedFile(IReadOnlyList<ScannedFile> candidates) =>
        candidates.OrderByDescending(x => x.Catalog?.IsPreferred ?? false)
            .ThenByDescending(x => ParseResolution(x.Catalog?.Resolution))
            .ThenByDescending(x => x.Size)
            .ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase).First();

    private static DuplicateAnalysisCandidate ChooseBestCandidate(
        IReadOnlyList<DuplicateAnalysisCandidate> candidates) =>
        candidates.OrderByDescending(x => x.IsPreferred)
            .ThenByDescending(x => ParseResolution(x.Resolution))
            .ThenByDescending(x => x.SizeBytes)
            .ThenBy(x => x.FilePath, StringComparer.OrdinalIgnoreCase).First();

    private static int ParseResolution(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        var digits = new string(value.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var result) ? result : 0;
    }

    private static void MarkKeep(List<DuplicateAnalysisCandidate> candidates,
        DuplicateAnalysisCandidate keep, string reason)
    {
        keep.RecommendedToKeep = true;
        keep.RecommendationReason = "Suggested copy to retain. " + reason;
        foreach (var item in candidates.Where(x => !ReferenceEquals(x, keep)))
            item.RecommendationReason = "Potential redundant copy. Confirm catalog references and backups before any manual cleanup.";
    }

    private static async Task<List<LibraryRoot>> LoadRootsAsync(CancellationToken ct)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.LibraryRoots.AsNoTracking().Where(x => x.IsEnabled)
            .OrderBy(x => x.DisplayName).ToListAsync(ct);
    }

    private static async Task<List<CatalogEntry>> LoadCatalogAsync(CancellationToken ct)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var result = new List<CatalogEntry>();

        var movies = await db.MovieFiles.AsNoTracking().Select(x => new
        {
            x.Id, x.MovieId, x.FilePath, x.Resolution, x.VideoCodec,
            Label = x.Movie == null ? $"Movie #{x.MovieId}" :
                (x.Movie.TitleLocalized ?? x.Movie.TitleOriginal ?? $"Movie #{x.MovieId}")
        }).ToListAsync(ct);
        result.AddRange(movies.Select(x => new CatalogEntry("Movie", x.Id, x.MovieId,
            x.Label, x.FilePath, x.Resolution, x.VideoCodec, false)));

        var episodes = await db.EpisodeFiles.AsNoTracking().Select(x => new
        {
            x.Id, x.EpisodeId, x.FilePath, x.Resolution, x.VideoCodec, x.IsPreferred,
            Label = x.Episode == null || x.Episode.Season == null || x.Episode.Season.TvSeries == null
                ? $"Episode #{x.EpisodeId}"
                : (x.Episode.Season.TvSeries.TitleLocalized ?? x.Episode.Season.TvSeries.TitleOriginal ??
                   $"Episode #{x.EpisodeId}")
        }).ToListAsync(ct);
        result.AddRange(episodes.Select(x => new CatalogEntry("Episode", x.Id, x.EpisodeId,
            x.Label, x.FilePath, x.Resolution, x.VideoCodec, x.IsPreferred)));

        var movieSubtitles = await db.SubtitleTracks.AsNoTracking()
            .Where(x => x.FilePath != null && x.FilePath != "")
            .Select(x => new { x.Id, x.MovieFileId, x.FilePath }).ToListAsync(ct);
        result.AddRange(movieSubtitles.Select(x => new CatalogEntry("Subtitle", x.Id, x.MovieFileId,
            $"Movie subtitle #{x.Id}", x.FilePath, null, null, false)));

        var episodeSubtitles = await db.EpisodeSubtitleTracks.AsNoTracking()
            .Where(x => x.IsExternal && x.FilePath != null && x.FilePath != "")
            .Select(x => new { x.Id, x.EpisodeFileId, x.FilePath }).ToListAsync(ct);
        result.AddRange(episodeSubtitles.Select(x => new CatalogEntry("Subtitle", x.Id, x.EpisodeFileId,
            $"Episode subtitle #{x.Id}", x.FilePath!, null, null, false)));

        return result.Where(x => !string.IsNullOrWhiteSpace(x.Path)).ToList();
    }

    private async Task<Dictionary<string, (long Size, DateTime LastWriteUtc, string? Hash)>> LoadCachedHashesAsync(CancellationToken ct)
    {
        if (!File.Exists(CachePath))
            return new Dictionary<string, (long, DateTime, string?)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var json = await File.ReadAllTextAsync(CachePath, ct);
            var state = JsonSerializer.Deserialize<Dictionary<string, DuplicateHashCacheEntry>>(json, JsonOptions);
            var result = new Dictionary<string, (long, DateTime, string?)>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in state ?? new Dictionary<string, DuplicateHashCacheEntry>())
                result[NormalizePath(item.Key)] = (item.Value.Size, item.Value.LastWriteUtc, item.Value.Hash);
            return result;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new Dictionary<string, (long, DateTime, string?)>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private async Task SaveHashCacheAsync(IReadOnlyList<ScannedFile> files, CancellationToken ct)
    {
        var cache = new Dictionary<string, DuplicateHashCacheEntry>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(CachePath))
        {
            try
            {
                var existing = await File.ReadAllTextAsync(CachePath, ct);
                cache = JsonSerializer.Deserialize<Dictionary<string, DuplicateHashCacheEntry>>(existing, JsonOptions)
                    ?? cache;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        }

        foreach (var file in files.Where(x => x.Hash is not null))
        {
            cache[NormalizePath(file.Path)] = new DuplicateHashCacheEntry
            {
                Size = file.Size, LastWriteUtc = file.LastWriteUtc, Hash = file.Hash
            };
        }

        cache = cache.OrderByDescending(x => x.Value.LastWriteUtc).Take(50000)
            .ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);

        var temp = CachePath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(cache, new JsonSerializerOptions { WriteIndented = true }), ct);
            File.Move(temp, CachePath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A failed optional cache write must not invalidate the duplicate analysis report.
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
    }

    private static IEnumerable<string> EnumerateFiles(string root, CancellationToken ct,
        Action<string, string> onError)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            string[] files;
            try { files = Directory.GetFiles(directory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                onError(directory, $"Cannot inspect {directory}: {ex.Message}");
                continue;
            }

            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                var ext = Path.GetExtension(file);
                if (VideoExtensions.Contains(ext) || SubtitleExtensions.Contains(ext))
                    yield return file;
            }

            string[] directories;
            try { directories = Directory.GetDirectories(directory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                onError(directory, $"Cannot inspect subfolders under {directory}: {ex.Message}");
                continue;
            }

            foreach (var child in directories)
            {
                try
                {
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                        pending.Push(child);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    onError(child, $"Cannot inspect folder {child}: {ex.Message}");
                }
            }
        }
    }

    private static string NormalizePath(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        { return path.Trim(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _gate.Dispose();
    }
}
