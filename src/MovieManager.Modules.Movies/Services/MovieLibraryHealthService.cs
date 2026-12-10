using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Movies.Models;

namespace MovieManager.Modules.Movies.Services;

public sealed class MovieLibraryHealthService
{
    public async Task<MovieLibraryHealthReport> ScanAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var rows = await db.MovieFiles.AsNoTracking()
            .Select(x => new MovieLibraryHealthRow
            {
                MovieFileId = x.Id,
                MovieId = x.MovieId,
                MovieTitle = x.Movie!.TitleOriginal,
                ReleaseYear = x.Movie.ReleaseYear,
                FilePath = x.FilePath,
                SizeBytes = x.SizeBytes,
                Resolution = x.Resolution,
                Container = x.Container
            }).ToListAsync(ct);

        var accessible = rows.Where(x => File.Exists(x.FilePath)).ToList();
        foreach (var row in rows.Where(x => !File.Exists(x.FilePath)))
            row.Status = "Missing";

        var hashes = new Dictionary<string, List<MovieLibraryHealthRow>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < accessible.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = accessible[i];
            progress?.Report($"Hashing {i + 1}/{accessible.Count}: {Path.GetFileName(row.FilePath)}");
            try
            {
                await using var stream = new FileStream(row.FilePath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 1024 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
                row.Sha256 = hash;
                row.Status = "Healthy";
                if (!hashes.TryGetValue(hash, out var group))
                    hashes[hash] = group = [];
                group.Add(row);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                row.Status = "Unavailable";
            }
        }

        var duplicateNumber = 0;
        foreach (var group in hashes.Values.Where(x => x.Count > 1))
        {
            var label = $"DUP-{++duplicateNumber:000}";
            foreach (var row in group)
            {
                row.Status = "Duplicate";
                row.DuplicateGroup = label;
            }
        }

        return new MovieLibraryHealthReport { Rows = rows };
    }

    public async Task RelinkAsync(int movieFileId, string newPath, CancellationToken ct = default)
    {
        if (!File.Exists(newPath))
            throw new FileNotFoundException("The selected replacement file does not exist.", newPath);

        var normalizedPath = Path.GetFullPath(newPath);
        await using var db = DatabaseBootstrapper.CreateContext();
        var file = await db.MovieFiles.FirstOrDefaultAsync(x => x.Id == movieFileId, ct)
            ?? throw new KeyNotFoundException("Movie file record was not found.");

        var pathAlreadyUsed = await db.MovieFiles.AnyAsync(
            x => x.Id != movieFileId && x.FilePath == normalizedPath, ct);
        if (pathAlreadyUsed)
            throw new InvalidOperationException("This path is already registered for another movie file.");

        var info = new FileInfo(normalizedPath);
        file.FilePath = normalizedPath;
        file.SizeBytes = info.Length;
        file.Container = info.Extension.TrimStart('.').ToUpperInvariant();
        file.LastScannedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> RemoveMissingRecordAsync(int movieFileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var file = await db.MovieFiles.FirstOrDefaultAsync(x => x.Id == movieFileId, ct);
        if (file is null) return 0;
        if (File.Exists(file.FilePath))
            throw new InvalidOperationException("The file exists. Only missing file records can be removed here.");

        db.MovieFiles.Remove(file);
        return await db.SaveChangesAsync(ct);
    }
}
