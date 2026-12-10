using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Read-only storage optimizer. Finds exact content duplicates, lower-ranked alternatives
/// for the same catalog item, and unregistered video files inside configured library roots.
/// It never deletes, moves, renames, or edits media/catalog data.
/// </summary>
public sealed class MediaOptimizerService
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".webm", ".ts", ".m2ts",
        ".mpg", ".mpeg", ".flv", ".ogv", ".3gp"
    };

    public async Task<MediaOptimizerReport> ScanAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var targets = new List<RegisteredMediaFile>();

        progress?.Report("Loading registered movie files...");
        targets.AddRange(await db.MovieFiles.AsNoTracking()
            .Select(x => new RegisteredMediaFile
            {
                Id = x.Id,
                GroupKey = $"Movie:{x.MovieId}",
                MediaKind = "Movie",
                Title = x.Movie!.TitleLocalized ?? x.Movie.TitleOriginal,
                FilePath = x.FilePath,
                SizeBytes = x.SizeBytes ?? 0,
                Resolution = x.Resolution ?? "",
                VideoCodec = x.VideoCodec ?? "",
                IsPreferred = false
            }).ToListAsync(ct));

        progress?.Report("Loading registered episode files...");
        targets.AddRange(await db.EpisodeFiles.AsNoTracking()
            .Select(x => new RegisteredMediaFile
            {
                Id = x.Id,
                GroupKey = $"Episode:{x.EpisodeId}",
                MediaKind = "Episode",
                Title = (x.Episode!.Season!.TvSeries!.TitleLocalized ??
                         x.Episode.Season.TvSeries.TitleOriginal) +
                        $" · S{x.Episode.Season.SeasonNumber:00}E{x.Episode.EpisodeNumber:00}" +
                        (string.IsNullOrWhiteSpace(x.Episode.Name) ? "" : $" · {x.Episode.Name}"),
                FilePath = x.FilePath,
                SizeBytes = x.SizeBytes ?? 0,
                Resolution = x.Resolution ?? "",
                VideoCodec = x.VideoCodec ?? "",
                IsPreferred = x.IsPreferred
            }).ToListAsync(ct));

        var rows = new List<MediaOptimizerRow>();
        var normalizedRegisteredPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hashGroups = new Dictionary<string, List<MediaOptimizerRow>>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < targets.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var target = targets[i];
            var normalizedPath = NormalizePath(target.FilePath);
            if (!string.IsNullOrWhiteSpace(normalizedPath))
                normalizedRegisteredPaths.Add(normalizedPath);

            progress?.Report($"Hashing registered files {i + 1}/{targets.Count}: {Path.GetFileName(target.FilePath)}");
            var row = new MediaOptimizerRow
            {
                Category = "Registered file",
                Recommendation = "Keep unless a reviewed duplicate or alternative is confirmed.",
                MediaKind = target.MediaKind,
                Title = target.Title,
                FilePath = target.FilePath,
                SizeBytes = target.SizeBytes,
                GroupKey = target.GroupKey
            };

            if (string.IsNullOrWhiteSpace(target.FilePath) || !File.Exists(target.FilePath))
            {
                row.Category = "Unavailable";
                row.Recommendation = "Repair or relink the missing path.";
                row.Details = "Registered file does not exist at the stored path.";
                rows.Add(row);
                continue;
            }

            try
            {
                var info = new FileInfo(target.FilePath);
                row.SizeBytes = info.Length;
                if (info.Length == 0)
                {
                    row.Category = "Empty file";
                    row.Recommendation = "Review the file before deciding whether to remove it.";
                    row.Details = "File exists but contains zero bytes.";
                    rows.Add(row);
                    continue;
                }

                row.Sha256 = await ComputeSha256Async(target.FilePath, ct);
                if (!hashGroups.TryGetValue(row.Sha256, out var group))
                    hashGroups[row.Sha256] = group = [];
                group.Add(row);
                row.Details = $"SHA-256: {row.Sha256}";
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       ArgumentException or NotSupportedException)
            {
                row.Category = "Unavailable";
                row.Recommendation = "Check file permissions or storage availability.";
                row.Details = ex.Message;
            }

            rows.Add(row);
        }

        // Exact byte-for-byte duplicates are grouped by SHA-256. The canonical entry is
        // chosen conservatively: a preferred episode file wins, then the shortest path.
        var duplicateGroupCount = 0;
        foreach (var group in hashGroups.Values.Where(x => x.Count > 1))
        {
            ct.ThrowIfCancellationRequested();
            duplicateGroupCount++;
            var canonical = group
                .OrderByDescending(x => targets.Any(t =>
                    t.GroupKey == x.GroupKey && t.FilePath == x.FilePath && t.IsPreferred))
                .ThenBy(x => x.FilePath.Length)
                .First();

            foreach (var duplicate in group.Where(x => !ReferenceEquals(x, canonical)))
            {
                duplicate.Category = "Exact duplicate";
                duplicate.Recommendation = "Review references before removing; no automatic deletion.";
                duplicate.PotentialSavingsBytes = duplicate.SizeBytes;
                duplicate.Details = $"Byte-identical to: {canonical.FilePath}. SHA-256: {duplicate.Sha256}";
            }

            canonical.Details = $"Keep candidate for duplicate group ({group.Count()} matching files). SHA-256: {canonical.Sha256}";
        }

        // Lower-ranked alternatives are reported separately from exact duplicates.
        // Savings are estimates only; they are not added to exact-duplicate savings.
        foreach (var group in rows.Where(x => x.Category == "Registered file")
                     .GroupBy(x => x.GroupKey, StringComparer.OrdinalIgnoreCase))
        {
            var members = group.ToList();
            if (members.Count < 2) continue;

            var ranked = members.OrderByDescending(x => QualityRank(
                    targets.First(t => t.GroupKey == x.GroupKey && t.FilePath == x.FilePath).Resolution,
                    targets.First(t => t.GroupKey == x.GroupKey && t.FilePath == x.FilePath).VideoCodec,
                    x.SizeBytes))
                .ToList();
            var best = ranked[0];
            foreach (var alternative in ranked.Skip(1))
            {
                alternative.Category = "Alternative version";
                alternative.Recommendation = "Optional space-saving candidate; compare quality and playback before removal.";
                alternative.PotentialSavingsBytes = alternative.SizeBytes;
                alternative.Details = $"Alternative for the same catalog item. Preferred candidate: {best.FilePath}. " +
                    "Estimated savings are independent of exact-duplicate savings.";
            }
        }

        progress?.Report("Checking configured library roots for unregistered video files...");
        var roots = await db.LibraryRoots.AsNoTracking()
            .Where(x => x.IsEnabled).Select(x => x.Path).ToListAsync(ct);

        var registeredLookup = normalizedRegisteredPaths;
        foreach (var rootPath in roots)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
                continue;

            progress?.Report($"Reviewing library root: {rootPath}");
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
            };

            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(rootPath, "*", options); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                rows.Add(new MediaOptimizerRow
                {
                    Category = "Root unavailable",
                    Recommendation = "Check the configured library root.",
                    FilePath = rootPath,
                    Details = ex.Message
                });
                continue;
            }

            foreach (var path in files)
            {
                ct.ThrowIfCancellationRequested();
                if (!VideoExtensions.Contains(Path.GetExtension(path))) continue;
                var normalized = NormalizePath(path);
                if (registeredLookup.Contains(normalized)) continue;

                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists) continue;
                    rows.Add(new MediaOptimizerRow
                    {
                        Category = "Unregistered file",
                        Recommendation = "Review and import if this file belongs in the library; it is not deleted.",
                        MediaKind = "Unknown",
                        Title = Path.GetFileNameWithoutExtension(path),
                        FilePath = path,
                        SizeBytes = info.Length,
                        Details = "Video file is inside an enabled library root but is not linked to a MovieFile or EpisodeFile record."
                    });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                           ArgumentException or NotSupportedException)
                {
                    rows.Add(new MediaOptimizerRow
                    {
                        Category = "Unavailable",
                        Recommendation = "Check file permissions or storage availability.",
                        FilePath = path,
                        Details = ex.Message
                    });
                }
            }
        }

        progress?.Report("Building grouped library intelligence...");
        var groupedFindings = new List<MediaOptimizerGroup>();

        foreach (var duplicateGroup in rows
                     .Where(x => x.Category == "Exact duplicate" || x.Details.StartsWith(
                         "Keep candidate for duplicate group", StringComparison.Ordinal))
                     .Where(x => !string.IsNullOrWhiteSpace(x.Sha256))
                     .GroupBy(x => x.Sha256, StringComparer.OrdinalIgnoreCase))
        {
            var members = duplicateGroup.ToList();
            if (members.Count < 2) continue;
            groupedFindings.Add(new MediaOptimizerGroup
            {
                GroupType = "Exact duplicate set",
                Title = members[0].Title,
                GroupId = duplicateGroup.Key,
                FileCount = members.Count,
                TotalBytes = members.Sum(x => x.SizeBytes),
                PotentialSavingsBytes = members.Where(x => x.Category == "Exact duplicate")
                    .Sum(x => x.SizeBytes),
                Summary = "Byte-identical files. Savings assume one copy remains; verify every catalog reference before manual cleanup.",
                FilePaths = members.Select(x => x.FilePath).ToList()
            });
        }

        foreach (var alternativeGroup in rows
                     .Where(x => x.Category == "Alternative version")
                     .Select(x => x.GroupKey)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var members = rows.Where(x => x.GroupKey == alternativeGroup &&
                x.Category is "Alternative version" or "Registered file").ToList();
            if (members.Count < 2) continue;
            var alternatives = members.Where(x => x.Category == "Alternative version").ToList();
            groupedFindings.Add(new MediaOptimizerGroup
            {
                GroupType = "Alternative versions",
                Title = members[0].Title,
                GroupId = alternativeGroup,
                FileCount = members.Count,
                TotalBytes = members.Sum(x => x.SizeBytes),
                PotentialSavingsBytes = alternatives.Sum(x => x.SizeBytes),
                Summary = "Includes the top-ranked candidate and lower-ranked alternatives. Savings are only a comparison estimate, not safe-to-delete space.",
                FilePaths = members.Select(x => x.FilePath).ToList()
            });
        }

        progress?.Report("Storage optimization audit complete.");
        return new MediaOptimizerReport
        {
            Rows = rows.OrderBy(x => CategoryOrder(x.Category))
                .ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.FilePath, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            DuplicateGroups = duplicateGroupCount,
            Groups = groupedFindings.OrderBy(x => x.GroupType, StringComparer.Ordinal)
                .ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase).ToList()
        };
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash);
    }

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        { return path.Trim(); }
    }

    private static int QualityRank(string? resolution, string? codec, long size)
    {
        var score = 0;
        if (!string.IsNullOrWhiteSpace(resolution))
        {
            var normalized = resolution.Trim().ToLowerInvariant().Replace(" ", "");
            var heightText = normalized;
            var separator = normalized.IndexOfAny(['x', '×']);
            if (separator >= 0 && separator < normalized.Length - 1)
                heightText = normalized[(separator + 1)..];

            var digits = new string(heightText.TakeWhile(char.IsDigit).ToArray());
            if (int.TryParse(digits, out var height))
                score += height >= 2160 ? 400 : height >= 1440 ? 300 :
                    height >= 1080 ? 200 : height >= 720 ? 100 : 0;
        }

        if (codec?.Contains("av1", StringComparison.OrdinalIgnoreCase) == true ||
            codec?.Contains("hevc", StringComparison.OrdinalIgnoreCase) == true ||
            codec?.Contains("h265", StringComparison.OrdinalIgnoreCase) == true)
            score += 30;
        else if (codec?.Contains("h264", StringComparison.OrdinalIgnoreCase) == true)
            score += 20;

        // File size is only a weak tie-breaker, not a quality guarantee.
        score += (int)Math.Min(20, size / (1024L * 1024 * 1024));
        return score;
    }

    private static int CategoryOrder(string category) => category switch
    {
        "Exact duplicate" => 0,
        "Alternative version" => 1,
        "Unregistered file" => 2,
        "Empty file" => 3,
        "Unavailable" => 4,
        "Root unavailable" => 5,
        _ => 6
    };

    private sealed class RegisteredMediaFile
    {
        public int Id { get; init; }
        public string GroupKey { get; init; } = "";
        public string MediaKind { get; init; } = "";
        public string Title { get; init; } = "";
        public string FilePath { get; init; } = "";
        public long SizeBytes { get; init; }
        public string Resolution { get; init; } = "";
        public string VideoCodec { get; init; } = "";
        public bool IsPreferred { get; init; }
    }
}
