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
/// Copy-verify-switch-delete migration engine. It never overwrites a destination file.
/// Every completed operation is journaled so a verified reverse migration can be requested.
/// </summary>
public sealed class MediaMigrationService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public string HistoryPath => Path.Combine(DatabaseBootstrapper.DataDirectory,
        "Reports", "StorageMigration", "migration-history.json");

    public async Task<IReadOnlyList<MediaMigrationCandidate>> GetCandidatesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var result = new List<MediaMigrationCandidate>();
        result.AddRange(await db.MovieFiles.AsNoTracking().Select(x => new MediaMigrationCandidate
        {
            MediaKind = "Movie", FileId = x.Id,
            Title = x.Movie!.TitleLocalized ?? x.Movie.TitleOriginal,
            SourcePath = x.FilePath, SizeBytes = x.SizeBytes ?? 0
        }).ToListAsync(ct));
        result.AddRange(await db.EpisodeFiles.AsNoTracking().Select(x => new MediaMigrationCandidate
        {
            MediaKind = "Episode", FileId = x.Id,
            Title = (x.Episode!.Season!.TvSeries!.TitleLocalized ??
                     x.Episode.Season.TvSeries.TitleOriginal) +
                    $" · S{x.Episode.Season.SeasonNumber:00}E{x.Episode.EpisodeNumber:00}",
            SourcePath = x.FilePath, SizeBytes = x.SizeBytes ?? 0
        }).ToListAsync(ct));
        return result.OrderBy(x => x.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<MediaMigrationPlan> CreatePlanAsync(
        MediaMigrationCandidate candidate, string destinationRoot, CancellationToken ct = default)
    {
        if (!File.Exists(candidate.SourcePath))
            throw new FileNotFoundException("Source media file is missing.", candidate.SourcePath);
        if (!Path.IsPathFullyQualified(destinationRoot))
            throw new ArgumentException("Destination root must be an absolute path.", nameof(destinationRoot));

        var root = Path.GetFullPath(destinationRoot);
        var source = Path.GetFullPath(candidate.SourcePath);
        if (IsSameOrChildPath(source, root))
            throw new InvalidOperationException("Destination root cannot be the source file or one of its parent/child paths.");
        var destinationDirectory = Path.Combine(root, candidate.MediaKind,
            SanitizeSegment(candidate.Title));
        var destination = Path.Combine(destinationDirectory, Path.GetFileName(source));
        if (File.Exists(destination))
            throw new IOException("Destination already exists. The migration engine never overwrites files.");
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Source and destination are identical.");

        var info = new FileInfo(source);
        var hash = await ComputeSha256Async(source, ct);
        return new MediaMigrationPlan
        {
            MediaKind = candidate.MediaKind,
            FileId = candidate.FileId,
            Title = candidate.Title,
            SourcePath = source,
            DestinationPath = destination,
            SizeBytes = info.Length,
            SourceSha256 = hash
        };
    }

    public async Task<MediaMigrationHistoryEntry> ExecuteAsync(
        MediaMigrationPlan plan, IProgress<string>? progress = null, CancellationToken ct = default,
        long maxBytesPerSecond = 0)
    {
        ValidatePlan(plan);
        if (!File.Exists(plan.SourcePath))
            throw new FileNotFoundException("Source file disappeared before migration.", plan.SourcePath);
        if (File.Exists(plan.DestinationPath))
            throw new IOException("Destination appeared after preview. No overwrite was performed.");

        var currentHash = await ComputeSha256Async(plan.SourcePath, ct);
        if (!string.Equals(currentHash, plan.SourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Source changed after preview. Build a new migration plan.");

        var directory = Path.GetDirectoryName(plan.DestinationPath)!;
        Directory.CreateDirectory(directory);
        var partial = plan.DestinationPath + "." + plan.OperationId + ".partial";
        var entry = ToHistory(plan);
        entry.Status = "Copying";
        await AppendHistoryAsync(entry, ct);
        var catalogSwitched = false;
        var sourceDeleted = false;

        try
        {
            progress?.Report("Copying source to destination…");
            await CopyFileAsync(plan.SourcePath, partial, ct, maxBytesPerSecond);
            progress?.Report("Verifying destination SHA-256…");
            var destinationHash = await ComputeSha256Async(partial, ct);
            if (!string.Equals(destinationHash, plan.SourceSha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Destination verification failed. Source has not been changed.");

            File.Move(partial, plan.DestinationPath);
            progress?.Report("Updating catalog path in a database transaction…");
            await UpdateCatalogPathAsync(plan.MediaKind, plan.FileId,
                plan.SourcePath, plan.DestinationPath, ct);
            catalogSwitched = true;

            // Source deletion happens only after verified copy and committed catalog update.
            progress?.Report("Removing original source after verified catalog switch…");
            File.Delete(plan.SourcePath);
            sourceDeleted = true;
            entry.Status = "Completed";
            entry.CompletedUtc = DateTime.UtcNow;
            await ReplaceHistoryAsync(entry, ct);
            return entry;
        }
        catch (Exception ex)
        {
            var restored = !catalogSwitched;
            if (sourceDeleted)
            {
                // The source is already gone. Keep the verified destination and catalog pointer intact.
                restored = false;
            }
            else if (catalogSwitched)
            {
                try
                {
                    await UpdateCatalogPathAsync(plan.MediaKind, plan.FileId,
                        plan.DestinationPath, plan.SourcePath, CancellationToken.None);
                    restored = true;
                    if (File.Exists(plan.DestinationPath)) File.Delete(plan.DestinationPath);
                }
                catch { restored = false; }
            }

            entry.Status = restored ? "Failed" : "NeedsReview";
            entry.Error = restored
                ? ex.Message
                : ex.Message + " Catalog/file state could not be fully restored; both paths may need manual review.";
            entry.CompletedUtc = DateTime.UtcNow;
            try { if (File.Exists(partial)) File.Delete(partial); } catch (IOException) { }
            await ReplaceHistoryAsync(entry, CancellationToken.None);
            throw;
        }
    }

    public async Task<MediaMigrationHistoryEntry> RollbackAsync(
        string operationId, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var history = await LoadHistoryAsync(ct);
        var entry = history.FirstOrDefault(x => x.OperationId == operationId);
        if (entry is null) throw new InvalidOperationException("Migration history entry was not found.");
        if (entry.Status != "Completed")
            throw new InvalidOperationException("Only completed migrations can be rolled back automatically.");
        if (!File.Exists(entry.DestinationPath))
            throw new FileNotFoundException("Migrated destination is missing; rollback cannot continue.", entry.DestinationPath);
        if (File.Exists(entry.SourcePath))
            throw new IOException("Original source path is occupied. Rollback will not overwrite it.");

        var destinationHash = await ComputeSha256Async(entry.DestinationPath, ct);
        if (!string.Equals(destinationHash, entry.SourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Destination content no longer matches the migration journal. Rollback was stopped.");

        entry.Status = "RollingBack";
        entry.Error = null;
        await ReplaceHistoryAsync(entry, ct);
        var partial = entry.SourcePath + "." + Guid.NewGuid().ToString("N") + ".rollback";
        Directory.CreateDirectory(Path.GetDirectoryName(entry.SourcePath)!);
        progress?.Report("Copying migrated file back to original location…");
        await CopyFileAsync(entry.DestinationPath, partial, ct);
        var rollbackHash = await ComputeSha256Async(partial, ct);
        if (!string.Equals(rollbackHash, entry.SourceSha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(partial);
            throw new IOException("Rollback copy verification failed.");
        }

        File.Move(partial, entry.SourcePath);
        try
        {
            progress?.Report("Restoring original catalog path…");
            await UpdateCatalogPathAsync(entry.MediaKind, entry.FileId,
                entry.DestinationPath, entry.SourcePath, ct);
            try
            {
                File.Delete(entry.DestinationPath);
            }
            catch (Exception cleanupError)
            {
                // Restore the catalog pointer to the still-existing migrated copy.
                await UpdateCatalogPathAsync(entry.MediaKind, entry.FileId,
                    entry.SourcePath, entry.DestinationPath, CancellationToken.None);
                entry.Status = "Completed";
                entry.Error = "Rollback restored the catalog pointer, but destination cleanup failed: " + cleanupError.Message;
                await ReplaceHistoryAsync(entry, CancellationToken.None);
                throw;
            }
            entry.Status = "RolledBack";
            entry.CompletedUtc = DateTime.UtcNow;
            await ReplaceHistoryAsync(entry, ct);
            return entry;
        }
        catch
        {
            // Verified copies are preserved if the database switch or cleanup fails.
            throw;
        }
    }

    public Task<IReadOnlyList<MediaMigrationHistoryEntry>> LoadHistoryAsync(CancellationToken ct = default) =>
        LoadHistoryCoreAsync(ct);

    private async Task<IReadOnlyList<MediaMigrationHistoryEntry>> LoadHistoryCoreAsync(CancellationToken ct)
    {
        if (!File.Exists(HistoryPath)) return [];
        try
        {
            var json = await File.ReadAllTextAsync(HistoryPath, ct);
            return JsonSerializer.Deserialize<List<MediaMigrationHistoryEntry>>(json) ?? [];
        }
        catch (JsonException ex) { throw new InvalidDataException("Migration history JSON is invalid; preserve the file and repair it before continuing.", ex); }
    }

    private async Task AppendHistoryAsync(MediaMigrationHistoryEntry entry, CancellationToken ct)
    {
        var rows = (await LoadHistoryAsync(ct)).ToList();
        rows.Add(entry);
        await SaveHistoryAsync(rows, ct);
    }

    private async Task ReplaceHistoryAsync(MediaMigrationHistoryEntry entry, CancellationToken ct)
    {
        var rows = (await LoadHistoryAsync(ct)).ToList();
        var index = rows.FindIndex(x => x.OperationId == entry.OperationId);
        if (index < 0) rows.Add(entry); else rows[index] = entry;
        await SaveHistoryAsync(rows, ct);
    }

    private async Task SaveHistoryAsync(List<MediaMigrationHistoryEntry> rows, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath)!);
        var temp = HistoryPath + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(rows, JsonOptions), ct);
        File.Move(temp, HistoryPath, true);
    }

    private static async Task UpdateCatalogPathAsync(
        string kind, int id, string expectedPath, string newPath, CancellationToken ct)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (kind == "Movie")
        {
            var file = await db.MovieFiles.SingleOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new InvalidOperationException("Movie file record no longer exists.");
            if (!PathsEqual(file.FilePath, expectedPath))
                throw new InvalidOperationException("Movie file catalog path changed since the migration plan was created.");
            file.FilePath = newPath;
            file.SizeBytes = new FileInfo(newPath).Length;
        }
        else if (kind == "Episode")
        {
            var file = await db.EpisodeFiles.SingleOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new InvalidOperationException("Episode file record no longer exists.");
            if (!PathsEqual(file.FilePath, expectedPath))
                throw new InvalidOperationException("Episode file catalog path changed since the migration plan was created.");
            file.FilePath = newPath;
            file.SizeBytes = new FileInfo(newPath).Length;
        }
        else throw new InvalidOperationException("Unsupported media kind.");

        db.MediaFileHistoryEntries.Add(new MovieManager.Core.Entities.MediaFileHistoryEntry
        {
            CatalogType = kind, MediaFileId = id, Operation = "PathChanged",
            OldPath = expectedPath, NewPath = newPath, OccurredUtc = DateTime.UtcNow,
            Details = "Recorded by verified copy-verify-switch-delete migration workflow."
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static void ValidatePlan(MediaMigrationPlan plan)
    {
        if (plan.FileId <= 0 || string.IsNullOrWhiteSpace(plan.SourcePath) ||
            string.IsNullOrWhiteSpace(plan.DestinationPath) || string.IsNullOrWhiteSpace(plan.SourceSha256))
            throw new ArgumentException("Migration plan is incomplete.");
        if (!Path.IsPathFullyQualified(plan.SourcePath) || !Path.IsPathFullyQualified(plan.DestinationPath))
            throw new ArgumentException("Migration paths must be absolute.");
        if (PathsEqual(plan.SourcePath, plan.DestinationPath))
            throw new ArgumentException("Source and destination must differ.");
    }

    private static async Task CopyFileAsync(string source, string destination, CancellationToken ct,
        long maxBytesPerSecond = 0)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (maxBytesPerSecond <= 0)
        {
            await input.CopyToAsync(output, 1024 * 1024, ct);
        }
        else
        {
            var buffer = new byte[1024 * 1024];
            long copied = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int read;
            while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                copied += read;
                var expected = TimeSpan.FromSeconds(copied / (double)maxBytesPerSecond);
                var delay = expected - clock.Elapsed;
                if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
            }
        }
        await output.FlushAsync(ct);
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
    }

    private static MediaMigrationHistoryEntry ToHistory(MediaMigrationPlan plan) => new()
    {
        OperationId = plan.OperationId, MediaKind = plan.MediaKind, FileId = plan.FileId,
        Title = plan.Title, SourcePath = plan.SourcePath, DestinationPath = plan.DestinationPath,
        SourceSha256 = plan.SourceSha256, SizeBytes = plan.SizeBytes, CreatedUtc = plan.CreatedUtc,
        Status = plan.Status
    };

    private static bool PathsEqual(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    private static bool IsSameOrChildPath(string filePath, string rootPath)
    {
        var file = Path.GetFullPath(filePath);
        var root = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return file.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
               PathsEqual(file, rootPath);
    }

    private static string SanitizeSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(value.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(safe) ? "Unknown" : safe;
    }
}
