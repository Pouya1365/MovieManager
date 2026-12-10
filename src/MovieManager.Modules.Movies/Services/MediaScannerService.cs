using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Sync;
using MovieManager.Modules.Movies.Models;

namespace MovieManager.Modules.Movies.Services;

public sealed class MediaScannerService
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".webm", ".mpg", ".mpeg", ".ts", ".m2ts"
    };

    public async Task<IReadOnlyList<ScannedMediaFile>> ScanFolderAsync(
        string folder, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException("Selected folder does not exist.");

        // Walk folders one at a time so one protected/unavailable directory cannot
        // abort the entire scan. Do not follow reparse points (junctions/symlinks),
        // which can create loops or unexpectedly leave the selected library root.
        var files = EnumerateVideoFilesSafely(folder, progress, ct);

        await using var db = DatabaseBootstrapper.CreateContext();
        var registeredPaths = await db.MovieFiles.AsNoTracking()
            .Select(x => x.FilePath).ToListAsync(ct);
        var registered = new HashSet<string>(registeredPaths, StringComparer.OrdinalIgnoreCase);
        var movies = await db.Movies.AsNoTracking()
            .Select(x => new ScannerMovieChoice(x.Id,
                x.TitleLocalized == null || x.TitleLocalized == "" ? x.TitleOriginal : x.TitleLocalized,
                x.TitleOriginal, x.ReleaseYear, x.ImdbId, x.TmdbId))
            .ToListAsync(ct);

        var results = new List<ScannedMediaFile>(files.Count);
        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var path = files[i];
            progress?.Report($"Analyzing {i + 1} of {files.Count}: {Path.GetFileName(path)}");

            var info = await ProbeAsync(path, ct);
            var file = new FileInfo(path);
            var parsed = ParseFileName(Path.GetFileNameWithoutExtension(path));
            var subtitles = FindSidecarSubtitles(path);
            var ranked = RankMovies(parsed, movies);
            var best = ranked.FirstOrDefault();
            results.Add(new ScannedMediaFile
            {
                FilePath = path,
                SizeBytes = file.Length,
                Container = info.Container ?? Path.GetExtension(path).TrimStart('.').ToUpperInvariant(),
                Resolution = info.Resolution,
                VideoCodec = info.VideoCodec,
                AudioCodec = info.AudioCodec,
                DurationMinutes = info.DurationMinutes,
                DynamicRange = info.DynamicRange,
                ParsedTitle = parsed.Title,
                ParsedYear = parsed.Year,
                ParsedImdbId = parsed.ImdbId,
                ParsedTmdbId = parsed.TmdbId,
                DetectedVersion = DetectVersion(Path.GetFileNameWithoutExtension(path)),
                SubtitleFiles = subtitles,
                SubtitleSummary = subtitles.Count == 0 ? "No sidecar subtitle" : $"{subtitles.Count} subtitle(s)",
                MovieOptions = ranked.Select(x => x.Movie).ToList(),
                MatchedMovieId = best is not null && best.MatchScore >= 78 ? best.Movie.Id : null,
                MatchedMovieTitle = best is not null && best.MatchScore >= 78 ? best.Movie.DisplayTitle : null,
                MatchScore = best?.MatchScore ?? 0,
                IsAlreadyImported = registered.Contains(path),
                ScanStatus = registered.Contains(path) ? "Already in library" :
                    info.ProbeSucceeded ? "Analyzed" : "Basic scan (ffprobe unavailable)"
            });
        }
        foreach (var group in results.Where(x => !x.IsAlreadyImported && !string.IsNullOrWhiteSpace(x.ParsedTitle))
                     .GroupBy(x => NormalizeTitle(x.ParsedTitle) + "|" + (x.ParsedYear?.ToString() ?? ""), StringComparer.Ordinal)
                     .Where(x => x.Count() > 1))
        {
            foreach (var duplicate in group)
                duplicate.DuplicateWarning = $"Possible duplicate ({group.Count()})";
        }

        return results;
    }



    private static readonly HashSet<string> SkippedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System Volume Information",
        "$RECYCLE.BIN",
        "$Recycle.Bin",
        "Recovery",
        "Config.Msi"
    };

    private static List<string> EnumerateVideoFilesSafely(
        string root, IProgress<string>? progress, CancellationToken ct)
    {
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(root));
        var skipped = 0;

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = pending.Pop();

            IEnumerable<string> currentFiles;
            try
            {
                currentFiles = Directory.EnumerateFiles(current);
                foreach (var file in currentFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (VideoExtensions.Contains(Path.GetExtension(file)))
                            files.Add(file);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        skipped++;
                        progress?.Report($"Skipped inaccessible file: {file}");
                    }
                    catch (IOException)
                    {
                        skipped++;
                        progress?.Report($"Skipped unavailable file: {file}");
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                skipped++;
                progress?.Report($"Skipped protected folder: {current}");
                continue;
            }
            catch (IOException)
            {
                skipped++;
                progress?.Report($"Skipped unavailable folder: {current}");
                continue;
            }
            catch (System.Security.SecurityException)
            {
                skipped++;
                progress?.Report($"Skipped restricted folder: {current}");
                continue;
            }

            try
            {
                foreach (var child in Directory.EnumerateDirectories(current))
                {
                    ct.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(child.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (SkippedDirectoryNames.Contains(name))
                    {
                        skipped++;
                        progress?.Report($"Skipped Windows system folder: {child}");
                        continue;
                    }

                    try
                    {
                        // Avoid following junctions and symbolic links outside the selected root.
                        if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0)
                        {
                            skipped++;
                            progress?.Report($"Skipped linked folder: {child}");
                            continue;
                        }
                        pending.Push(child);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        skipped++;
                        progress?.Report($"Skipped inaccessible folder: {child}");
                    }
                    catch (IOException)
                    {
                        skipped++;
                        progress?.Report($"Skipped unavailable folder: {child}");
                    }
                    catch (System.Security.SecurityException)
                    {
                        skipped++;
                        progress?.Report($"Skipped restricted folder: {child}");
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                skipped++;
                progress?.Report($"Could not list subfolders of: {current}");
            }
            catch (IOException)
            {
                skipped++;
                progress?.Report($"Could not list subfolders of: {current}");
            }
            catch (System.Security.SecurityException)
            {
                skipped++;
                progress?.Report($"Could not list restricted subfolders of: {current}");
            }
        }

        progress?.Report($"Folder discovery complete: {files.Count} video file(s), {skipped} inaccessible/system/link item(s) skipped.");
        return files;
    }

    public async Task<int> ImportMatchedFilesAsync(
        IEnumerable<ScannedMediaFile> selected, CancellationToken ct = default)
    {
        var items = selected.Where(x => !x.IsAlreadyImported && x.MatchedMovieId.HasValue).ToList();
        if (items.Count == 0) return 0;

        await using var db = DatabaseBootstrapper.CreateContext();
        var movieIds = items.Select(x => x.MatchedMovieId!.Value).Distinct().ToList();
        var movies = await db.Movies.Where(x => movieIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var existingPaths = await db.MovieFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct);
        var known = new HashSet<string>(existingPaths, StringComparer.OrdinalIgnoreCase);
        var added = 0;

        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            if (!movies.TryGetValue(item.MatchedMovieId!.Value, out var movie) ||
                !File.Exists(item.FilePath) || !known.Add(item.FilePath))
                continue;

            var movieFile = new MovieFile
            {
                MovieId = movie.Id,
                FilePath = item.FilePath,
                SizeBytes = item.SizeBytes,
                Container = item.Container,
                Resolution = item.Resolution,
                VideoCodec = item.VideoCodec,
                AudioCodec = item.AudioCodec,
                LastScannedUtc = DateTime.UtcNow
            };
            db.MovieFiles.Add(movieFile);
            await db.SaveChangesAsync(ct);

            // Register sidecar subtitles without moving the user's files.
            foreach (var subtitlePath in item.SubtitleFiles.Where(File.Exists))
            {
                var language = DetectSubtitleLanguage(Path.GetFileNameWithoutExtension(subtitlePath));
                var alreadyLinked = await db.SubtitleTracks.AnyAsync(x =>
                    x.MovieFileId == movieFile.Id && x.FilePath == subtitlePath, ct);
                if (!alreadyLinked)
                {
                    db.SubtitleTracks.Add(new SubtitleTrack
                    {
                        MovieFileId = movieFile.Id,
                        LanguageCode = language,
                        Label = Path.GetFileNameWithoutExtension(subtitlePath),
                        FilePath = subtitlePath
                    });
                }
            }

            if (!string.IsNullOrWhiteSpace(item.DetectedVersion))
            {
                var version = await db.MovieVersions.FirstOrDefaultAsync(x =>
                    x.MovieId == movie.Id && x.Label == item.DetectedVersion, ct);
                if (version is null)
                {
                    version = new MovieVersion
                    {
                        MovieId = movie.Id,
                        Label = item.DetectedVersion,
                        Resolution = item.Resolution,
                        VideoCodec = item.VideoCodec,
                        DynamicRange = item.DynamicRange
                    };
                    db.MovieVersions.Add(version);
                    await db.SaveChangesAsync(ct);
                }
                movieFile.MovieVersionId = version.Id;
            }

            movie.UpdatedUtc = DateTime.UtcNow;
            db.SyncStates.Add(new SyncState
            {
                EntityName = nameof(Movie),
                LocalEntityId = movie.Id.ToString(CultureInfo.InvariantCulture),
                ChangeType = "Upsert"
            });
            added++;
        }

        await db.SaveChangesAsync(ct);
        return added;
    }


    public async Task<int> ImportAsNewMoviesAsync(
        IEnumerable<ScannedMediaFile> selected, CancellationToken ct = default)
    {
        var items = selected.Where(x => !x.IsAlreadyImported && !x.MatchedMovieId.HasValue &&
            !string.IsNullOrWhiteSpace(x.ParsedTitle) && File.Exists(x.FilePath)).ToList();
        if (items.Count == 0) return 0;

        await using var db = DatabaseBootstrapper.CreateContext();
        var added = 0;
        var knownPaths = new HashSet<string>(
            await db.MovieFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct),
            StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(item.FilePath);
            if (!knownPaths.Add(path)) continue;

            var title = item.ParsedTitle.Trim();
            Movie? existing = null;
            if (!string.IsNullOrWhiteSpace(item.ParsedImdbId))
                existing = await db.Movies.FirstOrDefaultAsync(
                    x => x.ImdbId == item.ParsedImdbId, ct);
            if (existing is null && item.ParsedTmdbId.HasValue)
                existing = await db.Movies.FirstOrDefaultAsync(
                    x => x.TmdbId == item.ParsedTmdbId.Value, ct);
            existing ??= await db.Movies.FirstOrDefaultAsync(x =>
                x.TitleOriginal.ToLower() == title.ToLower() &&
                x.ReleaseYear == item.ParsedYear, ct);

            Movie movie;
            if (existing is not null)
            {
                movie = existing;
            }
            else
            {
                movie = new Movie
                {
                    TitleOriginal = title,
                    ReleaseYear = item.ParsedYear,
                    ImdbId = item.ParsedImdbId,
                    TmdbId = item.ParsedTmdbId,
                    WatchStatus = "PlanToWatch",
                    CreatedUtc = DateTime.UtcNow,
                    UpdatedUtc = DateTime.UtcNow
                };
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                db.Movies.Add(movie);
                await db.SaveChangesAsync(ct);
                await SyncDomainJournal.RecordAsync(db, "Movie", SyncDomainJournal.MovieKey(movie),
                    "Upsert", SyncDomainJournal.Snapshot(movie), ct);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }

            var info = new FileInfo(path);
            var movieFile = new MovieFile
            {
                MovieId = movie.Id,
                FilePath = path,
                SizeBytes = info.Length,
                Container = item.Container,
                Resolution = item.Resolution,
                VideoCodec = item.VideoCodec,
                AudioCodec = item.AudioCodec,
                LastScannedUtc = DateTime.UtcNow
            };
            db.MovieFiles.Add(movieFile);
            await db.SaveChangesAsync(ct);

            foreach (var subtitlePath in item.SubtitleFiles.Where(File.Exists))
            {
                var language = DetectSubtitleLanguage(Path.GetFileNameWithoutExtension(subtitlePath));
                db.SubtitleTracks.Add(new SubtitleTrack
                {
                    MovieFileId = movieFile.Id,
                    LanguageCode = language,
                    Label = Path.GetFileNameWithoutExtension(subtitlePath),
                    FilePath = subtitlePath
                });
            }

            if (!string.IsNullOrWhiteSpace(item.DetectedVersion))
            {
                var version = await db.MovieVersions.FirstOrDefaultAsync(x =>
                    x.MovieId == movie.Id && x.Label == item.DetectedVersion, ct);
                if (version is null)
                {
                    version = new MovieVersion
                    {
                        MovieId = movie.Id,
                        Label = item.DetectedVersion,
                        Resolution = item.Resolution,
                        VideoCodec = item.VideoCodec,
                        DynamicRange = item.DynamicRange
                    };
                    db.MovieVersions.Add(version);
                    await db.SaveChangesAsync(ct);
                }
                movieFile.MovieVersionId = version.Id;
            }

            db.SyncStates.Add(new SyncState
            {
                EntityName = nameof(Movie),
                LocalEntityId = movie.Id.ToString(CultureInfo.InvariantCulture),
                ChangeType = "Upsert"
            });
            added++;
        }

        await db.SaveChangesAsync(ct);
        return added;
    }

    private static ParsedFileName ParseFileName(string fileName)
    {
        var imdbMatch = Regex.Match(fileName, @"(?i)\b(tt\d{7,10})\b");
        var tmdbMatch = Regex.Match(fileName, @"(?i)\b(?:tmdb|tmdbid)[ _-]?(\d+)\b");
        var imdbId = imdbMatch.Success ? imdbMatch.Value.ToLowerInvariant() : null;
        int? tmdbId = tmdbMatch.Success && int.TryParse(tmdbMatch.Groups[1].Value, out var parsedTmdb)
            ? parsedTmdb : null;

        var normalized = fileName.Replace('_', ' ').Replace('.', ' ');
        if (imdbMatch.Success) normalized = normalized.Replace(imdbMatch.Value, "", StringComparison.OrdinalIgnoreCase);
        if (tmdbMatch.Success) normalized = normalized.Replace(tmdbMatch.Value, "", StringComparison.OrdinalIgnoreCase);
        var yearMatch = Regex.Match(normalized, @"(?<!\d)(19\d{2}|20\d{2})(?!\d)");
        int? year = yearMatch.Success && int.TryParse(yearMatch.Value, out var parsedYear)
            ? parsedYear : null;
        if (yearMatch.Success) normalized = normalized[..yearMatch.Index];

        normalized = Regex.Replace(normalized,
            @"(?i)\b(2160p|1080p|720p|480p|4k|uhd|bluray|blu[\s-]?ray|brrip|bdrip|web[\s-]?dl|web[\s-]?rip|hdtv|hdr10\+?|hdr|dv|dovi|dolby[\s-]?vision|remux|x264|x265|h264|h265|hevc|av1|10bit|8bit|proper|repack|limited|extended|directors[\s-]?cut|theatrical|aac|dts|dts[\s-]?hd|truehd|atmos|ddp?\d?\.?\d?|yify|yts)\b.*$",
            "", RegexOptions.IgnoreCase);
        normalized = Regex.Replace(normalized, @"[\[\](){}]", " ");
        normalized = Regex.Replace(normalized, @"\s+", " ").Trim(' ', '-', '_');
        return new ParsedFileName(normalized, year, imdbId, tmdbId);
    }

    private static List<RankedMovie> RankMovies(
        ParsedFileName parsed, List<ScannerMovieChoice> movies) =>
        movies.Select(movie =>
        {
            var idMatch = (!string.IsNullOrWhiteSpace(parsed.ImdbId) &&
                           parsed.ImdbId.Equals(movie.ImdbId, StringComparison.OrdinalIgnoreCase)) ||
                          (parsed.TmdbId.HasValue && parsed.TmdbId == movie.TmdbId);
            var score = idMatch ? 100 :
                Math.Max(Similarity(parsed.Title, movie.Title), Similarity(parsed.Title, movie.OriginalTitle));
            if (!idMatch && parsed.Year.HasValue && movie.ReleaseYear.HasValue)
                score = Math.Max(0, score + (parsed.Year.Value == movie.ReleaseYear.Value ? 12 : -18));
            return new RankedMovie(movie, Math.Clamp(score, 0, 100));
        }).OrderByDescending(x => x.MatchScore).Take(5).ToList();

    private static int Similarity(string left, string right)
    {
        var a = NormalizeTitle(left);
        var b = NormalizeTitle(right);
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 88;
        if (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal))
            return 76;
        var distance = Levenshtein(a, b);
        return (int)Math.Round(100d * (1d - (double)distance / Math.Max(a.Length, b.Length)));
    }

    private static string NormalizeTitle(string value) =>
        Regex.Replace(value.ToLowerInvariant(), @"[^\p{L}\p{Nd}]", "");

    private static int Levenshtein(string a, string b)
    {
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        var current = new int[b.Length + 1];
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }

    private static List<string> FindSidecarSubtitles(string videoPath)
    {
        var directory = Path.GetDirectoryName(videoPath);
        var stem = Path.GetFileNameWithoutExtension(videoPath);
        if (directory is null || !Directory.Exists(directory)) return [];
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".srt", ".ass", ".ssa", ".sub", ".vtt" };
        return Directory.EnumerateFiles(directory, stem + ".*")
            .Where(x => extensions.Contains(Path.GetExtension(x)))
            .ToList();
    }

    private static string DetectSubtitleLanguage(string name)
    {
        var value = name.ToLowerInvariant();
        if (Regex.IsMatch(value, @"(^|[ ._-])(fa|per|farsi|persian)([ ._-]|$)")) return "fa";
        if (Regex.IsMatch(value, @"(^|[ ._-])(en|eng|english)([ ._-]|$)")) return "en";
        if (Regex.IsMatch(value, @"(^|[ ._-])(de|ger|german)([ ._-]|$)")) return "de";
        if (Regex.IsMatch(value, @"(^|[ ._-])(fr|fre|french)([ ._-]|$)")) return "fr";
        if (Regex.IsMatch(value, @"(^|[ ._-])(ar|ara|arabic)([ ._-]|$)")) return "ar";
        return "und";
    }

    private static string? DetectVersion(string fileName)
    {
        var value = fileName.ToLowerInvariant();
        if (value.Contains("remux")) return "REMUX";
        if (value.Contains("bluray") || value.Contains("blu-ray") || value.Contains("bdrip")) return "BluRay";
        if (value.Contains("web-dl") || value.Contains("webdl")) return "WEB-DL";
        if (value.Contains("webrip")) return "WEBRip";
        if (value.Contains("hdtv")) return "HDTV";
        if (value.Contains("directors") || value.Contains("director's")) return "Director's Cut";
        if (value.Contains("extended")) return "Extended Edition";
        if (value.Contains("theatrical")) return "Theatrical";
        return null;
    }

    private sealed record ParsedFileName(string Title, int? Year, string? ImdbId, int? TmdbId);
    private sealed record RankedMovie(ScannerMovieChoice Movie, int MatchScore);

    private static async Task<ProbeResult> ProbeAsync(string path, CancellationToken ct)
    {
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = "ffprobe",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            start.ArgumentList.Add("-v");
            start.ArgumentList.Add("error");
            start.ArgumentList.Add("-show_streams");
            start.ArgumentList.Add("-show_format");
            start.ArgumentList.Add("-of");
            start.ArgumentList.Add("json");
            start.ArgumentList.Add(path);

            using var process = new Process { StartInfo = start };
            if (!process.Start()) return new ProbeResult();
            var outputTask = process.StandardOutput.ReadToEndAsync(ct);
            var errorTask = process.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            await process.WaitForExitAsync(timeout.Token);
            var json = await outputTask;
            _ = await errorTask;
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(json)) return new ProbeResult();

            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var streams = root.TryGetProperty("streams", out var s) && s.ValueKind == JsonValueKind.Array
                ? s.EnumerateArray().ToList() : [];

            var video = streams.FirstOrDefault(x => GetString(x, "codec_type") == "video");
            var audio = streams.FirstOrDefault(x => GetString(x, "codec_type") == "audio");
            var width = GetInt(video, "width");
            var height = GetInt(video, "height");
            var duration = GetDouble(root.TryGetProperty("format", out var f) ? f : default, "duration");
            var pix = GetString(video, "pix_fmt") ?? "";
            var transfer = GetString(video, "color_transfer") ?? "";
            var hdr = transfer.Contains("smpte2084", StringComparison.OrdinalIgnoreCase) ? "HDR10" :
                transfer.Contains("arib-std-b67", StringComparison.OrdinalIgnoreCase) ? "HLG" :
                pix.Contains("12", StringComparison.OrdinalIgnoreCase) ? "12-bit" : null;

            return new ProbeResult
            {
                ProbeSucceeded = true,
                Container = GetString(root.TryGetProperty("format", out var format) ? format : default, "format_name")?
                    .Split(',').FirstOrDefault()?.ToUpperInvariant(),
                Resolution = width.HasValue && height.HasValue ? $"{width}×{height}" : null,
                VideoCodec = GetString(video, "codec_name")?.ToUpperInvariant(),
                AudioCodec = GetString(audio, "codec_name")?.ToUpperInvariant(),
                DurationMinutes = duration.HasValue ? (int)Math.Round(duration.Value / 60d) : null,
                DynamicRange = hdr
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new ProbeResult(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or
                                   JsonException or IOException or UnauthorizedAccessException)
        { return new ProbeResult(); }
    }

    private static string? GetString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static int? GetInt(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) &&
        value.TryGetInt32(out var result) ? result : null;

    private static double? GetDouble(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) &&
        double.TryParse(value.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var result)
            ? result : null;

    private sealed class ProbeResult
    {
        public bool ProbeSucceeded { get; init; }
        public string? Container { get; init; }
        public string? Resolution { get; init; }
        public string? VideoCodec { get; init; }
        public string? AudioCodec { get; init; }
        public int? DurationMinutes { get; init; }
        public string? DynamicRange { get; init; }
    }
}
