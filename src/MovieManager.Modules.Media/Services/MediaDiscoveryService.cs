using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

public sealed class MediaDiscoveryService
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".webm", ".mpg", ".mpeg", ".ts", ".m2ts"
    };
    private static readonly Regex EpisodePattern = new(
        @"(?i)(?<title>.*?)[ ._\-]+S(?<season>\d{1,2})[ ._\-]*E(?<episode>\d{1,3})(?:[ ._\-]*E\d{1,3})?",
        RegexOptions.Compiled);
    private static readonly Regex YearPattern = new(@"(?<!\d)(?<year>19\d{2}|20\d{2})(?!\d)",
        RegexOptions.Compiled);

    public async Task<MediaDiscoveryReport> DiscoverAsync(
        string ffprobePath, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var roots = await db.LibraryRoots.AsNoTracking().Where(x => x.IsEnabled)
            .Select(x => x.Path).ToListAsync(ct);
        if (roots.Count == 0)
            throw new InvalidOperationException("No enabled library folders are configured. Add a folder in Library Management first.");

        var movies = await db.Movies.AsNoTracking().ToListAsync(ct);
        var episodes = await db.Episodes.AsNoTracking()
            .Include(x => x.Season).ThenInclude(x => x!.TvSeries).ToListAsync(ct);
        var existingMoviePaths = (await db.MovieFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingEpisodePaths = (await db.EpisodeFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var files = EnumerateFiles(roots, ct)
            .Where(x => !existingMoviePaths.Contains(x) && !existingEpisodePaths.Contains(x))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var rows = new List<MediaDiscoveryRow>();

        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var path = files[i];
            progress?.Report($"Analyzing {i + 1}/{files.Count}: {Path.GetFileName(path)}");
            var parsed = ParseFileName(Path.GetFileNameWithoutExtension(path));
            var probe = await ProbeAsync(ffprobePath, path, ct);
            var match = parsed.SeasonNumber.HasValue
                ? MatchEpisode(parsed, episodes)
                : MatchMovie(parsed, movies);
            var originalLanguage = match.MovieId is int matchedMovieId
                ? movies.FirstOrDefault(x => x.Id == matchedMovieId)?.OriginalLanguage
                : match.EpisodeId is int matchedEpisodeId
                    ? episodes.FirstOrDefault(x => x.Id == matchedEpisodeId)?.Season?.TvSeries?.OriginalLanguage
                    : null;
            var dubbedCandidate = IsPersianDubCandidate(probe.Audio, originalLanguage);
            var version = ParseVersion(Path.GetFileNameWithoutExtension(path));

            var row = new MediaDiscoveryRow
            {
                FilePath = path,
                MediaType = parsed.SeasonNumber.HasValue ? "Series episode" : "Movie",
                ParsedTitle = parsed.Title,
                ParsedYear = parsed.Year,
                SeasonNumber = parsed.SeasonNumber,
                EpisodeNumber = parsed.EpisodeNumber,
                MovieId = match.MovieId,
                EpisodeId = match.EpisodeId,
                MatchedTitle = match.Title,
                MatchScore = match.Score,
                MatchReason = match.Reason,
                Resolution = probe.Resolution,
                VideoCodec = probe.VideoCodec,
                AudioSummary = string.Join(", ", probe.Audio.Select(x => $"{x.Language}:{x.Codec}")),
                SubtitleSummary = string.Join(", ", probe.Subtitles.Select(x => x.Language)),
                AudioTracks = probe.Audio.Select(x => new DiscoveredTrack(
                    x.Index, x.Language, x.Codec, IsDubLanguage(x.Language, originalLanguage))).ToList(),
                SubtitleTracks = probe.Subtitles.Select(x => new DiscoveredTrack(
                    x.Index, x.Language, x.Codec)).ToList(),
                DynamicRange = probe.DynamicRange,
                VersionLabel = version.Label,
                Edition = version.Edition,
                QualityScore = CalculateQualityScore(probe),
                QualitySummary = BuildQualitySummary(probe),
                IsDubbedCandidate = dubbedCandidate,
                SizeBytes = new FileInfo(path).Length,
                DurationMinutes = probe.DurationMinutes,
                Container = Path.GetExtension(path).TrimStart('.').ToLowerInvariant(),
                IsSelected = match.Score >= 85 && (match.MovieId.HasValue || match.EpisodeId.HasValue),
                Status = probe.Error is null ? "Ready" : $"Probe failed: {probe.Error}"
            };
            rows.Add(row);
        }

        return new MediaDiscoveryReport(files.Count,
            rows.Count(x => x.MovieId.HasValue), rows.Count(x => x.EpisodeId.HasValue),
            rows.Count(x => !x.MovieId.HasValue && !x.EpisodeId.HasValue), rows);
    }

    public async Task<(int Imported, int Skipped)> ImportSelectedAsync(
        IReadOnlyCollection<MediaDiscoveryRow> selected, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var imported = 0;
        var skipped = 0;
        var movieTrackJobs = new List<(MovieFile File, MediaDiscoveryRow Row)>();
        var episodeTrackJobs = new List<(EpisodeFile File, MediaDiscoveryRow Row)>();

        foreach (var row in selected)
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(row.FilePath) || string.IsNullOrWhiteSpace(row.Container))
            {
                skipped++;
                continue;
            }

            if (row.MovieId is int movieId)
            {
                if (await db.MovieFiles.AnyAsync(x => x.FilePath == row.FilePath, ct))
                {
                    skipped++;
                    continue;
                }

                var movie = await db.Movies.FirstOrDefaultAsync(x => x.Id == movieId, ct);
                if (movie is null) { skipped++; continue; }

                var version = await db.MovieVersions.FirstOrDefaultAsync(x =>
                    x.MovieId == movieId && x.Label == row.VersionLabel && x.Edition == row.Edition, ct);
                if (version is null)
                {
                    version = new MovieVersion
                    {
                        MovieId = movieId,
                        Label = row.VersionLabel,
                        Edition = row.Edition,
                        RuntimeMinutes = row.DurationMinutes,
                        Resolution = row.Resolution,
                        VideoCodec = row.VideoCodec,
                        DynamicRange = row.DynamicRange,
                        Notes = $"Detected by Media Intelligence · Technical score {row.QualityScore}/100"
                    };
                    db.MovieVersions.Add(version);
                    await db.SaveChangesAsync(ct);
                }

                var mediaFile = new MovieFile
                {
                    MovieId = movieId, MovieVersionId = version.Id, FilePath = Path.GetFullPath(row.FilePath),
                    SizeBytes = row.SizeBytes, Container = row.Container,
                    Resolution = row.Resolution, VideoCodec = row.VideoCodec,
                    AudioCodec = FirstCodec(row.AudioSummary), LastScannedUtc = DateTime.UtcNow
                };
                db.MovieFiles.Add(mediaFile);
                movieTrackJobs.Add((mediaFile, row));
                imported++;
            }
            else if (row.EpisodeId is int episodeId)
            {
                if (await db.EpisodeFiles.AnyAsync(x => x.FilePath == row.FilePath, ct))
                {
                    skipped++;
                    continue;
                }

                var episode = await db.Episodes.FirstOrDefaultAsync(x => x.Id == episodeId, ct);
                if (episode is null) { skipped++; continue; }

                var mediaFile = new EpisodeFile
                {
                    EpisodeId = episodeId, FilePath = Path.GetFullPath(row.FilePath),
                    SizeBytes = row.SizeBytes, Container = row.Container,
                    Resolution = row.Resolution, VideoCodec = row.VideoCodec,
                    AudioCodec = FirstCodec(row.AudioSummary), DurationMinutes = row.DurationMinutes,
                    DynamicRange = row.DynamicRange, VersionLabel = row.VersionLabel,
                    ImportedUtc = DateTime.UtcNow
                };
                db.EpisodeFiles.Add(mediaFile);
                episodeTrackJobs.Add((mediaFile, row));
                imported++;
            }
            else skipped++;
        }

        if (imported > 0)
        {
            await db.SaveChangesAsync(ct);
            foreach (var (file, row) in movieTrackJobs)
            {
                db.AudioTracks.AddRange(row.AudioTracks.Select(track => new AudioTrack
                {
                    MovieFileId = file.Id, LanguageCode = track.Language,
                    Label = $"{track.Language} · {track.Codec}", Codec = track.Codec,
                    IsDubbed = track.IsDubbedCandidate
                }));
            }
            foreach (var (file, row) in episodeTrackJobs)
            {
                db.EpisodeAudioTracks.AddRange(row.AudioTracks.Select(track => new EpisodeAudioTrack
                {
                    EpisodeFileId = file.Id, LanguageCode = track.Language,
                    Label = $"{track.Language} · {track.Codec}", Codec = track.Codec,
                    StreamIndex = track.StreamIndex, IsDubbed = track.IsDubbedCandidate
                }));
                db.EpisodeSubtitleTracks.AddRange(row.SubtitleTracks.Select(track => new EpisodeSubtitleTrack
                {
                    EpisodeFileId = file.Id, LanguageCode = track.Language,
                    Label = $"{track.Language} · {track.Codec}", Codec = track.Codec,
                    StreamIndex = track.StreamIndex, IsExternal = false
                }));
            }
            await db.SaveChangesAsync(ct);
        }
        return (imported, skipped);
    }

    private static string? FirstCodec(string summary)
    {
        var first = summary.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault();
        return first?.Split(':').LastOrDefault();
    }

    private static List<string> EnumerateFiles(IEnumerable<string> roots, CancellationToken ct)
    {
        var result = new List<string>();
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var current = pending.Pop();
                IEnumerable<string> entries;
                try { entries = Directory.EnumerateFileSystemEntries(current).ToList(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                foreach (var entry in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var attr = File.GetAttributes(entry);
                        if ((attr & FileAttributes.ReparsePoint) != 0) continue;
                        if ((attr & FileAttributes.Directory) != 0) pending.Push(entry);
                        else if (VideoExtensions.Contains(Path.GetExtension(entry))) result.Add(entry);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        return result;
    }

    private static ParsedName ParseFileName(string name)
    {
        var episode = EpisodePattern.Match(name);
        if (episode.Success)
        {
            var title = CleanTitle(episode.Groups["title"].Value);
            return new ParsedName(title, null,
                int.Parse(episode.Groups["season"].Value, CultureInfo.InvariantCulture),
                int.Parse(episode.Groups["episode"].Value, CultureInfo.InvariantCulture));
        }

        var yearMatch = YearPattern.Match(name);
        int? year = yearMatch.Success
            ? int.Parse(yearMatch.Groups["year"].Value, CultureInfo.InvariantCulture) : null;
        var rawTitle = yearMatch.Success ? name[..yearMatch.Index] : name;
        return new ParsedName(CleanTitle(rawTitle), year, null, null);
    }

    private static (string Label, string? Edition) ParseVersion(string fileName)
    {
        var patterns = new (string Pattern, string Label)[]
        {
            (@"(?i)\b(director'?s[ ._-]*cut|directorscut)\b", "Director's Cut"),
            (@"(?i)\b(extended[ ._-]*edition|extended[ ._-]*cut|extended)\b", "Extended"),
            (@"(?i)\b(unrated|uncensored)\b", "Unrated"),
            (@"(?i)\b(theatrical[ ._-]*(cut|edition)?)\b", "Theatrical"),
            (@"(?i)\b(remastered|restored)\b", "Remastered"),
            (@"(?i)\b(ultimate[ ._-]*edition)\b", "Ultimate Edition"),
            (@"(?i)\b(final[ ._-]*cut)\b", "Final Cut"),
            (@"(?i)\b(imax)\b", "IMAX")
        };
        foreach (var (pattern, label) in patterns)
            if (Regex.IsMatch(fileName, pattern))
                return (label, label);
        return ("Theatrical", null);
    }

    private static bool IsDubLanguage(string language, string? originalLanguage) =>
        language.Equals("fa", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(originalLanguage) &&
        !new[] { "fa", "fas", "per", "fa-ir" }
            .Contains(originalLanguage, StringComparer.OrdinalIgnoreCase);

    private static bool IsPersianDubCandidate(IEnumerable<TrackInfo> tracks, string? originalLanguage) =>
        tracks.Any(x => IsDubLanguage(x.Language, originalLanguage));

    private static int CalculateQualityScore(ProbeResult probe)
    {
        var score = probe.Resolution switch
        {
            "4K" => 48, "1440p" => 38, "1080p" => 30,
            "720p" => 20, "576p" => 12, "480p" => 6, _ => 0
        };
        if (probe.DynamicRange.Contains("HDR", StringComparison.OrdinalIgnoreCase) ||
            probe.DynamicRange.Contains("Dolby Vision", StringComparison.OrdinalIgnoreCase)) score += 12;
        if (probe.VideoCodec.Contains("av1", StringComparison.OrdinalIgnoreCase)) score += 10;
        else if (probe.VideoCodec.Contains("hevc", StringComparison.OrdinalIgnoreCase) ||
                 probe.VideoCodec.Contains("h265", StringComparison.OrdinalIgnoreCase)) score += 8;
        else if (probe.VideoCodec.Contains("h264", StringComparison.OrdinalIgnoreCase)) score += 5;
        if (probe.Bitrate is > 20_000_000) score += 8;
        else if (probe.Bitrate is > 8_000_000) score += 5;
        else if (probe.Bitrate is > 3_000_000) score += 2;
        if (probe.Audio.Any(x => x.Codec.Contains("truehd", StringComparison.OrdinalIgnoreCase) ||
                                 x.Codec.Contains("dts", StringComparison.OrdinalIgnoreCase))) score += 8;
        else if (probe.Audio.Any(x => x.Codec.Contains("aac", StringComparison.OrdinalIgnoreCase) ||
                                      x.Codec.Contains("ac3", StringComparison.OrdinalIgnoreCase))) score += 4;
        return Math.Clamp(score, 0, 100);
    }

    private static string BuildQualitySummary(ProbeResult probe) =>
        $"{probe.Resolution} · {probe.VideoCodec} · {probe.DynamicRange}";

    private static string CleanTitle(string value)
    {
        value = Regex.Replace(value, @"(?i)\b(2160p?|1080p?|720p?|480p?|WEB[- .]?DL|WEBRip|BluRay|BRRip|HDR10\+?|DV|HEVC|x265|x264|H\.?264|H\.?265|AAC|DTS|DDP?5?\.?1|Atmos|Proper|Remux)\b.*$", "");
        value = Regex.Replace(value, @"[._\-]+", " ");
        return Regex.Replace(value, @"\s+", " ").Trim(' ', '.', '-', '_');
    }

    private static (int? MovieId, int? EpisodeId, string? Title, int Score, string Reason)
        MatchMovie(ParsedName parsed, IReadOnlyList<Movie> movies)
    {
        var source = Normalize(parsed.Title);
        if (source.Length < 2) return (null, null, null, 0, "Filename title is too short.");
        var candidates = movies.Select(movie =>
        {
            var original = Normalize(movie.TitleOriginal);
            var localized = Normalize(movie.TitleLocalized ?? "");
            var score = Similarity(source, original);
            if (localized.Length > 0) score = Math.Max(score, Similarity(source, localized));
            var reason = score >= 95 ? "Near exact title match" : "Similar title";
            if (parsed.Year.HasValue && movie.ReleaseYear.HasValue)
            {
                if (parsed.Year == movie.ReleaseYear) { score = Math.Min(100, score + 5); reason += " + year"; }
                else if (Math.Abs(parsed.Year.Value - movie.ReleaseYear.Value) > 1) score -= 15;
            }
            return (Movie: movie, Score: Math.Clamp(score, 0, 100), Reason: reason);
        }).OrderByDescending(x => x.Score).ToList();

        if (candidates.Count == 0 || candidates[0].Score < 70 ||
            (candidates.Count > 1 && candidates[0].Score - candidates[1].Score < 8))
            return (null, null, null, candidates.FirstOrDefault().Score, "No unambiguous movie match.");
        var best = candidates[0];
        return (best.Movie.Id, null, best.Movie.TitleLocalized ?? best.Movie.TitleOriginal,
            best.Score, best.Reason);
    }

    private static (int? MovieId, int? EpisodeId, string? Title, int Score, string Reason)
        MatchEpisode(ParsedName parsed, IReadOnlyList<Episode> episodes)
    {
        var source = Normalize(parsed.Title);
        var candidates = episodes.Where(x =>
                x.Season?.SeasonNumber == parsed.SeasonNumber &&
                x.EpisodeNumber == parsed.EpisodeNumber)
            .Select(x =>
            {
                var seriesTitle = Normalize(x.Season?.TvSeries?.TitleOriginal ?? "");
                var localized = Normalize(x.Season?.TvSeries?.TitleLocalized ?? "");
                var score = Math.Max(Similarity(source, seriesTitle),
                    localized.Length == 0 ? 0 : Similarity(source, localized));
                return (Episode: x, Score: score,
                    Title: x.Season?.TvSeries?.TitleLocalized ?? x.Season?.TvSeries?.TitleOriginal ?? "Series");
            }).OrderByDescending(x => x.Score).ToList();

        if (candidates.Count == 0 || candidates[0].Score < 75 ||
            (candidates.Count > 1 && candidates[0].Score == candidates[1].Score))
            return (null, null, null, candidates.FirstOrDefault().Score, "No unambiguous series/episode match.");
        var best = candidates[0];
        return (null, best.Episode.Id, $"{best.Title} · S{parsed.SeasonNumber:00}E{parsed.EpisodeNumber:00}",
            best.Score, "Series title + season/episode number");
    }

    private static string Normalize(string value) =>
        Regex.Replace(value.ToLowerInvariant(), @"[^\p{L}\p{N}]", "");

    private static int Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 100;
        if (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal))
            return (int)(100d * Math.Min(a.Length, b.Length) / Math.Max(a.Length, b.Length));
        var distance = Levenshtein(a, b);
        return (int)Math.Round(100d * (1d - (double)distance / Math.Max(a.Length, b.Length)));
    }

    private static int Levenshtein(string a, string b)
    {
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        var current = new int[b.Length + 1];
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }

    private static async Task<ProbeResult> ProbeAsync(string ffprobePath, string file, CancellationToken ct)
    {
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = string.IsNullOrWhiteSpace(ffprobePath) ? "ffprobe" : ffprobePath,
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = true
            };
            start.ArgumentList.Add("-v");
            start.ArgumentList.Add("error");
            start.ArgumentList.Add("-show_streams");
            start.ArgumentList.Add("-show_format");
            start.ArgumentList.Add("-of");
            start.ArgumentList.Add("json");
            start.ArgumentList.Add(file);
            using var process = Process.Start(start);
            if (process is null) return ProbeResult.Failed("Could not start FFprobe.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { process.Kill(true); } catch { } throw; }
            var json = await stdoutTask;
            var error = await stderrTask;
            if (process.ExitCode != 0) return ProbeResult.Failed(error.Trim());
            using var doc = JsonDocument.Parse(json);
            var streams = doc.RootElement.TryGetProperty("streams", out var streamArray)
                ? streamArray.EnumerateArray().ToList() : [];
            var video = streams.FirstOrDefault(x => GetString(x, "codec_type") == "video");
            var audio = streams.Where(x => GetString(x, "codec_type") == "audio")
                .Select(x => new TrackInfo(GetInt(x, "index") ?? -1, Language(x),
                    GetString(x, "codec_name") ?? "unknown")).ToList();
            var subtitles = streams.Where(x => GetString(x, "codec_type") == "subtitle")
                .Select(x => new TrackInfo(GetInt(x, "index") ?? -1, Language(x),
                    GetString(x, "codec_name") ?? "unknown")).ToList();

            var width = GetInt(video, "width");
            var height = GetInt(video, "height");
            var resolution = height switch
            {
                >= 2100 => "4K", >= 1400 => "1440p", >= 1000 => "1080p",
                >= 700 => "720p", >= 500 => "576p", > 0 => "480p", _ => "Unknown"
            };
            var codec = GetString(video, "codec_name") ?? "Unknown";
            var transfer = GetString(video, "color_transfer") ?? "";
            var pix = GetString(video, "pix_fmt") ?? "";
            var sideData = video.ValueKind == JsonValueKind.Object &&
                video.TryGetProperty("side_data_list", out var sideDataArray)
                ? string.Join(" ", sideDataArray.EnumerateArray().Select(x => GetString(x, "side_data_type") ?? ""))
                : "";
            var tagsText = video.ValueKind == JsonValueKind.Object &&
                video.TryGetProperty("tags", out var videoTags)
                ? string.Join(" ", videoTags.EnumerateObject().Select(x => x.Value.ToString()))
                : "";
            var hdr = (sideData + " " + tagsText).Contains("dovi", StringComparison.OrdinalIgnoreCase) ||
                      (sideData + " " + tagsText).Contains("dolby vision", StringComparison.OrdinalIgnoreCase)
                ? "Dolby Vision"
                : (sideData + " " + tagsText).Contains("hdr10+", StringComparison.OrdinalIgnoreCase)
                    ? "HDR10+"
                    : transfer.Contains("smpte2084", StringComparison.OrdinalIgnoreCase) ? "HDR10" :
                      transfer.Contains("arib-std-b67", StringComparison.OrdinalIgnoreCase) ? "HLG" :
                      "SDR/Unknown";
            var duration = GetDouble(doc.RootElement, "format", "duration");
            var formatBitrate = GetDouble(doc.RootElement, "format", "bit_rate");
            return new ProbeResult(resolution, codec, audio, subtitles, hdr,
                duration.HasValue ? (int)Math.Round(duration.Value / 60) : null,
                formatBitrate, width, height, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return ProbeResult.Failed("FFprobe timed out.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or JsonException or InvalidOperationException)
        {
            return ProbeResult.Failed(ex.Message);
        }
    }

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static int? GetInt(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.TryGetInt32(out var result) ? result : null;
    private static double? GetDouble(JsonElement element, string parent, string name) =>
        element.TryGetProperty(parent, out var obj) && obj.TryGetProperty(name, out var value) &&
        double.TryParse(value.ToString(), CultureInfo.InvariantCulture, out var result) ? result : null;
    private static string Language(JsonElement stream)
    {
        if (stream.TryGetProperty("tags", out var tags) && tags.TryGetProperty("language", out var lang))
            return lang.GetString() switch { "fas" or "per" => "fa", "eng" => "en", "und" => "und", var x => x ?? "und" };
        return "und";
    }

    private sealed record ParsedName(string Title, int? Year, int? SeasonNumber, int? EpisodeNumber);
    private sealed record TrackInfo(int Index, string Language, string Codec);
    private sealed record ProbeResult(string Resolution, string VideoCodec, List<TrackInfo> Audio,
        List<TrackInfo> Subtitles, string DynamicRange, int? DurationMinutes,
        double? Bitrate, int? Width, int? Height, string? Error)
    {
        public static ProbeResult Failed(string error) =>
            new("Unknown", "Unknown", [], [], "Unknown", null, null, null, null, error);
    }
}
