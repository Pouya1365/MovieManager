using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Reversible quarantine for unregistered media files. Registered catalog files are rejected.
/// All transfers are SHA-256 verified before the original copy is removed.
/// </summary>
public sealed class MediaCleanupService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly MediaOptimizerService _optimizer = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string QuarantineRoot => Path.Combine(DatabaseBootstrapper.DataDirectory,
        "Quarantine", "MediaCleanup");
    public string ManifestPath => Path.Combine(QuarantineRoot, "quarantine-manifest.json");

    public async Task<IReadOnlyList<MediaCleanupCandidate>> ScanAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var report = await _optimizer.ScanAsync(progress, ct);
        return report.Rows.Where(x => x.Category == "Unregistered file")
            .Select(x => new MediaCleanupCandidate
            {
                Title = x.Title,
                OriginalPath = x.FilePath,
                SizeBytes = x.SizeBytes,
                Details = x.Details
            })
            .OrderByDescending(x => x.SizeBytes)
            .ToList();
    }

    public async Task<IReadOnlyList<MediaQuarantineEntry>> LoadHistoryAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { return await ReadManifestCoreAsync(ct); }
        finally { _gate.Release(); }
    }

    public async Task<MediaQuarantineEntry> QuarantineAsync(
        MediaCleanupCandidate candidate, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (string.IsNullOrWhiteSpace(candidate.OriginalPath))
            throw new ArgumentException("A source path is required.", nameof(candidate));

        await _gate.WaitAsync(ct);
        try
        {
            var source = Path.GetFullPath(candidate.OriginalPath);
            if (!File.Exists(source)) throw new FileNotFoundException("Source file is no longer available.", source);
            await EnsureUnregisteredAndInsideEnabledRootAsync(source, ct);

            var attributes = File.GetAttributes(source);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Symbolic links and reparse-point files cannot be quarantined.");
            var info = new FileInfo(source);
            if (info.Length != candidate.SizeBytes)
                throw new IOException("File size changed since the cleanup scan. Scan again before quarantining.");

            Directory.CreateDirectory(QuarantineRoot);
            var operationId = Guid.NewGuid().ToString("N");
            var destination = Path.Combine(QuarantineRoot, operationId + Path.GetExtension(source));
            var partial = destination + ".partial";
            var pendingSource = source + "." + operationId + ".pending";

            progress?.Report($"Hashing source: {Path.GetFileName(source)}");
            var sourceHash = await ComputeSha256Async(source, ct);
            var entry = new MediaQuarantineEntry
            {
                OperationId = operationId,
                Title = candidate.Title,
                OriginalPath = source,
                QuarantinePath = destination,
                Sha256 = sourceHash,
                SizeBytes = info.Length,
                CreatedUtc = DateTime.UtcNow,
                Status = "Preparing"
            };
            var manifest = (await ReadManifestCoreAsync(ct)).ToList();
            manifest.Add(entry);
            await SaveManifestCoreAsync(manifest, ct);
            try
            {
                progress?.Report("Copying file to quarantine staging area…");
                await CopyAsync(source, partial, ct);
                var stagedHash = await ComputeSha256Async(partial, ct);
                if (!string.Equals(sourceHash, stagedHash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Quarantine copy verification failed. Original file was preserved.");

                var currentSourceHash = await ComputeSha256Async(source, ct);
                if (!string.Equals(sourceHash, currentSourceHash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Source changed during quarantine preparation. Original file was preserved.");

                // Atomic rename in the source directory creates a recoverable holding copy.
                File.Move(source, pendingSource);
                try
                {
                    File.Move(partial, destination);
                    var finalHash = await ComputeSha256Async(destination, ct);
                    if (!string.Equals(sourceHash, finalHash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Final quarantine verification failed.");

                    entry.Status = "Quarantined";
                    await SaveManifestCoreAsync(manifest, ct);
                    File.Delete(pendingSource);
                }
                catch
                {
                    if (!File.Exists(source) && File.Exists(pendingSource))
                        File.Move(pendingSource, source);
                    if (File.Exists(destination)) File.Delete(destination);
                    throw;
                }

                progress?.Report("File safely quarantined and recorded in the restore manifest.");
                return entry;
            }
            catch
            {
                try { if (File.Exists(partial)) File.Delete(partial); } catch (IOException) { }
                if (File.Exists(pendingSource) && !File.Exists(source))
                {
                    try { File.Move(pendingSource, source); } catch (IOException) { }
                }
                entry.Status = "Failed";
                try { await SaveManifestCoreAsync(manifest, CancellationToken.None); } catch (IOException) { }
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<MediaQuarantineEntry> RestoreAsync(
        string operationId, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var manifest = (await ReadManifestCoreAsync(ct)).ToList();
            var entry = manifest.FirstOrDefault(x => string.Equals(x.OperationId, operationId, StringComparison.Ordinal));
            if (entry is null) throw new InvalidOperationException("Quarantine history entry was not found.");
            if (entry.Status != "Quarantined")
                throw new InvalidOperationException("Only quarantined entries can be restored.");
            if (!File.Exists(entry.QuarantinePath))
                throw new FileNotFoundException("Quarantined copy is missing; restore cannot continue.", entry.QuarantinePath);
            if (File.Exists(entry.OriginalPath))
                throw new IOException("Original path is occupied. Restore will never overwrite an existing file.");

            var quarantineHash = await ComputeSha256Async(entry.QuarantinePath, ct);
            if (!string.Equals(quarantineHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Quarantine content no longer matches its manifest hash. Restore was stopped.");

            var originalDirectory = Path.GetDirectoryName(entry.OriginalPath)
                ?? throw new InvalidOperationException("Original directory is unavailable.");
            Directory.CreateDirectory(originalDirectory);
            var staging = entry.OriginalPath + "." + entry.OperationId + ".restore";
            progress?.Report("Copying quarantined file back to its original location…");
            await CopyAsync(entry.QuarantinePath, staging, ct);
            var restoredHash = await ComputeSha256Async(staging, ct);
            if (!string.Equals(restoredHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(staging);
                throw new IOException("Restore copy verification failed. Quarantine copy was preserved.");
            }

            File.Move(staging, entry.OriginalPath);
            try
            {
                var finalHash = await ComputeSha256Async(entry.OriginalPath, ct);
                if (!string.Equals(finalHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Restored file failed final verification.");
                entry.Status = "Restored";
                entry.RestoredUtc = DateTime.UtcNow;
                entry.Error = null;
                await SaveManifestCoreAsync(manifest, ct);
                // The manifest is committed before deleting the quarantine copy.
                // If cleanup fails, the restored original remains valid and the extra copy is safe.
                try { File.Delete(entry.QuarantinePath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    entry.Error = "Restored successfully; redundant quarantine copy could not be removed: " + ex.Message;
                    await SaveManifestCoreAsync(manifest, CancellationToken.None);
                }
                progress?.Report("File restored and verified.");
                return entry;
            }
            catch
            {
                // Keep the verified quarantine copy if manifest update or final verification fails.
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    private static async Task EnsureUnregisteredAndInsideEnabledRootAsync(string source, CancellationToken ct)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var moviePaths = await db.MovieFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct);
        var episodePaths = await db.EpisodeFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct);
        var registered = moviePaths.Concat(episodePaths)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(Normalize)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (registered.Contains(Normalize(source)))
            throw new InvalidOperationException("This file is registered in the catalog and cannot be quarantined by the cleanup tool.");

        var roots = await db.LibraryRoots.AsNoTracking()
            .Where(x => x.IsEnabled).Select(x => x.Path).ToListAsync(ct);
        if (!roots.Any(root => IsWithin(source, Normalize(root))))
            throw new InvalidOperationException("The file is no longer inside an enabled library root. Scan the library again.");
    }

    private async Task<List<MediaQuarantineEntry>> ReadManifestCoreAsync(CancellationToken ct)
    {
        if (!File.Exists(ManifestPath)) return [];
        try
        {
            var json = await File.ReadAllTextAsync(ManifestPath, ct);
            return JsonSerializer.Deserialize<List<MediaQuarantineEntry>>(json) ?? [];
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Quarantine manifest is invalid. Preserve it and repair it before continuing.", ex);
        }
    }

    private async Task SaveManifestCoreAsync(List<MediaQuarantineEntry> entries, CancellationToken ct)
    {
        Directory.CreateDirectory(QuarantineRoot);
        var temp = ManifestPath + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(entries, JsonOptions), ct);
        File.Move(temp, ManifestPath, true);
    }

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

    private static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        { return path.Trim(); }
    }

    private static bool IsWithin(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return false;
        var normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var prefix = normalizedRoot + Path.DirectorySeparatorChar;
        return string.Equals(path, normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
