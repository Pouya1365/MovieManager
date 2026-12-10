using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Series.Models;

namespace MovieManager.Modules.Series.Services;

public sealed class SeriesFileScannerService
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    { ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".webm", ".mpg", ".mpeg", ".ts", ".m2ts" };

    private static readonly Regex EpisodePattern = new(
        @"(?ix)(?<season>(?:s|season)[ ._-]*(?<s>\d{1,2})[ ._-]*(?:e|ep|episode)[ ._-]*(?<e>\d{1,3})|(?<s2>\d{1,2})x(?<e2>\d{1,3}))",
        RegexOptions.Compiled);

    private static readonly Regex CleanupPattern = new(
        @"(?ix)[._-]+|\b(1080p|2160p|720p|480p|web[- .]?dl|webrip|bluray|brrip|hdtv|x264|x265|hevc|h264|h265|av1|proper|repack|hdr10\+?|hdr|dv|dovi|aac|dts|ac3|eac3|atmos)\b.*$",
        RegexOptions.Compiled);

    public async Task<IReadOnlyList<ScannedEpisodeFile>> ScanAsync(
        string folder, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Selected folder does not exist.");
        var paths = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(x => Extensions.Contains(Path.GetExtension(x))).ToList();

        await using var db = DatabaseBootstrapper.CreateContext();
        var series = await db.TvSeries.AsNoTracking()
            .Select(x => new SeriesFileChoice(x.Id, x.TitleOriginal, x.ReleaseYear)).ToListAsync(ct);
        var knownPaths = new HashSet<string>(
            await db.EpisodeFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct),
            StringComparer.OrdinalIgnoreCase);
        var results = new List<ScannedEpisodeFile>(paths.Count);

        for (var i = 0; i < paths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var path = paths[i];
            progress?.Report($"Analyzing {i + 1}/{paths.Count}: {Path.GetFileName(path)}");
            var parsed = Parse(path);
            var ranked = Rank(parsed.Title, series);
            var best = ranked.FirstOrDefault();
            var probe = await ProbeAsync(path, ct);
            var info = new FileInfo(path);

            ScannedEpisodeFile? row = new()
            {
                FilePath = path,
                SizeBytes = info.Length,
                ParsedSeriesTitle = parsed.Title,
                ParsedSeason = parsed.Season,
                ParsedEpisode = parsed.Episode,
                SeriesOptions = ranked.Select(x => x.Series).ToList(),
                MatchedSeriesId = best is { Score: >= 65 } ? best.Series.Id : null,
                MatchedSeriesTitle = best is { Score: >= 65 } ? best.Series.DisplayTitle : null,
                MatchScore = best.Score,
                Resolution = probe.Resolution,
                VideoCodec = probe.VideoCodec,
                AudioCodec = probe.AudioCodec,
                Container = probe.Container ?? Path.GetExtension(path).TrimStart('.').ToUpperInvariant(),
                DurationMinutes = probe.DurationMinutes,
                DynamicRange = probe.DynamicRange,
                SubtitleTracks = probe.Subtitles.Concat(FindSidecarSubtitles(path)).ToList(),
                AudioTracks = probe.AudioTracks,
                SubtitleSummary = probe.Subtitles.Count + FindSidecarSubtitles(path).Count == 0
                    ? "No subtitles" : $"{probe.Subtitles.Count + FindSidecarSubtitles(path).Count} track(s)",
                AudioSummary = probe.AudioTracks.Count == 0 ? "No audio metadata" :
                    string.Join(", ", probe.AudioTracks.Select(x => x.LanguageCode).Distinct()),
                IsAlreadyImported = knownPaths.Contains(path),
                Status = knownPaths.Contains(path) ? "Already imported" :
                    parsed.Season.HasValue && parsed.Episode.HasValue ? "Episode pattern detected" : "No SxxEyy pattern"
            };

            if (row.MatchedSeriesId.HasValue && row.ParsedSeason.HasValue && row.ParsedEpisode.HasValue)
            {
                var episode = await db.Episodes.AsNoTracking()
                    .Where(x => x.Season!.TvSeriesId == row.MatchedSeriesId.Value &&
                                x.Season.SeasonNumber == row.ParsedSeason.Value &&
                                x.EpisodeNumber == row.ParsedEpisode.Value)
                    .Select(x => new { x.Id, x.Name }).FirstOrDefaultAsync(ct);
                if (episode is not null)
                {
                    row.MatchedEpisodeId = episode.Id;
                    row.MatchedEpisodeTitle = episode.Name;
                    row.Status = row.IsAlreadyImported ? "Already imported" : "Episode matched";
                }
                else row.Status = "Series matched; episode missing from metadata";
            }
            results.Add(row);
        }
        return results;
    }

    public async Task<int> ImportAsync(IEnumerable<ScannedEpisodeFile> rows, CancellationToken ct = default)
    {
        var selected = rows.Where(x => !x.IsAlreadyImported && x.MatchedEpisodeId.HasValue).ToList();
        if (selected.Count == 0) return 0;

        await using var db = DatabaseBootstrapper.CreateContext();
        var episodeIds = selected.Select(x => x.MatchedEpisodeId!.Value).Distinct().ToList();
        var validEpisodes = await db.Episodes.Where(x => episodeIds.Contains(x.Id))
            .Select(x => x.Id).ToHashSetAsync(ct);
        var existing = new HashSet<string>(
            await db.EpisodeFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct),
            StringComparer.OrdinalIgnoreCase);

        var added = 0;
        foreach (var row in selected)
        {
            ct.ThrowIfCancellationRequested();
            if (!validEpisodes.Contains(row.MatchedEpisodeId!.Value) ||
                !File.Exists(row.FilePath) || !existing.Add(row.FilePath)) continue;

            var episodeFile = new EpisodeFile
            {
                EpisodeId = row.MatchedEpisodeId.Value,
                FilePath = row.FilePath,
                SizeBytes = row.SizeBytes,
                Container = row.Container,
                Resolution = row.Resolution,
                VideoCodec = row.VideoCodec,
                AudioCodec = row.AudioCodec,
                DurationMinutes = row.DurationMinutes,
                DynamicRange = row.DynamicRange,
                ImportedUtc = DateTime.UtcNow
            };
            db.EpisodeFiles.Add(episodeFile);
            await db.SaveChangesAsync(ct);

            foreach (var track in row.SubtitleTracks)
            {
                db.EpisodeSubtitleTracks.Add(new EpisodeSubtitleTrack
                {
                    EpisodeFileId = episodeFile.Id,
                    LanguageCode = track.LanguageCode,
                    Label = track.Label,
                    Codec = track.Codec,
                    FilePath = track.FilePath,
                    StreamIndex = track.StreamIndex,
                    IsDefault = track.IsDefault,
                    IsForced = track.IsForced,
                    IsExternal = track.IsExternal
                });
            }
            foreach (var track in row.AudioTracks)
            {
                db.EpisodeAudioTracks.Add(new EpisodeAudioTrack
                {
                    EpisodeFileId = episodeFile.Id,
                    LanguageCode = track.LanguageCode,
                    Label = track.Label,
                    Codec = track.Codec,
                    StreamIndex = track.StreamIndex,
                    IsDubbed = track.IsDubbed,
                    IsDefault = track.IsDefault
                });
            }
            added++;
        }
        await db.SaveChangesAsync(ct);
        return added;
    }

    private static (string Title, int? Season, int? Episode) Parse(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var match = EpisodePattern.Match(name);
        if (!match.Success) return (Normalize(name), null, null);
        var seasonText = match.Groups["s"].Success ? match.Groups["s"].Value : match.Groups["s2"].Value;
        var episodeText = match.Groups["e"].Success ? match.Groups["e"].Value : match.Groups["e2"].Value;
        int.TryParse(seasonText, out var season);
        int.TryParse(episodeText, out var episode);
        var title = name[..match.Index].Trim(' ', '.', '_', '-');
        return (Normalize(title), season, episode);
    }

    private static string Normalize(string value)
    {
        value = Regex.Replace(value, @"[._-]+", " ");
        value = Regex.Replace(value, @"\s+", " ").Trim();
        return CleanupPattern.Replace(value, "").Trim();
    }

    private static List<(SeriesFileChoice Series, int Score)> Rank(
        string title, IReadOnlyList<SeriesFileChoice> series)
    {
        var normalized = Normalize(title);
        return series.Select(x =>
        {
            var candidate = Normalize(x.Title);
            var score = string.Equals(normalized, candidate, StringComparison.OrdinalIgnoreCase) ? 100 :
                normalized.Contains(candidate, StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains(normalized, StringComparison.OrdinalIgnoreCase) ? 82 : 0;
            return (Series: x, Score: score);
        }).Where(x => x.Score > 0).OrderByDescending(x => x.Score).Take(8).ToList();
    }

    private static async Task<ProbeInfo> ProbeAsync(string path, CancellationToken ct)
    {
        var executable = Environment.GetEnvironmentVariable("MOVIEMANAGER_FFPROBE_PATH") ?? "ffprobe";
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = executable,
                    UseShellExecute = false, RedirectStandardOutput = true,
                    RedirectStandardError = true, CreateNoWindow = true
                }
            };
            foreach (var arg in new[] { "-v", "error", "-show_streams", "-show_format", "-of", "json", path })
                process.StartInfo.ArgumentList.Add(arg);
            process.Start();
            var outputTask = process.StandardOutput.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            var output = await outputTask;
            if (process.ExitCode != 0) return new ProbeInfo();
            using var doc = System.Text.Json.JsonDocument.Parse(output);
            var streams = doc.RootElement.TryGetProperty("streams", out var s) ? s.EnumerateArray().ToList() : [];
            var video = streams.FirstOrDefault(x => Get(x, "codec_type") == "video");
            var audioTracks = streams.Where(x => Get(x, "codec_type") == "audio").Select(x =>
            {
                var tags = GetObject(x, "tags");
                var language = NormalizeLanguage(Get(tags, "language"));
                var title = Get(tags, "title");
                var codec = Get(x, "codec_name");
                var disposition = GetObject(x, "disposition");
                var isDefault = Int(disposition, "default") == 1;
                var dubbed = IsPersian(language) || ContainsDubMarker(title);
                return new EpisodeAudioInfo(language, title, codec, Int(x, "index"), dubbed, isDefault);
            }).ToList();

            var subtitles = streams.Where(x => Get(x, "codec_type") == "subtitle").Select(x =>
            {
                var tags = GetObject(x, "tags");
                var disposition = GetObject(x, "disposition");
                return new EpisodeSubtitleInfo(
                    NormalizeLanguage(Get(tags, "language")), Get(tags, "title"), Get(x, "codec_name"),
                    null, Int(x, "index"), Int(disposition, "default") == 1,
                    Int(disposition, "forced") == 1, false);
            }).ToList();

            var format = doc.RootElement.TryGetProperty("format", out var f) ? f : default;
            var height = Int(video, "height");
            var resolution = height switch { >= 2100 => "2160p", >= 1400 => "1440p", >= 1000 => "1080p", >= 700 => "720p", > 0 => $"{height}p", _ => null };
            var duration = double.TryParse(Get(format, "duration"), System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var seconds) ? (int?)Math.Round(seconds / 60) : null;
            var hdr = Get(video, "color_transfer") switch { "smpte2084" => "HDR10", "arib-std-b67" => "HLG", _ => null };
            return new ProbeInfo(Get(format, "format_name"), resolution, Get(video, "codec_name"),
                audioTracks.FirstOrDefault()?.Codec, duration, hdr, audioTracks, subtitles);
        }
        catch { return new ProbeInfo(); }
    }

    private static List<EpisodeSubtitleInfo> FindSidecarSubtitles(string videoPath)
    {
        var directory = Path.GetDirectoryName(videoPath);
        if (string.IsNullOrWhiteSpace(directory)) return [];
        var baseName = Path.GetFileNameWithoutExtension(videoPath);
        var supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".srt", ".ass", ".ssa", ".vtt", ".sub" };
        try
        {
            return Directory.EnumerateFiles(directory, baseName + ".*")
                .Where(x => supported.Contains(Path.GetExtension(x)))
                .Select(x =>
                {
                    var suffix = Path.GetFileNameWithoutExtension(x)[baseName.Length..].Trim('.', ' ', '_', '-');
                    var language = NormalizeLanguage(suffix.Split('.', '_', '-').FirstOrDefault());
                    var label = Path.GetFileNameWithoutExtension(x);
                    return new EpisodeSubtitleInfo(language, label, Path.GetExtension(x).TrimStart('.').ToLowerInvariant(),
                        x, null, suffix.Contains("default", StringComparison.OrdinalIgnoreCase),
                        suffix.Contains("forced", StringComparison.OrdinalIgnoreCase), true);
                }).ToList();
        }
        catch { return []; }
    }

    private static System.Text.Json.JsonElement GetObject(System.Text.Json.JsonElement e, string name) =>
        e.ValueKind == System.Text.Json.JsonValueKind.Object &&
        e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Object ? v : default;

    private static string NormalizeLanguage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "und";
        var v = value.Trim().ToLowerInvariant();
        return v switch
        {
            "per" or "fas" or "farsi" or "persian" => "fa",
            "eng" or "english" => "en",
            "fre" or "fra" or "french" => "fr",
            "ger" or "deu" or "german" => "de",
            "spa" or "spanish" => "es",
            "ara" or "arabic" => "ar",
            "jpn" or "japanese" => "ja",
            "kor" or "korean" => "ko",
            "rus" or "russian" => "ru",
            "ita" or "italian" => "it",
            "chi" or "zho" or "chinese" => "zh",
            _ => v.Length > 3 ? v[..3] : v
        };
    }

    private static bool IsPersian(string language) => language == "fa";
    private static bool ContainsDubMarker(string? title) =>
        !string.IsNullOrWhiteSpace(title) &&
        (title.Contains("dub", StringComparison.OrdinalIgnoreCase) ||
         title.Contains("dublado", StringComparison.OrdinalIgnoreCase) ||
         title.Contains("دوبله", StringComparison.OrdinalIgnoreCase));

    private static string? Get(System.Text.Json.JsonElement e, string name) =>
        e.ValueKind == System.Text.Json.JsonValueKind.Object &&
        e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String
            ? v.GetString() : null;
    private static int? Int(System.Text.Json.JsonElement e, string name) =>
        e.ValueKind == System.Text.Json.JsonValueKind.Object && e.TryGetProperty(name, out var v) &&
        v.TryGetInt32(out var n) ? n : null;

    private sealed record ProbeInfo(string? Container = null, string? Resolution = null,
        string? VideoCodec = null, string? AudioCodec = null, int? DurationMinutes = null,
        string? DynamicRange = null, List<EpisodeAudioInfo>? Audio = null,
        List<EpisodeSubtitleInfo>? Subtitle = null)
    {
        public List<EpisodeAudioInfo> AudioTracks => Audio ?? [];
        public List<EpisodeSubtitleInfo> Subtitles => Subtitle ?? [];
    }
}
