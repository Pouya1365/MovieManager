using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Preview-first organizer for registered movies and episodes. Video and linked external
/// subtitle files are copied and hash-verified before catalog paths are changed.
/// </summary>
public sealed class MediaOrganizationService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string HistoryPath => Path.Combine(DatabaseBootstrapper.DataDirectory,
        "Reports", "MediaOrganization", "organization-history.json");

    public async Task<MediaOrganizationReport> ScanAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var items = new List<MediaOrganizationItem>();

        var movies = await db.MovieFiles.AsNoTracking()
            .Select(x => new
            {
                x.Id, x.FilePath, Size = x.SizeBytes ?? 0,
                Title = x.Movie!.TitleLocalized ?? x.Movie.TitleOriginal,
                Year = x.Movie.ReleaseYear
            }).ToListAsync(ct);

        foreach (var movie in movies)
        {
            var subtitles = await db.SubtitleTracks.AsNoTracking()
                .Where(x => x.MovieFileId == movie.Id && x.FilePath != null && x.FilePath != "")
                .Select(x => x.FilePath!).ToListAsync(ct);
            items.Add(new MediaOrganizationItem
            {
                MediaKind = "Movie", FileId = movie.Id, Title = movie.Title,
                Year = movie.Year, SourcePath = movie.FilePath, SizeBytes = movie.Size,
                SubtitleCount = subtitles.Count,
                Status = File.Exists(movie.FilePath) ? "Ready" : "Missing"
            });
        }

        var episodes = await db.EpisodeFiles.AsNoTracking()
            .Select(x => new
            {
                x.Id, x.FilePath, Size = x.SizeBytes ?? 0,
                SeriesTitle = x.Episode!.Season!.TvSeries!.TitleLocalized ??
                              x.Episode.Season.TvSeries.TitleOriginal,
                Year = x.Episode.Season.TvSeries.ReleaseYear,
                Season = x.Episode.Season.SeasonNumber,
                Episode = x.Episode.EpisodeNumber,
                EpisodeName = x.Episode.Name ?? ""
            }).ToListAsync(ct);

        foreach (var episode in episodes)
        {
            var subtitles = await db.EpisodeSubtitleTracks.AsNoTracking()
                .Where(x => x.EpisodeFileId == episode.Id && x.IsExternal &&
                            x.FilePath != null && x.FilePath != "")
                .Select(x => x.FilePath!).ToListAsync(ct);
            items.Add(new MediaOrganizationItem
            {
                MediaKind = "Episode", FileId = episode.Id, Title = episode.SeriesTitle,
                Year = episode.Year, SeasonNumber = episode.Season, EpisodeNumber = episode.Episode,
                EpisodeName = episode.EpisodeName, SourcePath = episode.FilePath,
                SizeBytes = episode.Size, SubtitleCount = subtitles.Count,
                Status = File.Exists(episode.FilePath) ? "Ready" : "Missing"
            });
        }

        return new MediaOrganizationReport
        {
            Items = items.OrderBy(x => x.MediaKind, StringComparer.Ordinal)
                .ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.SeasonNumber).ThenBy(x => x.EpisodeNumber).ToList()
        };
    }

    public async Task<MediaOrganizationPlan> CreatePlanAsync(
        MediaOrganizationItem item, string destinationRoot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!Path.IsPathFullyQualified(destinationRoot))
            throw new ArgumentException("Choose an absolute destination root.", nameof(destinationRoot));
        if (!File.Exists(item.SourcePath))
            throw new FileNotFoundException("Source media file is missing.", item.SourcePath);

        var root = Path.GetFullPath(destinationRoot);
        var source = Path.GetFullPath(item.SourcePath);
        var extension = Path.GetExtension(source);
        var safeTitle = Sanitize(item.Title);
        string folder;
        string baseName;

        if (item.MediaKind == "Movie")
        {
            var displayName = item.Year.HasValue ? $"{safeTitle} ({item.Year})" : safeTitle;
            folder = Path.Combine(root, "Movies", displayName);
            baseName = displayName;
        }
        else if (item.MediaKind == "Episode" && item.SeasonNumber.HasValue && item.EpisodeNumber.HasValue)
        {
            var seriesFolder = item.Year.HasValue ? $"{safeTitle} ({item.Year})" : safeTitle;
            folder = Path.Combine(root, "TV Shows", seriesFolder, $"Season {item.SeasonNumber.Value:00}");
            baseName = $"{safeTitle} - S{item.SeasonNumber.Value:00}E{item.EpisodeNumber.Value:00}";
            if (!string.IsNullOrWhiteSpace(item.EpisodeName))
                baseName += $" - {Sanitize(item.EpisodeName)}";
        }
        else throw new InvalidOperationException("Unsupported or incomplete catalog item.");

        var videoDestination = Path.Combine(folder, baseName + extension);
        var plan = new MediaOrganizationPlan
        {
            MediaKind = item.MediaKind, FileId = item.FileId, Title = item.Title,
            SourcePath = source, DestinationPath = videoDestination,
            SizeBytes = new FileInfo(source).Length
        };
        plan.Files.Add(new MediaOrganizationFile
        {
            Kind = "Video", OriginalPath = source, DestinationPath = videoDestination,
            SizeBytes = new FileInfo(source).Length
        });

        await using var db = DatabaseBootstrapper.CreateContext();
        if (item.MediaKind == "Movie")
        {
            var tracks = await db.SubtitleTracks.AsNoTracking()
                .Where(x => x.MovieFileId == item.FileId && x.FilePath != null && x.FilePath != "")
                .Select(x => new { Path = x.FilePath!, x.LanguageCode, x.IsForced, x.Id })
                .ToListAsync(ct);
            AddSubtitlePlans(plan, tracks.Select(x => (x.Path, x.LanguageCode, x.IsForced, x.Id)), folder, baseName);
        }
        else
        {
            var tracks = await db.EpisodeSubtitleTracks.AsNoTracking()
                .Where(x => x.EpisodeFileId == item.FileId && x.IsExternal &&
                            x.FilePath != null && x.FilePath != "")
                .Select(x => new { Path = x.FilePath!, x.LanguageCode, x.IsForced, x.Id })
                .ToListAsync(ct);
            AddSubtitlePlans(plan, tracks.Select(x => (x.Path, x.LanguageCode, x.IsForced, x.Id)), folder, baseName);
        }

        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in plan.Files)
        {
            if (!File.Exists(file.OriginalPath))
                throw new FileNotFoundException($"Linked {file.Kind} file is missing.", file.OriginalPath);
            if (File.Exists(file.DestinationPath) || !destinations.Add(file.DestinationPath))
                throw new IOException($"Destination already exists or collides: {file.DestinationPath}");
            if (PathsEqual(file.OriginalPath, file.DestinationPath))
                throw new InvalidOperationException("This file already follows the proposed naming convention.");
            file.SizeBytes = new FileInfo(file.OriginalPath).Length;
        }

        return plan;
    }

    public async Task<MediaOrganizationHistoryEntry> ApplyAsync(
        MediaOrganizationPlan plan, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            ValidatePlan(plan);
            await ValidateCatalogPathsAsync(plan, reverse: false, ct);
            foreach (var file in plan.Files)
            {
                if (!File.Exists(file.OriginalPath)) throw new FileNotFoundException("Source disappeared.", file.OriginalPath);
                if (new FileInfo(file.OriginalPath).Length != file.SizeBytes)
                    throw new IOException($"Source size changed after preview: {file.OriginalPath}. Rebuild the plan.");
                if (File.Exists(file.DestinationPath)) throw new IOException("Destination appeared after preview; no overwrite was performed.");
            }

            var entry = new MediaOrganizationHistoryEntry
            {
                OperationId = plan.OperationId, MediaKind = plan.MediaKind, FileId = plan.FileId,
                Title = plan.Title, SourcePath = plan.SourcePath, Status = "Preparing",
                Files = plan.Files.Select(CloneFile).ToList()
            };
            var history = (await ReadHistoryCoreAsync(ct)).ToList();
            history.Add(entry);
            await SaveHistoryCoreAsync(history, ct);

            var staged = new List<(MediaOrganizationFile File, string Temp, string Hash)>();
            var catalogUpdated = false;
            try
            {
                foreach (var file in plan.Files)
                {
                    ct.ThrowIfCancellationRequested();
                    var hash = await ComputeSha256Async(file.OriginalPath, ct);
                    var temp = file.DestinationPath + "." + plan.OperationId + ".partial";
                    Directory.CreateDirectory(Path.GetDirectoryName(file.DestinationPath)!);
                    await CopyAsync(file.OriginalPath, temp, ct);
                    var copiedHash = await ComputeSha256Async(temp, ct);
                    if (!string.Equals(hash, copiedHash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException($"SHA-256 verification failed: {file.OriginalPath}");
                    var sourceAfterCopyHash = await ComputeSha256Async(file.OriginalPath, ct);
                    if (!string.Equals(hash, sourceAfterCopyHash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException($"Source changed while it was being organized: {file.OriginalPath}");
                    staged.Add((file, temp, hash));
                    progress?.Report($"Verified {file.Kind}: {Path.GetFileName(file.OriginalPath)}");
                }

                foreach (var item in staged)
                    File.Move(item.Temp, item.File.DestinationPath);

                await UpdateCatalogPathsAsync(plan, reverse: false, ct);
                catalogUpdated = true;
                foreach (var item in staged)
                {
                    var journalFile = entry.Files.First(x =>
                        PathsEqual(x.OriginalPath, item.File.OriginalPath));
                    journalFile.Sha256 = item.Hash;
                }
                entry.Status = "Completed";
                entry.CompletedUtc = DateTime.UtcNow;
                foreach (var item in staged) item.File.Sha256 = item.Hash;
                await SaveHistoryCoreAsync(history, ct);

                var cleanupErrors = new List<string>();
                foreach (var item in staged)
                {
                    try
                    {
                        var currentSourceHash = await ComputeSha256Async(item.File.OriginalPath, CancellationToken.None);
                        if (!string.Equals(currentSourceHash, item.Hash, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("Source changed after verification; original copy was preserved.");
                        File.Delete(item.File.OriginalPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { cleanupErrors.Add($"{item.File.OriginalPath}: {ex.Message}"); }
                }
                if (cleanupErrors.Count > 0)
                {
                    entry.Status = "NeedsReview";
                    entry.Error = "Catalog points to verified destinations, but old source cleanup failed: " +
                                  string.Join(" | ", cleanupErrors);
                    await SaveHistoryCoreAsync(history, CancellationToken.None);
                }
                progress?.Report(entry.Status == "Completed"
                    ? "Organization completed; catalog paths updated and source files cleaned up."
                    : "Organization needs review; verified destination and original copies were preserved where possible.");
                return entry;
            }
            catch (Exception ex)
            {
                // Before the catalog update commits, originals remain authoritative.
                if (!catalogUpdated)
                {
                    try
                    {
                        foreach (var item in staged)
                        {
                            if (File.Exists(item.Temp)) File.Delete(item.Temp);
                            if (File.Exists(item.File.DestinationPath)) File.Delete(item.File.DestinationPath);
                        }
                    }
                    catch { /* Preserve journal state for manual recovery. */ }
                }
                entry.Status = catalogUpdated ? "NeedsReview" : "Failed";
                entry.Error = catalogUpdated
                    ? "Catalog paths were updated and verified destination files were preserved. Review source cleanup and history before retrying. " + ex.Message
                    : ex.Message;
                entry.CompletedUtc = DateTime.UtcNow;
                await SaveHistoryCoreAsync(history, CancellationToken.None);
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<MediaOrganizationHistoryEntry> RollbackAsync(
        string operationId, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var history = (await ReadHistoryCoreAsync(ct)).ToList();
            var entry = history.FirstOrDefault(x => x.OperationId == operationId)
                ?? throw new InvalidOperationException("Organization history entry was not found.");
            if (entry.Status != "Completed" && entry.Status != "NeedsReview")
                throw new InvalidOperationException("Only completed or needs-review operations can be rolled back.");
            foreach (var file in entry.Files)
            {
                if (!File.Exists(file.DestinationPath))
                    throw new FileNotFoundException("Organized destination is missing.", file.DestinationPath);
                if (File.Exists(file.OriginalPath))
                    throw new IOException("Original path is occupied. Rollback will not overwrite it.");
                var hash = await ComputeSha256Async(file.DestinationPath, ct);
                if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Organized file no longer matches its journal hash.");
            }

            var plan = new MediaOrganizationPlan
            {
                OperationId = entry.OperationId,
                MediaKind = entry.MediaKind,
                FileId = entry.FileId,
                Title = entry.Title,
                SourcePath = entry.Files.First(x => x.Kind == "Video").DestinationPath,
                DestinationPath = entry.Files[0].OriginalPath,
                Files = entry.Files.Select(file => new MediaOrganizationFile
                {
                    Kind = file.Kind,
                    OriginalPath = file.DestinationPath,
                    DestinationPath = file.OriginalPath,
                    Sha256 = file.Sha256,
                    SizeBytes = file.SizeBytes
                }).ToList()
            };

            await ValidateCatalogPathsAsync(plan, reverse: true, ct);
            var staged = new List<(MediaOrganizationFile File, string Temp)>();
            foreach (var file in plan.Files)
            {
                var temp = file.DestinationPath + "." + operationId + ".rollback";
                Directory.CreateDirectory(Path.GetDirectoryName(file.DestinationPath)!);
                await CopyAsync(file.OriginalPath, temp, ct);
                var hash = await ComputeSha256Async(temp, ct);
                if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Rollback staging verification failed.");
                staged.Add((file, temp));
            }

            foreach (var item in staged) File.Move(item.Temp, item.File.DestinationPath);
            await UpdateCatalogPathsAsync(plan, reverse: true, ct);
            foreach (var item in staged)
            {
                try
                {
                    var currentOrganizedHash = await ComputeSha256Async(item.File.OriginalPath, CancellationToken.None);
                    if (!string.Equals(currentOrganizedHash, item.File.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Organized copy changed after rollback verification; it was preserved.");
                    File.Delete(item.File.OriginalPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    entry.Status = "NeedsReview";
                    entry.Error = "Rollback catalog path restored, but organized copy cleanup failed: " + ex.Message;
                    await SaveHistoryCoreAsync(history, CancellationToken.None);
                    return entry;
                }
            }

            entry.Status = "RolledBack";
            entry.CompletedUtc = DateTime.UtcNow;
            entry.Error = null;
            await SaveHistoryCoreAsync(history, ct);
            progress?.Report("Organization rolled back and original paths restored.");
            return entry;
        }
        finally { _gate.Release(); }
    }

    public Task<IReadOnlyList<MediaOrganizationHistoryEntry>> LoadHistoryAsync(CancellationToken ct = default) =>
        LoadHistoryCoreAsync(ct);

    private async Task<IReadOnlyList<MediaOrganizationHistoryEntry>> LoadHistoryCoreAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await ReadHistoryCoreAsync(ct); }
        finally { _gate.Release(); }
    }

    private async Task<List<MediaOrganizationHistoryEntry>> ReadHistoryCoreAsync(CancellationToken ct)
    {
        if (!File.Exists(HistoryPath)) return [];
        try
        {
            var json = await File.ReadAllTextAsync(HistoryPath, ct);
            return JsonSerializer.Deserialize<List<MediaOrganizationHistoryEntry>>(json) ?? [];
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Organization history is invalid. Preserve it before repair.", ex);
        }
    }

    private async Task SaveHistoryCoreAsync(List<MediaOrganizationHistoryEntry> history, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath)!);
        var temp = HistoryPath + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(history, JsonOptions), ct);
        File.Move(temp, HistoryPath, true);
    }

    private static async Task ValidateCatalogPathsAsync(MediaOrganizationPlan plan, bool reverse, CancellationToken ct)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        if (plan.MediaKind == "Movie")
        {
            var row = await db.MovieFiles.SingleOrDefaultAsync(x => x.Id == plan.FileId, ct)
                ?? throw new InvalidOperationException("Movie file record no longer exists.");
            var expected = plan.SourcePath;
            if (!PathsEqual(row.FilePath, expected))
                throw new InvalidOperationException("Movie catalog path changed after preview.");
        }
        else
        {
            var row = await db.EpisodeFiles.SingleOrDefaultAsync(x => x.Id == plan.FileId, ct)
                ?? throw new InvalidOperationException("Episode file record no longer exists.");
            var expected = plan.SourcePath;
            if (!PathsEqual(row.FilePath, expected))
                throw new InvalidOperationException("Episode catalog path changed after preview.");
        }

        var plannedSubtitlePaths = plan.Files.Where(x => x.Kind == "Subtitle")
            .Select(x => Path.GetFullPath(x.OriginalPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (plan.MediaKind == "Movie")
        {
            var currentSubtitlePaths = await db.SubtitleTracks.AsNoTracking()
                .Where(x => x.MovieFileId == plan.FileId && x.FilePath != null && x.FilePath != "")
                .Select(x => x.FilePath!).ToListAsync(ct);
            if (currentSubtitlePaths.Any(path => !plannedSubtitlePaths.Contains(Path.GetFullPath(path))))
                throw new InvalidOperationException("Linked movie subtitle paths changed after preview. Rebuild the plan.");
        }
        else
        {
            var currentSubtitlePaths = await db.EpisodeSubtitleTracks.AsNoTracking()
                .Where(x => x.EpisodeFileId == plan.FileId && x.IsExternal &&
                            x.FilePath != null && x.FilePath != "")
                .Select(x => x.FilePath!).ToListAsync(ct);
            if (currentSubtitlePaths.Any(path => !plannedSubtitlePaths.Contains(Path.GetFullPath(path))))
                throw new InvalidOperationException("Linked episode subtitle paths changed after preview. Rebuild the plan.");
        }

        var otherReferences = new List<string>();
        otherReferences.AddRange(await db.MovieFiles.AsNoTracking()
            .Where(x => (plan.MediaKind != "Movie" || x.Id != plan.FileId) && x.FilePath != "")
            .Select(x => x.FilePath).ToListAsync(ct));
        otherReferences.AddRange(await db.EpisodeFiles.AsNoTracking()
            .Where(x => (plan.MediaKind != "Episode" || x.Id != plan.FileId) && x.FilePath != "")
            .Select(x => x.FilePath).ToListAsync(ct));
        otherReferences.AddRange(await db.SubtitleTracks.AsNoTracking()
            .Where(x => plan.MediaKind != "Movie" || x.MovieFileId != plan.FileId)
            .Where(x => x.FilePath != null && x.FilePath != "")
            .Select(x => x.FilePath!).ToListAsync(ct));
        otherReferences.AddRange(await db.EpisodeSubtitleTracks.AsNoTracking()
            .Where(x => plan.MediaKind != "Episode" || x.EpisodeFileId != plan.FileId)
            .Where(x => x.FilePath != null && x.FilePath != "")
            .Select(x => x.FilePath!).ToListAsync(ct));

        foreach (var file in plan.Files)
        {
            if (otherReferences.Any(path => PathsEqual(path, file.OriginalPath)))
                throw new InvalidOperationException(
                    $"The file is also referenced by another catalog item and cannot be moved safely: {file.OriginalPath}");
        }
    }

    private static async Task UpdateCatalogPathsAsync(MediaOrganizationPlan plan, bool reverse, CancellationToken ct)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var from = plan.SourcePath;
        var to = plan.DestinationPath;
        if (plan.MediaKind == "Movie")
        {
            var row = await db.MovieFiles.SingleOrDefaultAsync(x => x.Id == plan.FileId, ct)
                ?? throw new InvalidOperationException("Movie file record no longer exists.");
            if (!PathsEqual(row.FilePath, from)) throw new InvalidOperationException("Movie path changed during organization.");
            row.FilePath = to;
            row.SizeBytes = new FileInfo(to).Length;
            foreach (var file in plan.Files.Where(x => x.Kind == "Subtitle"))
            {
                var tracks = await db.SubtitleTracks
                    .Where(x => x.MovieFileId == plan.FileId).ToListAsync(ct);
                foreach (var track in tracks)
                    if (!string.IsNullOrWhiteSpace(track.FilePath) && PathsEqual(track.FilePath, file.OriginalPath))
                        track.FilePath = file.DestinationPath;
            }
        }
        else
        {
            var row = await db.EpisodeFiles.SingleOrDefaultAsync(x => x.Id == plan.FileId, ct)
                ?? throw new InvalidOperationException("Episode file record no longer exists.");
            if (!PathsEqual(row.FilePath, from)) throw new InvalidOperationException("Episode path changed during organization.");
            row.FilePath = to;
            row.SizeBytes = new FileInfo(to).Length;
            foreach (var file in plan.Files.Where(x => x.Kind == "Subtitle"))
            {
                var tracks = await db.EpisodeSubtitleTracks
                    .Where(x => x.EpisodeFileId == plan.FileId).ToListAsync(ct);
                foreach (var track in tracks)
                    if (!string.IsNullOrWhiteSpace(track.FilePath) && PathsEqual(track.FilePath, file.OriginalPath))
                        track.FilePath = file.DestinationPath;
            }
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static void AddSubtitlePlans(
        MediaOrganizationPlan plan,
        IEnumerable<(string Path, string LanguageCode, bool IsForced, int Id)> tracks,
        string folder, string baseName)
    {
        var index = 0;
        foreach (var track in tracks.GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase).Select(x => x.First()))
        {
            if (!File.Exists(track.Path))
                throw new FileNotFoundException("A linked external subtitle file is missing.", track.Path);
            var language = Sanitize(string.IsNullOrWhiteSpace(track.LanguageCode) ? "und" : track.LanguageCode);
            var forced = track.IsForced ? ".forced" : "";
            var suffix = index++ == 0 ? "" : $".{track.Id}";
            var destination = Path.Combine(folder, $"{baseName}.{language}{forced}{suffix}{Path.GetExtension(track.Path)}");
            plan.Files.Add(new MediaOrganizationFile
            {
                Kind = "Subtitle", OriginalPath = Path.GetFullPath(track.Path),
                DestinationPath = destination, SizeBytes = new FileInfo(track.Path).Length
            });
        }
    }

    private static void ValidatePlan(MediaOrganizationPlan plan)
    {
        if (plan.Files.Count == 0 || plan.Files.Any(x =>
            string.IsNullOrWhiteSpace(x.OriginalPath) || string.IsNullOrWhiteSpace(x.DestinationPath)))
            throw new ArgumentException("Organization plan is incomplete.");
        if (plan.Files.Select(x => x.DestinationPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != plan.Files.Count)
            throw new InvalidOperationException("Organization plan contains colliding destinations.");
    }

    private static MediaOrganizationFile CloneFile(MediaOrganizationFile file) => new()
    {
        Kind = file.Kind, OriginalPath = file.OriginalPath, DestinationPath = file.DestinationPath,
        Sha256 = file.Sha256, SizeBytes = file.SizeBytes
    };

    private static async Task CopyAsync(string source, string destination, CancellationToken ct)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await input.CopyToAsync(output, 1024 * 1024, ct);
        await output.FlushAsync(ct);
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
    }

    private static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var result = new string((value ?? "").Select(ch => invalid.Contains(ch) ? ' ' : ch).ToArray());
        return string.Join(" ", result.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.');
    }

    private static bool IsWithin(string path, string root)
    {
        var normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullPath = Path.GetFullPath(path);
        return fullPath.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fullPath, normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static bool PathsEqual(string left, string right)
    {
        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }
}

