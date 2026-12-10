using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Movies.Services;

/// <summary>
/// Reads the actual video streams with ffprobe and saves the technical details for a
/// specific movie file. Existing manually entered audio/subtitle tracks are never deleted.
/// Embedded subtitles have an empty FilePath (they are inside the video, not an external file).
/// Only records with our explicit scan label prefixes are refreshed on subsequent scans.
/// </summary>
public sealed class MovieMediaTrackScanService
{
    private const string AudioPrefix = "[ffprobe-audio:";
    private const string SubtitlePrefix = "[ffprobe-subtitle:";
    private const string SidecarPrefix = "[ffprobe-sidecar]";
    private static readonly HashSet<string> SubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".srt", ".ass", ".ssa", ".vtt", ".sub" };

    public sealed record ScanReport(int FileId, int AudioCount, int EmbeddedSubtitleCount,
        int ExternalSubtitleCount, string? Resolution, string? VideoCodec, TimeSpan? Duration)
    {
        public string DurationDisplay => Duration.HasValue ? Duration.Value.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture) : "نامشخص";
    }

    /// <summary>Read-only preview. Never touches MovieFiles or audio/subtitle records.</summary>
    public sealed record TechnicalPreview(string? Resolution, string? VideoCodec,
        string? AudioCodec, string? Container, string? FrameRate, string? Duration,
        int AudioCount, int SubtitleCount, long SizeBytes)
    {
        public string Summary => $"تصویر: {Resolution ?? "نامشخص"} · کدک: {VideoCodec ?? "نامشخص"} · " +
            $"فریم‌ریت: {FrameRate ?? "نامشخص"} · صدا: {AudioCodec ?? "نامشخص"} ({AudioCount} ترک) · " +
            $"زیرنویس داخلی: {SubtitleCount} · مدت: {Duration ?? "نامشخص"} · " +
            $"حجم: {SizeBytes / (1024d * 1024 * 1024):0.##} گیگابایت · ظرف: {Container ?? "نامشخص"}";
    }

    public async Task<TechnicalPreview> PreviewAsync(string videoPath,
        string ffprobeExecutable = "ffprobe", CancellationToken ct = default)
    {
        if (!File.Exists(videoPath))
            throw new FileNotFoundException("برای بررسی فنی باید فایل ویدئو روی هارد در دسترس باشد.", videoPath);
        var json = await ReadFfprobeAsync(ffprobeExecutable, Path.GetFullPath(videoPath), ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("ffprobe فهرست ترک‌ها را برنگرداند.");
        var all = streams.EnumerateArray().ToArray();
        var video = all.FirstOrDefault(x => Prop(x, "codec_type") == "video");
        var audio = all.Where(x => Prop(x, "codec_type") == "audio").ToArray();
        var subs = all.Count(x => Prop(x, "codec_type") == "subtitle");
        var width = Number(video, "width");
        var height = Number(video, "height");
        var resolution = width is > 0 && height is > 0 ? $"{width}×{height}" : null;
        var frameRate = Prop(video, "avg_frame_rate");
        if (!string.IsNullOrWhiteSpace(frameRate) && frameRate.Contains('/'))
        {
            var pair = frameRate.Split('/');
            if (pair.Length == 2 && double.TryParse(pair[0], CultureInfo.InvariantCulture, out var numerator) &&
                double.TryParse(pair[1], CultureInfo.InvariantCulture, out var denominator) && denominator > 0)
                frameRate = (numerator / denominator).ToString("0.###", CultureInfo.InvariantCulture) + " fps";
        }
        var format = root.TryGetProperty("format", out var formatValue) ? formatValue : default;
        var durationText = Prop(format, "duration");
        var duration = double.TryParse(durationText, CultureInfo.InvariantCulture, out var secs) && secs > 0 && double.IsFinite(secs)
            ? TimeSpan.FromSeconds(secs).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture) : null;
        return new TechnicalPreview(resolution, Prop(video, "codec_name")?.ToUpperInvariant(),
            audio.Length > 0 ? Prop(audio[0], "codec_name")?.ToUpperInvariant() : null,
            Prop(format, "format_name")?.Split(',').FirstOrDefault()?.ToUpperInvariant(),
            frameRate, duration, audio.Length, subs, new FileInfo(videoPath).Length);
    }

    private sealed record TrackInfo(int Index, string Language, string? Title, string? Codec,
        bool IsDefault, bool IsForced, int? Channels);

    public async Task<ScanReport> ScanAndSaveAsync(int movieId, string videoPath,
        string ffprobeExecutable = "ffprobe", CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(videoPath))
            throw new ArgumentException("مسیر فایل فیلم مشخص نشده است.", nameof(videoPath));
        var fullPath = Path.GetFullPath(videoPath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("فایل فیلم روی هارد پیدا نشد.", fullPath);

        var probeJson = await ReadFfprobeAsync(ffprobeExecutable, fullPath, ct);
        using var doc = JsonDocument.Parse(probeJson);
        var root = doc.RootElement;
        if (!root.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("ffprobe اطلاعات ترک‌های فیلم را برنگرداند.");

        var all = streams.EnumerateArray().ToArray();
        var video = all.FirstOrDefault(x => Prop(x, "codec_type") == "video");
        var audio = all.Where(x => Prop(x, "codec_type") == "audio").Select(ParseTrack).ToList();
        var subtitles = all.Where(x => Prop(x, "codec_type") == "subtitle").Select(ParseTrack).ToList();
        var width = Number(video, "width");
        var height = Number(video, "height");
        var resolution = width is > 0 && height is > 0 ? $"{width}×{height}" : null;
        var videoCodec = Prop(video, "codec_name")?.ToUpperInvariant();
        var format = root.TryGetProperty("format", out var formatValue) ? formatValue : default;
        var container = Prop(format, "format_name")?.Split(',').FirstOrDefault()?.ToUpperInvariant();
        TimeSpan? duration = null;
        if (double.TryParse(Prop(format, "duration"), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var seconds) && seconds > 0 && double.IsFinite(seconds))
            duration = TimeSpan.FromSeconds(seconds);

        // Only subtitles that share the movie's exact filename stem (plus optional language suffix)
        // are linked. A subtitle for a different video in the same folder is not imported.
        var sidecars = FindSidecars(fullPath).ToList();
        var size = new FileInfo(fullPath).Length;
        await using var db = DatabaseBootstrapper.CreateContext();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var movieExists = await db.Movies.AnyAsync(x => x.Id == movieId, ct);
        if (!movieExists) throw new InvalidOperationException("فیلم موردنظر در کتابخانه وجود ندارد.");

        var registered = await db.MovieFiles.ToListAsync(ct);
        var file = registered.FirstOrDefault(x =>
            string.Equals(x.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));
        if (file is not null && file.MovieId != movieId)
            throw new InvalidOperationException("این فایل قبلاً به فیلم دیگری متصل شده است.");
        if (file is null)
        {
            file = new MovieFile { MovieId = movieId, FilePath = fullPath };
            db.MovieFiles.Add(file);
        }
        file.SizeBytes = size;
        file.Container = container ?? file.Container;
        file.Resolution = resolution ?? file.Resolution;
        file.VideoCodec = videoCodec ?? file.VideoCodec;
        file.AudioCodec = audio.FirstOrDefault()?.Codec?.ToUpperInvariant() ?? file.AudioCodec;
        file.LastScannedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        // Preserve the movie's catalog runtime: it may be different from this file's edition.
        // The duration of this copy is saved on its linked version instead.
        if (duration.HasValue)
        {
            MovieVersion? version = file.MovieVersionId.HasValue
                ? await db.MovieVersions.FirstOrDefaultAsync(x => x.Id == file.MovieVersionId.Value, ct)
                : null;
            if (version is null)
            {
                version = new MovieVersion
                {
                    MovieId = movieId,
                    Label = $"File scan: {Path.GetFileName(fullPath)}",
                    RuntimeMinutes = (int)Math.Round(duration.Value.TotalMinutes, MidpointRounding.AwayFromZero),
                    Resolution = resolution,
                    VideoCodec = videoCodec
                };
                db.MovieVersions.Add(version);
                await db.SaveChangesAsync(ct);
                file.MovieVersionId = version.Id;
            }
            else
            {
                version.RuntimeMinutes ??= (int)Math.Round(duration.Value.TotalMinutes, MidpointRounding.AwayFromZero);
                version.Resolution ??= resolution;
                version.VideoCodec ??= videoCodec;
            }
        }

        var existingAudio = await db.AudioTracks.Where(x => x.MovieFileId == file.Id).ToListAsync(ct);
        var oldAutoAudio = existingAudio.Where(x => x.Label?.StartsWith(AudioPrefix, StringComparison.Ordinal) == true).ToList();
        db.AudioTracks.RemoveRange(oldAutoAudio);
        foreach (var track in audio)
        {
            var label = $"{AudioPrefix}{track.Index}] " +
                (string.IsNullOrWhiteSpace(track.Title) ? $"Track #{track.Index}" : track.Title);
            if (track.Channels is > 0) label += $" · {track.Channels}ch";
            db.AudioTracks.Add(new AudioTrack
            {
                MovieFileId = file.Id,
                LanguageCode = track.Language,
                Label = label,
                Codec = track.Codec?.ToUpperInvariant(),
                IsDefault = track.IsDefault,
                // A language code alone cannot prove the track is a dub.
                IsDubbed = !string.IsNullOrWhiteSpace(track.Title) &&
                    (track.Title.Contains("dubbed", StringComparison.OrdinalIgnoreCase) ||
                     track.Title.Contains("دوبله", StringComparison.OrdinalIgnoreCase))
            });
        }

        var existingSubs = await db.SubtitleTracks.Where(x => x.MovieFileId == file.Id).ToListAsync(ct);
        db.SubtitleTracks.RemoveRange(existingSubs.Where(x =>
            x.Label?.StartsWith(SubtitlePrefix, StringComparison.Ordinal) == true ||
            x.Label?.StartsWith(SidecarPrefix, StringComparison.Ordinal) == true));
        foreach (var track in subtitles)
        {
            db.SubtitleTracks.Add(new SubtitleTrack
            {
                MovieFileId = file.Id,
                LanguageCode = track.Language,
                Label = $"{SubtitlePrefix}{track.Index}] " +
                    (string.IsNullOrWhiteSpace(track.Title) ? $"داخل فایل · {track.Codec ?? "subtitle"}" : track.Title),
                // Not an external file: never hand a fabricated path to the subtitle loader.
                FilePath = "",
                IsDefault = track.IsDefault,
                IsForced = track.IsForced
            });
        }
        var externalCount = 0;
        foreach (var subtitlePath in sidecars)
        {
            if (existingSubs.Any(x =>
                !string.IsNullOrWhiteSpace(x.FilePath) &&
                string.Equals(x.FilePath, subtitlePath, StringComparison.OrdinalIgnoreCase) &&
                x.Label?.StartsWith(SidecarPrefix, StringComparison.Ordinal) != true))
                continue; // user-managed record already points to this subtitle
            db.SubtitleTracks.Add(new SubtitleTrack
            {
                MovieFileId = file.Id,
                LanguageCode = DetectLanguage(Path.GetFileNameWithoutExtension(subtitlePath)),
                Label = $"{SidecarPrefix} {Path.GetFileName(subtitlePath)}",
                FilePath = subtitlePath
            });
            externalCount++;
        }
        await db.SaveChangesAsync(ct);  
        await transaction.CommitAsync(ct);
        return new ScanReport(file.Id, audio.Count, subtitles.Count, externalCount, resolution, videoCodec, duration);
    }

    private static async Task<string> ReadFfprobeAsync(string executable, string path, CancellationToken ct)
    {
        var start = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var arg in new[] { "-v", "error", "-show_streams", "-show_format", "-of", "json", path })
            start.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start()) throw new InvalidOperationException("اجرای ffprobe ناموفق بود.");
        }
        catch (Win32Exception ex)
        {
            throw new FileNotFoundException("برنامه ffprobe پیدا نشد. مسیر ffprobe.exe را انتخاب کنید.", executable, ex);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var output = await outputTask;
            var error = await errorTask;
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
                throw new InvalidDataException("ffprobe نتوانست فایل فیلم را بخواند: " + error.Trim());
            return output;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("زمان اسکن فایل توسط ffprobe به پایان رسید.");
        }
    }

    private static TrackInfo ParseTrack(JsonElement stream)
    {
        var tags = stream.TryGetProperty("tags", out var t) ? t : default;
        var disposition = stream.TryGetProperty("disposition", out var d) ? d : default;
        return new TrackInfo(
            Number(stream, "index") ?? 0,
            NormalizeLanguage(Prop(tags, "language")),
            Prop(tags, "title"), Prop(stream, "codec_name"),
            Number(disposition, "default") == 1,
            Number(disposition, "forced") == 1,
            Number(stream, "channels"));
    }

    private static IEnumerable<string> FindSidecars(string videoPath)
    {
        var directory = Path.GetDirectoryName(videoPath);
        if (directory is null || !Directory.Exists(directory)) return [];
        var stem = Path.GetFileNameWithoutExtension(videoPath);
        return Directory.EnumerateFiles(directory)
            .Where(path => SubtitleExtensions.Contains(Path.GetExtension(path)))
            .Where(path => {
                var subtitleStem = Path.GetFileNameWithoutExtension(path);
                return subtitleStem.Equals(stem, StringComparison.OrdinalIgnoreCase) ||
                    subtitleStem.StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase) ||
                    subtitleStem.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase);
            }).ToArray();
    }

    private static string DetectLanguage(string fileName)
    {
        var match = Regex.Match(fileName, @"(?i)(?:^|[._ -])(fa|per|persian|farsi|en|eng|english|fr|fre|de|ger|ar|ara)(?:$|[._ -])");
        return NormalizeLanguage(match.Success ? match.Groups[1].Value : null);
    }

    private static string NormalizeLanguage(string? language) => language?.Trim().ToLowerInvariant() switch
    {
        "fa" or "fas" or "per" or "persian" or "farsi" => "fa",
        "en" or "eng" or "english" => "en",
        "de" or "deu" or "ger" => "de",
        "fr" or "fra" or "fre" => "fr",
        "ar" or "ara" => "ar",
        null or "" => "und",
        var other => other
    };

    private static string? Prop(JsonElement node, string property) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(property, out var value) &&
        value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            ? value.ToString() : null;

    private static int? Number(JsonElement node, string property) =>
        int.TryParse(Prop(node, property), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : null;
}
