using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Series.Models;

namespace MovieManager.Modules.Series.Services;

public sealed class SeriesLibraryHealthService
{
    public async Task<SeriesLibraryHealthReport> ScanAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var rows = await db.EpisodeFiles.AsNoTracking()
            .Select(x => new SeriesLibraryHealthRow
            {
                EpisodeFileId = x.Id,
                EpisodeId = x.EpisodeId,
                FilePath = x.FilePath,
                SizeBytes = x.SizeBytes,
                Resolution = x.Resolution,
                VersionLabel = x.VersionLabel,
                SeriesTitle = x.Episode!.Season!.TvSeries!.TitleOriginal,
                SeasonNumber = x.Episode.Season.SeasonNumber,
                EpisodeNumber = x.Episode.EpisodeNumber,
                EpisodeTitle = x.Episode.Name
            }).ToListAsync(ct);

        var existing = rows.Where(x => File.Exists(x.FilePath)).ToList();
        foreach (var row in rows.Where(x => !File.Exists(x.FilePath)))
            row.Status = "Missing";

        var hashes = new Dictionary<string, List<SeriesLibraryHealthRow>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < existing.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = existing[i];
            progress?.Report($"Hashing {i + 1}/{existing.Count}: {Path.GetFileName(row.FilePath)}");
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
            duplicateNumber++;
            var label = $"DUP-{duplicateNumber:000}";
            foreach (var row in group)
            {
                row.Status = "Duplicate";
                row.DuplicateGroup = label;
            }
        }

        return new SeriesLibraryHealthReport { Rows = rows };
    }

    public async Task RelinkAsync(int episodeFileId, string newPath, CancellationToken ct = default)
    {
        if (!File.Exists(newPath))
            throw new FileNotFoundException("The selected replacement file does not exist.", newPath);

        var normalizedPath = Path.GetFullPath(newPath);
        await using var db = DatabaseBootstrapper.CreateContext();
        var file = await db.EpisodeFiles.FirstOrDefaultAsync(x => x.Id == episodeFileId, ct)
            ?? throw new KeyNotFoundException("Episode file record was not found.");

        var pathAlreadyUsed = await db.EpisodeFiles.AnyAsync(
            x => x.Id != episodeFileId && x.FilePath == normalizedPath, ct);
        if (pathAlreadyUsed)
            throw new InvalidOperationException("This path is already registered for another episode file.");

        var info = new FileInfo(normalizedPath);
        file.FilePath = normalizedPath;
        file.SizeBytes = info.Length;
        file.Container = info.Extension.TrimStart('.').ToUpperInvariant();
        file.ImportedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> RemoveMissingRecordAsync(int episodeFileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var file = await db.EpisodeFiles.FirstOrDefaultAsync(x => x.Id == episodeFileId, ct);
        if (file is null) return 0;
        if (File.Exists(file.FilePath))
            throw new InvalidOperationException("The file exists. Only missing file records can be removed here.");

        db.EpisodeFiles.Remove(file);
        return await db.SaveChangesAsync(ct);
    }
}
