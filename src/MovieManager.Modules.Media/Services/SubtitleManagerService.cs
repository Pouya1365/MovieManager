using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Central management for external subtitle files linked to movie and episode file versions.
/// Removing a subtitle removes only its catalog link; it never deletes the physical file.
/// </summary>
public sealed class SubtitleManagerService
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".vtt", ".ass", ".ssa", ".sub", ".txt"
    };

    public async Task<IReadOnlyList<SubtitleManagerTargetRow>> GetTargetsAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movies = await db.MovieFiles.AsNoTracking()
            .Select(x => new
            {
                x.Id,
                x.FilePath,
                x.SizeBytes,
                x.Resolution,
                ReleaseYear = x.Movie!.ReleaseYear,
                Title = x.Movie!.TitleLocalized ?? x.Movie.TitleOriginal
            }).ToListAsync(ct);

        var episodes = await db.EpisodeFiles.AsNoTracking()
            .Select(x => new
            {
                x.Id,
                x.FilePath,
                x.SizeBytes,
                x.Resolution,
                SeriesTitle = x.Episode!.Season!.TvSeries!.TitleLocalized ??
                              x.Episode.Season.TvSeries.TitleOriginal,
                SeasonNumber = x.Episode.Season.SeasonNumber,
                EpisodeNumber = x.Episode.EpisodeNumber,
                EpisodeName = x.Episode.Name
            }).ToListAsync(ct);

        var result = new List<SubtitleManagerTargetRow>();
        result.AddRange(movies.Select(x => new SubtitleManagerTargetRow
        {
            MediaKind = "Movie",
            MediaFileId = x.Id,
            DisplayName = $"Movie · {x.Title} · {Path.GetFileName(x.FilePath)}",
            MediaPath = x.FilePath,
            SearchTitle = x.Title,
            MediaFileName = Path.GetFileName(x.FilePath),
            FileSizeBytes = x.SizeBytes,
            Resolution = x.Resolution ?? "",
            ReleaseYear = x.ReleaseYear
        }));
        result.AddRange(episodes.Select(x => new SubtitleManagerTargetRow
        {
            MediaKind = "Episode",
            MediaFileId = x.Id,
            DisplayName = $"Episode · {x.SeriesTitle} · S{x.SeasonNumber:00}E{x.EpisodeNumber:00}" +
                          (string.IsNullOrWhiteSpace(x.EpisodeName) ? "" : $" · {x.EpisodeName}") +
                          $" · {Path.GetFileName(x.FilePath)}",
            MediaPath = x.FilePath,
            SeasonNumber = x.SeasonNumber,
            EpisodeNumber = x.EpisodeNumber,
            SearchTitle = x.SeriesTitle,
            MediaFileName = Path.GetFileName(x.FilePath),
            FileSizeBytes = x.SizeBytes,
            Resolution = x.Resolution ?? ""
        }));

        return result.OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<IReadOnlyList<SubtitleManagerRow>> GetSubtitleRowsAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movieRows = await db.SubtitleTracks.AsNoTracking()
            .Select(x => new SubtitleManagerRow
            {
                MediaKind = "Movie",
                TrackId = x.Id,
                MediaFileId = x.MovieFileId,
                Owner = x.MovieFile!.Movie!.TitleLocalized ?? x.MovieFile.Movie.TitleOriginal,
                LanguageCode = x.LanguageCode,
                Label = x.Label ?? "",
                FilePath = x.FilePath,
                IsDefault = x.IsDefault,
                IsForced = x.IsForced,
                IsExternal = true,
                Codec = ""
            }).ToListAsync(ct);

        var episodeRows = await db.EpisodeSubtitleTracks.AsNoTracking()
            .Select(x => new SubtitleManagerRow
            {
                MediaKind = "Episode",
                TrackId = x.Id,
                MediaFileId = x.EpisodeFileId,
                Owner = (x.EpisodeFile!.Episode!.Season!.TvSeries!.TitleLocalized ??
                         x.EpisodeFile.Episode.Season.TvSeries.TitleOriginal) +
                        $" · S{x.EpisodeFile.Episode.Season.SeasonNumber:00}E{x.EpisodeFile.Episode.EpisodeNumber:00}" +
                        (string.IsNullOrWhiteSpace(x.EpisodeFile.Episode.Name)
                            ? "" : $" · {x.EpisodeFile.Episode.Name}"),
                LanguageCode = x.LanguageCode,
                Label = x.Label ?? "",
                FilePath = x.FilePath ?? "",
                IsDefault = x.IsDefault,
                IsForced = x.IsForced,
                IsExternal = x.IsExternal,
                Codec = x.Codec ?? ""
            }).ToListAsync(ct);

        var rows = movieRows.Concat(episodeRows).ToList();
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.Codec))
                row.Codec = Path.GetExtension(row.FilePath);
            row.Availability = !row.IsExternal ? "Embedded track" :
                string.IsNullOrWhiteSpace(row.FilePath) || !File.Exists(row.FilePath)
                    ? "Missing" : "Available";
        }

        return rows.OrderBy(x => x.Owner, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.MediaKind).ThenBy(x => x.LanguageCode).ToList();
    }

    public async Task AttachExternalSubtitleAsync(
        string mediaKind, int mediaFileId, string subtitlePath, string languageCode,
        string? label, bool setAsDefault, CancellationToken ct = default)
    {
        if (mediaFileId <= 0) throw new ArgumentOutOfRangeException(nameof(mediaFileId));
        if (string.IsNullOrWhiteSpace(subtitlePath))
            throw new ArgumentException("Select a subtitle file.", nameof(subtitlePath));

        var fullPath = Path.GetFullPath(subtitlePath);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("Subtitle file was not found.", fullPath);
        if (!SupportedExtensions.Contains(Path.GetExtension(fullPath)))
            throw new InvalidOperationException("Supported subtitle formats: SRT, VTT, ASS, SSA, SUB and TXT.");

        languageCode = NormalizeLanguage(languageCode);
        await using var db = DatabaseBootstrapper.CreateContext();

        if (mediaKind == "Movie")
        {
            if (!await db.MovieFiles.AnyAsync(x => x.Id == mediaFileId, ct))
                throw new KeyNotFoundException("The selected movie file version no longer exists.");

            var duplicate = await db.SubtitleTracks.AnyAsync(x =>
                x.MovieFileId == mediaFileId && x.FilePath == fullPath, ct);
            if (duplicate) throw new InvalidOperationException("This subtitle is already linked to the selected movie version.");

            if (setAsDefault)
            {
                var existing = await db.SubtitleTracks.Where(x => x.MovieFileId == mediaFileId)
                    .ToListAsync(ct);
                foreach (var item in existing) item.IsDefault = false;
            }

            db.SubtitleTracks.Add(new SubtitleTrack
            {
                MovieFileId = mediaFileId,
                FilePath = fullPath,
                LanguageCode = languageCode,
                Label = string.IsNullOrWhiteSpace(label) ? Path.GetFileNameWithoutExtension(fullPath) : label.Trim(),
                IsDefault = setAsDefault
            });
        }
        else if (mediaKind == "Episode")
        {
            if (!await db.EpisodeFiles.AnyAsync(x => x.Id == mediaFileId, ct))
                throw new KeyNotFoundException("The selected episode file version no longer exists.");

            var duplicate = await db.EpisodeSubtitleTracks.AnyAsync(x =>
                x.EpisodeFileId == mediaFileId && x.IsExternal && x.FilePath == fullPath, ct);
            if (duplicate) throw new InvalidOperationException("This subtitle is already linked to the selected episode version.");

            if (setAsDefault)
            {
                var existing = await db.EpisodeSubtitleTracks.Where(x => x.EpisodeFileId == mediaFileId)
                    .ToListAsync(ct);
                foreach (var item in existing) item.IsDefault = false;
            }

            db.EpisodeSubtitleTracks.Add(new EpisodeSubtitleTrack
            {
                EpisodeFileId = mediaFileId,
                FilePath = fullPath,
                LanguageCode = languageCode,
                Label = string.IsNullOrWhiteSpace(label) ? Path.GetFileNameWithoutExtension(fullPath) : label.Trim(),
                Codec = Path.GetExtension(fullPath).TrimStart('.').ToLowerInvariant(),
                IsExternal = true,
                IsDefault = setAsDefault
            });
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(mediaKind), "Media kind must be Movie or Episode.");
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task SetDefaultAsync(string mediaKind, int trackId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        if (mediaKind == "Movie")
        {
            var selected = await db.SubtitleTracks.FirstOrDefaultAsync(x => x.Id == trackId, ct)
                ?? throw new KeyNotFoundException("Subtitle track was not found.");
            var tracks = await db.SubtitleTracks.Where(x => x.MovieFileId == selected.MovieFileId)
                .ToListAsync(ct);
            foreach (var track in tracks) track.IsDefault = track.Id == trackId;
        }
        else if (mediaKind == "Episode")
        {
            var selected = await db.EpisodeSubtitleTracks.FirstOrDefaultAsync(x => x.Id == trackId, ct)
                ?? throw new KeyNotFoundException("Subtitle track was not found.");
            var tracks = await db.EpisodeSubtitleTracks.Where(x => x.EpisodeFileId == selected.EpisodeFileId)
                .ToListAsync(ct);
            foreach (var track in tracks) track.IsDefault = track.Id == trackId;
        }
        else throw new ArgumentOutOfRangeException(nameof(mediaKind));

        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateLanguageAsync(string mediaKind, int trackId, string languageCode,
        CancellationToken ct = default)
    {
        var language = NormalizeLanguage(languageCode);
        await using var db = DatabaseBootstrapper.CreateContext();
        if (mediaKind == "Movie")
        {
            var track = await db.SubtitleTracks.FirstOrDefaultAsync(x => x.Id == trackId, ct)
                ?? throw new KeyNotFoundException("Subtitle track was not found.");
            track.LanguageCode = language;
        }
        else if (mediaKind == "Episode")
        {
            var track = await db.EpisodeSubtitleTracks.FirstOrDefaultAsync(x => x.Id == trackId, ct)
                ?? throw new KeyNotFoundException("Subtitle track was not found.");
            track.LanguageCode = language;
        }
        else throw new ArgumentOutOfRangeException(nameof(mediaKind));

        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveLinkAsync(string mediaKind, int trackId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        if (mediaKind == "Movie")
        {
            var track = await db.SubtitleTracks.FirstOrDefaultAsync(x => x.Id == trackId, ct)
                ?? throw new KeyNotFoundException("Subtitle track was not found.");
            db.SubtitleTracks.Remove(track);
        }
        else if (mediaKind == "Episode")
        {
            var track = await db.EpisodeSubtitleTracks.FirstOrDefaultAsync(x => x.Id == trackId, ct)
                ?? throw new KeyNotFoundException("Subtitle track was not found.");
            if (!track.IsExternal)
                throw new InvalidOperationException("Embedded subtitle streams cannot be unlinked as external files.");
            db.EpisodeSubtitleTracks.Remove(track);
        }
        else throw new ArgumentOutOfRangeException(nameof(mediaKind));

        // Intentionally remove only the database link, never the user's subtitle file.
        await db.SaveChangesAsync(ct);
    }


    public async Task<string> SaveDownloadedAndAttachAsync(
        string mediaKind, int mediaFileId, byte[] content, string fileName,
        string languageCode, CancellationToken ct = default)
    {
        if (content is null || content.Length == 0)
            throw new ArgumentException("Downloaded subtitle content is empty.", nameof(content));
        var safeName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "downloaded-subtitle.srt";

        var directory = Path.Combine(DatabaseBootstrapper.DataDirectory, "Subtitles", "Online");
        Directory.CreateDirectory(directory);
        var destination = Path.Combine(directory, safeName);
        if (File.Exists(destination))
        {
            var stem = Path.GetFileNameWithoutExtension(safeName);
            var extension = Path.GetExtension(safeName);
            destination = Path.Combine(directory, $"{stem}-{Guid.NewGuid():N}{extension}");
        }

        await File.WriteAllBytesAsync(destination, content, ct);
        try
        {
            await AttachExternalSubtitleAsync(mediaKind, mediaFileId, destination,
                languageCode, Path.GetFileNameWithoutExtension(destination), false, ct);
            return destination;
        }
        catch
        {
            try { File.Delete(destination); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    public async Task<string> ReadPreviewAsync(string path, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new FileNotFoundException("Subtitle file is not available.", path);

        const int maxBytes = 256 * 1024;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[Math.Min(maxBytes, (int)Math.Min(stream.Length, maxBytes))];
        var read = await stream.ReadAsync(buffer.AsMemory(), ct);
        using var memory = new MemoryStream(buffer, 0, read);
        using var reader = new StreamReader(memory, System.Text.Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true);
        var content = await reader.ReadToEndAsync(ct);
        if (content.Length > 18000) content = content[..18000] + Environment.NewLine + "… preview truncated …";
        return content;
    }

    private static string NormalizeLanguage(string? value)
    {
        var language = (value ?? "und").Trim().ToLowerInvariant();
        if (language.Length == 0) return "und";
        return language switch
        {
            "fa-ir" or "per" or "persian" or "farsi" => "fa",
            "en-us" or "en-gb" or "eng" or "english" => "en",
            "ara" or "arabic" => "ar",
            "undetermined" => "und",
            _ => language.Length <= 12 ? language : "und"
        };
    }
}
