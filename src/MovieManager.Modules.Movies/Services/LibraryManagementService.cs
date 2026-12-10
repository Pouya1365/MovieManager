using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Movies.Models;

namespace MovieManager.Modules.Movies.Services;

public sealed class LibraryManagementService
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".webm", ".mpg", ".mpeg", ".ts", ".m2ts"
    };

    public async Task<IReadOnlyList<LibraryRootRow>> GetRootsAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.LibraryRoots.AsNoTracking().OrderBy(x => x.DisplayName)
            .Select(x => new LibraryRootRow(x.Id, x.DisplayName, x.Path, x.IsEnabled, x.LastScannedUtc))
            .ToListAsync(ct);
    }

    public async Task AddRootAsync(string path, CancellationToken ct = default)
    {
        var fullPath = System.IO.Path.GetFullPath(path.Trim());
        var pathRoot = System.IO.Path.GetPathRoot(fullPath);
        if (fullPath.Length > (pathRoot?.Length ?? 0))
            fullPath = fullPath.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        if (!Directory.Exists(fullPath))
            throw new DirectoryNotFoundException("The selected library folder does not exist.");

        await using var db = DatabaseBootstrapper.CreateContext();
        var exists = await db.LibraryRoots.AnyAsync(x => x.Path == fullPath, ct);
        if (exists) throw new InvalidOperationException("This folder is already registered.");

        db.LibraryRoots.Add(new LibraryRoot
        {
            Path = fullPath,
            DisplayName = System.IO.Path.GetFileName(fullPath) is { Length: > 0 } name ? name : fullPath
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveRootAsync(int id, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var root = await db.LibraryRoots.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (root is null) return;
        db.LibraryRoots.Remove(root);
        await db.SaveChangesAsync(ct);
    }

    public async Task SetRootEnabledAsync(int id, bool enabled, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var root = await db.LibraryRoots.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Library folder not found.");
        root.IsEnabled = enabled;
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<LibraryScanResultRow>> ScanRootAsync(
        int rootId,
        bool calculateHashes,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var root = await db.LibraryRoots.FirstOrDefaultAsync(x => x.Id == rootId, ct)
            ?? throw new KeyNotFoundException("Library folder not found.");
        if (!root.IsEnabled) throw new InvalidOperationException("Enable this folder before scanning.");
        if (!Directory.Exists(root.Path)) throw new DirectoryNotFoundException(root.Path);

        var run = new LibraryScanRun { LibraryRootId = root.Id, RootPath = root.Path };
        db.LibraryScanRuns.Add(run);
        await db.SaveChangesAsync(ct);

        try
        {
            var discovered = EnumerateVideoFiles(root.Path, progress, ct);
            var registered = await db.MovieFiles.AsNoTracking()
                .Select(x => new { x.FilePath, x.SizeBytes })
                .ToListAsync(ct);
            var registeredByPath = registered
                .GroupBy(x => x.FilePath, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x => x.Key, x => x.First().SizeBytes, StringComparer.OrdinalIgnoreCase);
            var discoveredSet = new HashSet<string>(discovered, StringComparer.OrdinalIgnoreCase);
            var results = new List<LibraryScanResultRow>(discovered.Count);
            var hashGroups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            for (var index = 0; index < discovered.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                var filePath = discovered[index];
                progress?.Report($"Checking {index + 1}/{discovered.Count}: {System.IO.Path.GetFileName(filePath)}");

                long? size = null;
                string? hash = null;
                try
                {
                    var info = new FileInfo(filePath);
                    size = info.Length;
                    if (calculateHashes)
                    {
                        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read,
                            FileShare.ReadWrite | FileShare.Delete, 1024 * 1024,
                            FileOptions.Asynchronous | FileOptions.SequentialScan);
                        var bytes = await SHA256.HashDataAsync(stream, ct);
                        hash = Convert.ToHexString(bytes);
                        if (!hashGroups.TryGetValue(hash, out var group))
                            hashGroups[hash] = group = [];
                        group.Add(filePath);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    progress?.Report($"Skipped unreadable file: {System.IO.Path.GetFileName(filePath)}");
                }

                var status = registeredByPath.ContainsKey(filePath) ? "In library" : "New file";
                results.Add(new LibraryScanResultRow
                {
                    FilePath = filePath,
                    Status = status,
                    Sha256 = hash,
                    SizeBytes = size
                });
            }

            var missing = registeredByPath.Keys
                .Where(path => IsWithinRoot(path, root.Path) && !discoveredSet.Contains(path))
                .ToList();

            foreach (var group in hashGroups.Where(x => x.Value.Count > 1))
            {
                foreach (var path in group.Value)
                {
                    var item = results.FirstOrDefault(x =>
                        string.Equals(x.FilePath, path, StringComparison.OrdinalIgnoreCase));
                    if (item is not null)
                    {
                        // The scan result is immutable; duplicate state is persisted as a scan item.
                    }
                }
            }

            var duplicateGroups = hashGroups.Count(x => x.Value.Count > 1);
            run.FilesFound = discovered.Count;
            run.NewFiles = results.Count(x => x.Status == "New file");
            run.MissingFiles = missing.Count;
            run.DuplicateGroups = duplicateGroups;
            run.Status = "Completed";
            run.CompletedUtc = DateTime.UtcNow;
            root.LastScannedUtc = run.CompletedUtc;

            db.LibraryScanItems.AddRange(results.Select(x => new LibraryScanItem
            {
                ScanRunId = run.Id,
                FilePath = x.FilePath,
                Status = x.Status,
                Sha256 = x.Sha256,
                SizeBytes = x.SizeBytes
            }));
            db.LibraryScanItems.AddRange(missing.Select(x => new LibraryScanItem
            {
                ScanRunId = run.Id,
                FilePath = x,
                Status = "Missing",
                SizeBytes = registeredByPath[x]
            }));
            foreach (var group in hashGroups.Where(x => x.Value.Count > 1))
            {
                foreach (var path in group.Value)
                {
                    db.LibraryScanItems.Add(new LibraryScanItem
                    {
                        ScanRunId = run.Id,
                        FilePath = path,
                        Status = "Duplicate",
                        Sha256 = group.Key,
                        SizeBytes = results.FirstOrDefault(x => x.FilePath == path)?.SizeBytes
                    });
                }
            }
            await db.SaveChangesAsync(ct);

            return results.Concat(missing.Select(x => new LibraryScanResultRow
            {
                FilePath = x, Status = "Missing", SizeBytes = registeredByPath[x]
            })).Concat(hashGroups.Where(x => x.Value.Count > 1).SelectMany(group =>
                group.Value.Select(path => new LibraryScanResultRow
                {
                    FilePath = path,
                    Status = "Duplicate",
                    Sha256 = group.Key,
                    SizeBytes = results.FirstOrDefault(x => x.FilePath == path)?.SizeBytes
                }))).ToList();
        }
        catch (Exception ex)
        {
            run.Status = "Failed";
            run.ErrorMessage = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
            run.CompletedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task<IReadOnlyList<LibraryScanRun>> GetRecentRunsAsync(int count = 20, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.LibraryScanRuns.AsNoTracking()
            .OrderByDescending(x => x.StartedUtc).Take(count).ToListAsync(ct);
    }

    private static List<string> EnumerateVideoFiles(
        string root, IProgress<string>? progress, CancellationToken ct)
    {
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(directory).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        pending.Push(entry);
                    }
                    else if (VideoExtensions.Contains(System.IO.Path.GetExtension(entry)))
                    {
                        files.Add(entry);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            progress?.Report($"Found {files.Count} video file(s)...");
        }
        return files;
    }

    private static bool IsWithinRoot(string filePath, string rootPath)
    {
        var prefix = rootPath.TrimEnd(System.IO.Path.DirectorySeparatorChar,
            System.IO.Path.AltDirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        return filePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(filePath, rootPath, StringComparison.OrdinalIgnoreCase);
    }
}
