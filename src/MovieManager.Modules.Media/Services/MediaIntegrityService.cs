using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>Read-only integrity audit for media, external subtitles and local artwork.</summary>
public sealed class MediaIntegrityService
{
    public async Task<MediaIntegrityReport> ScanAsync(IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var rows = new List<MediaIntegrityRow>();

        progress?.Report("Loading movie files...");
        var movieFiles = await db.MovieFiles.AsNoTracking().Select(x => new
        {
            x.FilePath, x.SizeBytes, x.LastScannedUtc,
            Owner = x.Movie!.TitleLocalized ?? x.Movie.TitleOriginal
        }).ToListAsync(ct);
        foreach (var file in movieFiles)
            rows.Add(CreateRow("Movie video", file.Owner, file.FilePath, file.SizeBytes, file.LastScannedUtc));

        progress?.Report("Loading episode files...");
        var episodeFiles = await db.EpisodeFiles.AsNoTracking().Select(x => new
        {
            x.FilePath, x.SizeBytes, x.ImportedUtc,
            EpisodeName = x.Episode!.Name, EpisodeNumber = x.Episode.EpisodeNumber,
            SeasonNumber = x.Episode.Season!.SeasonNumber,
            SeriesTitle = x.Episode.Season.TvSeries!.TitleLocalized ?? x.Episode.Season.TvSeries.TitleOriginal
        }).ToListAsync(ct);
        foreach (var file in episodeFiles)
        {
            var episode = string.IsNullOrWhiteSpace(file.EpisodeName)
                ? $"S{file.SeasonNumber:00}E{file.EpisodeNumber:00}"
                : $"S{file.SeasonNumber:00}E{file.EpisodeNumber:00} · {file.EpisodeName}";
            rows.Add(CreateRow("Episode video", $"{file.SeriesTitle} · {episode}",
                file.FilePath, file.SizeBytes, file.ImportedUtc));
        }

        progress?.Report("Checking external subtitles...");
        var movieSubs = await db.SubtitleTracks.AsNoTracking().Select(x => new
        {
            x.FilePath, x.LanguageCode,
            Owner = x.MovieFile!.Movie!.TitleLocalized ?? x.MovieFile.Movie.TitleOriginal
        }).ToListAsync(ct);
        foreach (var sub in movieSubs)
            rows.Add(CreateRow("Movie subtitle", $"{sub.Owner} · {sub.LanguageCode}", sub.FilePath, null, null));

        var episodeSubs = await db.EpisodeSubtitleTracks.AsNoTracking().Where(x => x.IsExternal)
            .Select(x => new
            {
                x.FilePath, x.LanguageCode, EpisodeName = x.EpisodeFile!.Episode!.Name,
                EpisodeNumber = x.EpisodeFile.Episode.EpisodeNumber,
                SeasonNumber = x.EpisodeFile.Episode.Season!.SeasonNumber,
                SeriesTitle = x.EpisodeFile.Episode.Season.TvSeries!.TitleLocalized ??
                              x.EpisodeFile.Episode.Season.TvSeries.TitleOriginal
            }).ToListAsync(ct);
        foreach (var sub in episodeSubs)
        {
            var episode = string.IsNullOrWhiteSpace(sub.EpisodeName)
                ? $"S{sub.SeasonNumber:00}E{sub.EpisodeNumber:00}"
                : $"S{sub.SeasonNumber:00}E{sub.EpisodeNumber:00} · {sub.EpisodeName}";
            rows.Add(CreateRow("Episode subtitle", $"{sub.SeriesTitle} · {episode} · {sub.LanguageCode}",
                sub.FilePath, null, null));
        }

        progress?.Report("Checking artwork assets...");
        var assets = await db.PosterAssets.AsNoTracking().ToListAsync(ct);
        foreach (var asset in assets)
        {
            var owner = await ResolveOwnerAsync(db, asset.CatalogType, asset.CatalogItemId, ct);
            rows.Add(CreateRow($"{asset.CatalogType} {asset.AssetType}", owner,
                asset.LocalPath, null, asset.DownloadedUtc));
        }

        var movies = await db.Movies.AsNoTracking()
            .Select(x => new { x.PosterPath, x.BackdropPath, Title = x.TitleLocalized ?? x.TitleOriginal })
            .ToListAsync(ct);
        foreach (var movie in movies)
        {
            AddPrimary("Movie poster", movie.Title, movie.PosterPath);
            AddPrimary("Movie backdrop", movie.Title, movie.BackdropPath);
        }
        var series = await db.TvSeries.AsNoTracking()
            .Select(x => new { x.PosterPath, x.BackdropPath, Title = x.TitleLocalized ?? x.TitleOriginal })
            .ToListAsync(ct);
        foreach (var item in series)
        {
            AddPrimary("Series poster", item.Title, item.PosterPath);
            AddPrimary("Series backdrop", item.Title, item.BackdropPath);
        }
        var people = await db.People.AsNoTracking()
            .Select(x => new { x.ProfilePath, Title = x.NameLocalized ?? x.Name }).ToListAsync(ct);
        foreach (var person in people) AddPrimary("Person profile", person.Title, person.ProfilePath);

        foreach (var group in rows.Where(x => !string.IsNullOrWhiteSpace(x.FilePath))
                     .GroupBy(x => NormalizePath(x.FilePath), StringComparer.OrdinalIgnoreCase)
                     .Where(x => x.Count() > 1))
        {
            foreach (var row in group)
            {
                if (row.Status == "Healthy") row.Status = "Duplicate path";
                row.Details = string.IsNullOrWhiteSpace(row.Details)
                    ? $"Referenced by {group.Count()} library records."
                    : row.Details + $" Referenced by {group.Count()} library records.";
            }
        }

        progress?.Report("Integrity audit complete.");
        return new MediaIntegrityReport
        {
            Rows = rows.OrderBy(x => StatusOrder(x.Status)).ThenBy(x => x.Kind).ThenBy(x => x.Owner).ToList()
        };

        void AddPrimary(string kind, string owner, string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            if (assets.Any(x => string.Equals(x.LocalPath, path, StringComparison.OrdinalIgnoreCase))) return;
            rows.Add(CreateRow(kind, owner, path, null, null));
        }
    }

    private static MediaIntegrityRow CreateRow(string kind, string owner, string? path,
        long? recordedSize, DateTime? indexedUtc)
    {
        var row = new MediaIntegrityRow
        {
            Kind = kind, Owner = owner, FilePath = path ?? "",
            RecordedSizeBytes = recordedSize, IndexedUtc = indexedUtc
        };
        if (string.IsNullOrWhiteSpace(path))
        {
            row.Status = "Missing";
            row.Details = "No local path is stored.";
            return row;
        }
        try
        {
            var root = Path.GetPathRoot(path);
            if (!string.IsNullOrWhiteSpace(root) && !Directory.Exists(root))
            {
                row.Status = "Unavailable";
                row.Details = $"The volume or network root '{root}' is not currently available. This is not classified as a missing/corrupt file.";
                return row;
            }
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                row.Status = "Missing";
                row.Details = "The file path does not exist on an available volume.";
            }
            else
            {
                row.ActualSizeBytes = info.Length;
                if (info.Length == 0)
                {
                    row.Status = "Empty";
                    row.Details = "The file exists but has zero bytes; inspect the source before replacing it.";
                }
                else if (recordedSize is > 0 && recordedSize.Value != info.Length)
                {
                    row.Status = "Changed";
                    row.Details = "Current file size differs from the last indexed size.";
                }
                else
                {
                    row.Status = "Healthy";
                    row.Details = "File is accessible.";
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   ArgumentException or NotSupportedException)
        {
            row.Status = "Unavailable";
            row.Details = ex.Message;
        }
        return row;
    }

    private static async Task<string> ResolveOwnerAsync(MovieManagerDbContext db,
        string type, int id, CancellationToken ct)
    {
        if (type == "Movie") return await db.Movies.AsNoTracking().Where(x => x.Id == id)
            .Select(x => x.TitleLocalized ?? x.TitleOriginal).FirstOrDefaultAsync(ct) ?? $"Movie #{id}";
        if (type == "Series") return await db.TvSeries.AsNoTracking().Where(x => x.Id == id)
            .Select(x => x.TitleLocalized ?? x.TitleOriginal).FirstOrDefaultAsync(ct) ?? $"Series #{id}";
        if (type == "Person") return await db.People.AsNoTracking().Where(x => x.Id == id)
            .Select(x => x.NameLocalized ?? x.Name).FirstOrDefaultAsync(ct) ?? $"Person #{id}";
        return $"{type} #{id}";
    }

    private static string NormalizePath(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        { return path.Trim(); }
    }

    private static int StatusOrder(string status) => status switch
    {
        "Missing" => 0, "Unavailable" => 1, "Empty" => 2, "Changed" => 3, "Duplicate path" => 4, _ => 5
    };
}
