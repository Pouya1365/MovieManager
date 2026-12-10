using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Security.Cryptography;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Probes registered video files with ffprobe and ranks alternative files per movie/episode.
/// This service is read-only: it does not alter files or catalog metadata.
/// </summary>
public sealed class MediaQualityService
{
    public async Task<MediaQualityReport> AnalyzeAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();

        var movieFiles = await db.MovieFiles.AsNoTracking()
            .Select(x => new ProbeTarget
            {
                GroupKey = $"Movie:{x.MovieId}",
                MediaKind = "Movie",
                Title = x.Movie!.TitleLocalized ?? x.Movie.TitleOriginal,
                FilePath = x.FilePath,
                StoredSizeBytes = x.SizeBytes ?? 0
            }).ToListAsync(ct);

        var episodeFiles = await db.EpisodeFiles.AsNoTracking()
            .Select(x => new ProbeTarget
            {
                GroupKey = $"Episode:{x.EpisodeId}",
                MediaKind = "Episode",
                Title = (x.Episode!.Season!.TvSeries!.TitleLocalized ??
                         x.Episode.Season.TvSeries.TitleOriginal) +
                        $" · S{x.Episode.Season.SeasonNumber:00}E{x.Episode.EpisodeNumber:00}" +
                        (string.IsNullOrWhiteSpace(x.Episode.Name) ? "" : $" · {x.Episode.Name}"),
                FilePath = x.FilePath,
                StoredSizeBytes = x.SizeBytes ?? 0
            }).ToListAsync(ct);

        var targets = movieFiles.Concat(episodeFiles).ToList();
        var rows = new List<MediaQualityRow>(targets.Count);
        for (var index = 0; index < targets.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var target = targets[index];
            progress?.Report($"Analyzing {index + 1} of {targets.Count}: {Path.GetFileName(target.FilePath)}");
            rows.Add(await AnalyzeOneAsync(target, ct));
        }

        foreach (var group in rows.GroupBy(x => x.GroupKey))
        {
            var candidates = group.Where(x => x.AnalysisStatus == "Analyzed" &&
                                               x.QualityLabel != "Invalid" &&
                                               x.FileSizeBytes > 0).ToList();
            if (candidates.Count == 0)
            {
                foreach (var row in group)
                {
                    row.RecommendationLabel = "Manual review";
                    row.RecommendationReason = "No valid analyzed alternative is available.";
                }
                continue;
            }

            var bestQuality = candidates
                .OrderByDescending(x => x.QualityScore)
                .ThenByDescending(x => x.FileSizeBytes)
                .First();
            bestQuality.IsRecommended = true;

            // A balanced choice must remain within 8 points of the highest quality score.
            // Among those near-best candidates, prefer the smallest actual file.
            var balanced = candidates
                .Where(x => x.QualityScore >= bestQuality.QualityScore - 8)
                .OrderBy(x => x.FileSizeBytes)
                .ThenByDescending(x => x.QualityScore)
                .First();
            balanced.IsBalancedRecommended = true;

            var potentialSavings = candidates
                .Where(x => !string.Equals(x.FilePath, balanced.FilePath, StringComparison.OrdinalIgnoreCase))
                .GroupBy(x => x.FilePath, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.First())
                .Sum(x => Math.Max(0, x.FileSizeBytes));
            balanced.PotentialSavingsBytes = potentialSavings;

            foreach (var row in candidates)
            {
                var sizeGb = row.FileSizeBytes / 1024d / 1024d / 1024d;
                row.QualityPerGb = sizeGb > 0 ? row.QualityScore / sizeGb : 0;

                if (ReferenceEquals(row, balanced))
                {
                    row.RecommendationLabel = candidates.Count == 1
                        ? "Keep current"
                        : "Best balance — keep";
                    row.RecommendationReason = candidates.Count == 1
                        ? "Only one valid analyzed file is registered for this title."
                        : $"Within 8 points of the best quality score and the smallest eligible file. " +
                          $"Keeping this file alone could free approximately {FormatBytes(potentialSavings)} " +
                          "if you choose to remove the other alternatives after review.";
                }
                else if (ReferenceEquals(row, bestQuality))
                {
                    row.RecommendationLabel = "Best quality";
                    row.RecommendationReason =
                        $"Highest estimated quality score ({row.QualityScore}/100). " +
                        "Keep this version if maximum technical quality matters more than storage.";
                }
                else if (row.QualityScore < bestQuality.QualityScore - 8 &&
                         row.FileSizeBytes > balanced.FileSizeBytes)
                {
                    row.RecommendationLabel = "Space-saving candidate";
                    row.RecommendationReason =
                        $"Lower estimated quality than the best option and larger than the balanced choice. " +
                        "Review before deciding whether it is worth retaining.";
                }
                else
                {
                    row.RecommendationLabel = "Alternative";
                    row.RecommendationReason =
                        "A valid alternative. Retain it if it has a preferred language, edition, encode or playback compatibility.";
                }

                if (!ReferenceEquals(row, bestQuality))
                    row.Notes = string.IsNullOrWhiteSpace(row.Notes)
                        ? $"Highest estimated quality alternative scores {bestQuality.QualityScore}/100."
                        : row.Notes + $" Highest estimated quality alternative scores {bestQuality.QualityScore}/100.";
            }
        }

        progress?.Report("Media quality analysis complete.");
        return new MediaQualityReport
        {
            Rows = rows.OrderByDescending(x => x.IsRecommended)
                .ThenByDescending(x => x.QualityScore)
                .ThenBy(x => x.Title)
                .ToList()
        };
    }

    public async Task<IReadOnlyList<MediaDuplicateGroup>> FindExactDuplicatesAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var moviePaths = await db.MovieFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct);
        var episodePaths = await db.EpisodeFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct);
        var paths = moviePaths.Concat(episodePaths)
            .Where(x => !string.IsNullOrWhiteSpace(x) && File.Exists(x))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var hashed = new List<(string Path, long Size, string Hash)>();
        for (var i = 0; i < paths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var path = paths[i];
            progress?.Report($"Hashing {i + 1} of {paths.Count}: {Path.GetFileName(path)}");
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var size = stream.Length;
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
                hashed.Add((path, size, hash));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                progress?.Report($"Skipped inaccessible file: {Path.GetFileName(path)}");
            }
        }

        return hashed.GroupBy(x => x.Hash, StringComparer.OrdinalIgnoreCase)
            .Where(x => x.Count() > 1)
            .Select(x => new MediaDuplicateGroup
            {
                Sha256 = x.Key,
                SizeBytes = x.First().Size,
                FilePaths = x.Select(y => y.Path).ToList()
            })
            .OrderByDescending(x => x.SizeBytes)
            .ToList();
    }

    private static string FormatBytes(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024d / 1024 / 1024:0.00} GB"
        : bytes >= 1024L * 1024
            ? $"{bytes / 1024d / 1024:0.0} MB" : $"{bytes:N0} B";

    private static int? ExtractBitDepth(string? pixelFormat)
    {
        if (string.IsNullOrWhiteSpace(pixelFormat)) return null;
        var match = System.Text.RegularExpressions.Regex.Match(pixelFormat, @"(?:p0?(?<depth>10|12|14|16)|p(?<depth>9))(?:le|be|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups["depth"].Value, out var depth) ? depth : null;
    }

    private static async Task<MediaQualityRow> AnalyzeOneAsync(ProbeTarget target, CancellationToken ct)
    {
        var row = new MediaQualityRow
        {
            MediaKind = target.MediaKind,
            GroupKey = target.GroupKey,
            Title = target.Title,
            FilePath = target.FilePath,
            FileSizeBytes = target.StoredSizeBytes
        };

        if (string.IsNullOrWhiteSpace(target.FilePath) || !File.Exists(target.FilePath))
        {
            row.AnalysisStatus = "Unavailable";
            row.QualityLabel = "Invalid";
            row.Notes = "The registered media file is missing or its path is empty.";
            return row;
        }

        try
        {
            var beforeProbe = new FileInfo(target.FilePath);
            var actualSize = beforeProbe.Length;
            var lastWriteUtc = beforeProbe.LastWriteTimeUtc;
            row.FileSizeBytes = actualSize;
            if (actualSize == 0)
            {
                row.AnalysisStatus = "Analyzed";
                row.QualityLabel = "Invalid";
                row.Notes = "The file is empty (0 bytes).";
                return row;
            }

            var probe = await ProbeAsync(target.FilePath, ct);
            var afterProbe = new FileInfo(target.FilePath);
            afterProbe.Refresh();
            if (!afterProbe.Exists || afterProbe.Length != actualSize ||
                afterProbe.LastWriteTimeUtc != lastWriteUtc)
            {
                row.AnalysisStatus = "Unanalyzed";
                row.QualityLabel = "Unanalyzed";
                row.Notes = "The file changed while FFprobe was reading it. Run the analysis again when the file is stable.";
                return row;
            }

            if (!probe.Succeeded)
            {
                row.AnalysisStatus = probe.ToolMissing ? "Unavailable" : "Unanalyzed";
                row.QualityLabel = "Unanalyzed";
                row.Notes = probe.ErrorMessage ??
                    "ffprobe could not read stream metadata. Install FFmpeg and ensure ffprobe is on PATH.";
                return row;
            }

            row.Resolution = probe.Width.HasValue && probe.Height.HasValue
                ? $"{probe.Width}×{probe.Height}" : "Unknown";
            row.VideoCodec = string.IsNullOrWhiteSpace(probe.VideoCodec) ? "Unknown" : probe.VideoCodec;
            row.AudioCodec = string.IsNullOrWhiteSpace(probe.AudioCodec) ? "No audio" : probe.AudioCodec;
            row.Container = string.IsNullOrWhiteSpace(probe.Container) ? "Unknown" : probe.Container;
            row.VideoStreamCount = probe.VideoStreamCount;
            row.AudioStreamCount = probe.AudioStreamCount;
            row.SubtitleStreamCount = probe.SubtitleStreamCount;
            row.AudioChannels = probe.AudioChannels;
            row.AudioLayout = probe.AudioLayout ?? "";
            row.AudioSampleRate = probe.AudioSampleRate.HasValue ? $"{probe.AudioSampleRate.Value:N0} Hz" : "—";
            row.AudioBitrate = probe.AudioBitrateBitsPerSecond.HasValue
                ? $"{probe.AudioBitrateBitsPerSecond.Value / 1000d:0} kbps" : "—";
            row.VideoBitrateDisplay = probe.VideoBitrateBitsPerSecond.HasValue
                ? $"{probe.VideoBitrateBitsPerSecond.Value / 1_000_000d:0.0} Mbps" : "—";
            row.AudioTrackDetails = string.Join(Environment.NewLine, probe.AudioTrackDetails.Select(x =>
                $"[{x.Index}] {x.Language}{(string.IsNullOrWhiteSpace(x.Title) ? "" : " · " + x.Title)} · {x.Codec} · " +
                $"{x.Channels?.ToString() ?? "?"} ch · {x.Layout ?? "layout unknown"} · " +
                $"{(x.SampleRate.HasValue ? x.SampleRate.Value.ToString("N0") + " Hz" : "rate unknown")} · " +
                $"{(x.Bitrate.HasValue ? (x.Bitrate.Value / 1000d).ToString("0") + " kbps" : "bitrate unknown")}" +
                $"{(x.IsDefault ? " · default" : "")}"));
            row.SubtitleTrackDetails = string.Join(Environment.NewLine, probe.SubtitleTrackDetails.Select(x =>
                $"[{x.Index}] {x.Language}{(string.IsNullOrWhiteSpace(x.Title) ? "" : " · " + x.Title)} · {x.Codec}" +
                $"{(x.IsDefault ? " · default" : "")}{(x.IsForced ? " · forced" : "")}"));
            row.AudioStartOffset = probe.AudioStartOffsetSeconds.HasValue
                ? $"{probe.AudioStartOffsetSeconds.Value:0.000} s" : "—";
            row.SubtitleStartOffset = probe.SubtitleStartOffsetSeconds.HasValue
                ? $"{probe.SubtitleStartOffsetSeconds.Value:0.000} s" : "—";
            row.VideoProfile = probe.VideoProfile ?? "";
            row.PixelFormat = probe.PixelFormat ?? "";
            row.BitDepth = probe.BitDepth;
            row.ColorPrimaries = probe.ColorPrimaries ?? "";
            row.ColorTransfer = probe.ColorTransfer ?? "";
            row.DynamicRange = probe.DynamicRange ?? "SDR / Unknown";
            row.FrameRate = probe.FrameRate.HasValue
                ? $"{probe.FrameRate.Value:0.##} fps" : "—";
            row.DurationSeconds = probe.DurationSeconds;
            row.BitrateDisplay = probe.BitrateBitsPerSecond.HasValue
                ? $"{probe.BitrateBitsPerSecond.Value / 1_000_000d:0.0} Mbps" : "—";

            if (!probe.HasVideo)
            {
                row.AnalysisStatus = "Analyzed";
                row.QualityLabel = "Invalid";
                row.Notes = "No video stream was found.";
                return row;
            }

            var score = Score(probe);
            row.QualityScore = score;
            row.QualityLabel = score >= 82 ? "Excellent" :
                score >= 65 ? "Good" : score >= 45 ? "Fair" : "Poor";
            row.AnalysisStatus = "Analyzed";
            row.Notes = BuildNotes(probe, score, actualSize, target.StoredSizeBytes);
            return row;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   ArgumentException or NotSupportedException)
        {
            row.AnalysisStatus = "Unavailable";
            row.QualityLabel = "Unanalyzed";
            row.Notes = ex.Message;
            return row;
        }
    }

    private static async Task<ProbeResult> ProbeAsync(string path, CancellationToken ct)
    {
        Process? process = null;
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = ResolveFfprobePath(),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var arg in new[]
            {
                "-v", "error",
                "-show_error",
                "-show_entries",
                "format=duration,bit_rate,format_name:stream=index,codec_type,codec_name,profile,width,height,avg_frame_rate,r_frame_rate,bit_rate,pix_fmt,bits_per_raw_sample,color_transfer,color_primaries,color_space,channels,channel_layout,sample_rate,start_time:stream_tags=language,title:stream_disposition=default,forced:stream_side_data=side_data_type,dv_profile,dv_level",
                "-of", "json", path
            })
                start.ArgumentList.Add(arg);

            process = new Process { StartInfo = start };
            if (!process.Start())
                return new ProbeResult { ErrorMessage = "Could not start ffprobe." };

            var outputTask = process.StandardOutput.ReadToEndAsync(ct);
            var errorTask = process.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token);
            var output = await outputTask;
            var error = await errorTask;
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
                return new ProbeResult
                {
                    ErrorMessage = string.IsNullOrWhiteSpace(error)
                        ? "ffprobe returned no stream metadata." : error.Trim()
                };

            using var document = JsonDocument.Parse(output);
            var root = document.RootElement;
            var streams = root.TryGetProperty("streams", out var streamElement) &&
                          streamElement.ValueKind == JsonValueKind.Array
                ? streamElement.EnumerateArray().ToList() : [];
            var videoStreams = streams.Where(x => GetString(x, "codec_type") == "video").ToList();
            var audioStreams = streams.Where(x => GetString(x, "codec_type") == "audio").ToList();
            var subtitleStreams = streams.Where(x => GetString(x, "codec_type") == "subtitle").ToList();
            var video = videoStreams.FirstOrDefault();
            var audio = audioStreams.FirstOrDefault();
            var format = root.TryGetProperty("format", out var formatElement)
                ? formatElement : default;
            var audioTrackDetails = audioStreams.Select((stream, index) =>
            {
                var tags = GetObject(stream, "tags");
                var disposition = GetObject(stream, "disposition");
                var language = GetString(tags, "language") ?? "und";
                var title = GetString(tags, "title");
                var codec = GetString(stream, "codec_name") ?? "unknown";
                var channels = GetInt(stream, "channels");
                var layout = GetString(stream, "channel_layout");
                var sampleRate = GetInt(stream, "sample_rate");
                var bitrate = GetLong(stream, "bit_rate");
                var start = GetDouble(stream, "start_time");
                var isDefault = GetInt(disposition, "default") == 1;
                return new AudioTrackProbe(GetInt(stream, "index") ?? index, language, title, codec, channels, layout,
                    sampleRate, bitrate, start, isDefault);
            }).ToList();
            var subtitleTrackDetails = subtitleStreams.Select((stream, index) =>
            {
                var tags = GetObject(stream, "tags");
                var disposition = GetObject(stream, "disposition");
                return new SubtitleTrackProbe(GetInt(stream, "index") ?? index,
                    GetString(tags, "language") ?? "und", GetString(tags, "title"),
                    GetString(stream, "codec_name") ?? "unknown",
                    GetDouble(stream, "start_time"), GetInt(disposition, "default") == 1,
                    GetInt(disposition, "forced") == 1);
            }).ToList();
            var referenceStart = GetDouble(video, "start_time") ?? 0d;
            var audioOffsets = audioTrackDetails.Where(x => x.StartTime.HasValue)
                .Select(x => x.StartTime!.Value - referenceStart).ToList();
            var subtitleOffsets = subtitleTrackDetails.Where(x => x.StartTime.HasValue)
                .Select(x => x.StartTime!.Value - referenceStart).ToList();

            var duration = GetDouble(format, "duration");
            var bitrate = GetLong(format, "bit_rate");
            if (!bitrate.HasValue)
                bitrate = GetLong(video, "bit_rate");

            var fps = ParseFrameRate(GetString(video, "avg_frame_rate"));
            var transfer = GetString(video, "color_transfer") ?? "";
            var pixel = GetString(video, "pix_fmt") ?? "";
            var sideData = video.ValueKind == JsonValueKind.Object &&
                           video.TryGetProperty("side_data_list", out var sideDataElement) &&
                           sideDataElement.ValueKind == JsonValueKind.Array
                ? sideDataElement.EnumerateArray().ToList() : [];
            var sideDataTypes = sideData
                .Select(x => GetString(x, "side_data_type") ?? "")
                .ToList();
            var hasDolbyVision = sideData.Any(x =>
                (GetString(x, "side_data_type") ?? "").Contains("DOVI", StringComparison.OrdinalIgnoreCase) ||
                GetString(x, "dv_profile") is not null);
            var hasHdr10Plus = sideDataTypes.Any(x =>
                x.Contains("DYNAMIC HDR PLUS", StringComparison.OrdinalIgnoreCase) ||
                x.Contains("HDR10+", StringComparison.OrdinalIgnoreCase));
            var isPqHdr = transfer.Contains("smpte2084", StringComparison.OrdinalIgnoreCase);
            var dynamicRange = hasDolbyVision && hasHdr10Plus ? "Dolby Vision + HDR10+ metadata" :
                hasDolbyVision && isPqHdr ? "Dolby Vision (HDR10-compatible base)" :
                hasDolbyVision ? "Dolby Vision" :
                hasHdr10Plus ? "HDR10+" :
                isPqHdr ? "HDR10" :
                transfer.Contains("arib-std-b67", StringComparison.OrdinalIgnoreCase)
                    ? "HLG" : "SDR / Unknown";
            var rawDepth = GetInt(video, "bits_per_raw_sample");
            var bitDepth = rawDepth is > 0 ? rawDepth : ExtractBitDepth(pixel);

            return new ProbeResult
            {
                Succeeded = true,
                HasVideo = video.ValueKind == JsonValueKind.Object,
                VideoStreamCount = videoStreams.Count,
                AudioStreamCount = audioStreams.Count,
                SubtitleStreamCount = subtitleStreams.Count,
                AudioChannels = GetInt(audio, "channels"),
                AudioLayout = GetString(audio, "channel_layout"),
                AudioSampleRate = GetInt(audio, "sample_rate"),
                AudioBitrateBitsPerSecond = GetLong(audio, "bit_rate"),
                VideoBitrateBitsPerSecond = GetLong(video, "bit_rate"),
                AudioTrackDetails = audioTrackDetails,
                SubtitleTrackDetails = subtitleTrackDetails,
                AudioStartOffsetSeconds = audioOffsets.Count == 0 ? null : audioOffsets.Select(x => Math.Abs(x)).Max(),
                SubtitleStartOffsetSeconds = subtitleOffsets.Count == 0 ? null : subtitleOffsets.Select(x => Math.Abs(x)).Max(),
                VideoProfile = GetString(video, "profile"),
                PixelFormat = pixel,
                BitDepth = bitDepth,
                ColorPrimaries = GetString(video, "color_primaries"),
                ColorTransfer = transfer,
                Container = GetString(format, "format_name"),
                Width = GetInt(video, "width"),
                Height = GetInt(video, "height"),
                VideoCodec = GetString(video, "codec_name"),
                AudioCodec = GetString(audio, "codec_name"),
                FrameRate = fps,
                DurationSeconds = duration.HasValue ? (int?)Math.Round(duration.Value) : null,
                BitrateBitsPerSecond = bitrate,
                DynamicRange = dynamicRange
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { if (process is { HasExited: false }) process.Kill(true); } catch (InvalidOperationException) { }
            return new ProbeResult { ErrorMessage = "ffprobe timed out after 30 seconds." };
        }
        catch (OperationCanceledException)
        {
            try { if (process is { HasExited: false }) process.Kill(true); } catch (InvalidOperationException) { }
            throw;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new ProbeResult
            {
                ToolMissing = true,
                ErrorMessage = "ffprobe was not found. Install FFmpeg and add its bin folder to PATH."
            };
        }
        catch (JsonException ex)
        {
            return new ProbeResult { ErrorMessage = $"Could not parse ffprobe output: {ex.Message}" };
        }
        finally { process?.Dispose(); }
    }

    private static int Score(ProbeResult probe)
    {
        var height = probe.Height ?? 0;
        var score = height >= 2160 ? 48 : height >= 1440 ? 40 :
            height >= 1080 ? 32 : height >= 720 ? 22 : height >= 480 ? 12 : 4;

        var codec = probe.VideoCodec ?? "";
        if (codec.Contains("av1", StringComparison.OrdinalIgnoreCase) ||
            codec.Contains("hevc", StringComparison.OrdinalIgnoreCase) ||
            codec.Contains("h265", StringComparison.OrdinalIgnoreCase))
            score += 9;
        else if (codec.Contains("h264", StringComparison.OrdinalIgnoreCase))
            score += 6;

        var dynamicRange = probe.DynamicRange ?? "";
        if (dynamicRange.Contains("Dolby Vision", StringComparison.OrdinalIgnoreCase) ||
            dynamicRange.Contains("HDR10", StringComparison.OrdinalIgnoreCase) ||
            dynamicRange is "HLG" or "HDR") score += 8;
        if (probe.FrameRate >= 50) score += 5;
        else if (probe.FrameRate >= 23) score += 3;

        if (probe.BitrateBitsPerSecond.HasValue)
        {
            var mbps = probe.BitrateBitsPerSecond.Value / 1_000_000d;
            var threshold = height >= 2160 ? 18 : height >= 1080 ? 6 : height >= 720 ? 3 : 1.2;
            if (mbps >= threshold * 1.5) score += 12;
            else if (mbps >= threshold) score += 8;
            else if (mbps < threshold * 0.45) score -= 10;
        }

        if (string.IsNullOrWhiteSpace(probe.AudioCodec)) score -= 5;
        if (probe.BitDepth >= 10) score += 4;
        if (probe.AudioChannels >= 6) score += 3;
        if (probe.AudioSampleRate >= 48000) score += 1;
        var audioCodec = probe.AudioCodec ?? "";
        if (audioCodec.Contains("truehd", StringComparison.OrdinalIgnoreCase) ||
            audioCodec.Contains("dts", StringComparison.OrdinalIgnoreCase) ||
            audioCodec.Contains("flac", StringComparison.OrdinalIgnoreCase))
            score += 3;
        if (probe.AudioStreamCount > 1) score += 2;
        if (probe.SubtitleStreamCount > 0) score += 1;
        return Math.Clamp(score, 0, 100);
    }

    private static string BuildNotes(ProbeResult probe, int score, long actualSize, long storedSize)
    {
        var notes = new List<string>();
        if (!probe.Width.HasValue || !probe.Height.HasValue)
            notes.Add("Resolution metadata is incomplete.");
        if (!probe.BitrateBitsPerSecond.HasValue)
            notes.Add("Bitrate unavailable; quality score is less certain.");
        if (probe.AudioStreamCount == 0)
            notes.Add("No audio stream was found.");
        if (probe.BitDepth.HasValue && probe.BitDepth.Value < 10)
            notes.Add("Video is below 10-bit; HDR claims should be checked against source metadata.");
        if ((probe.DynamicRange ?? "").Contains("Dolby Vision", StringComparison.OrdinalIgnoreCase))
            notes.Add("Dolby Vision metadata detected; display compatibility depends on playback hardware and profile.");
        if ((probe.DynamicRange ?? "").Contains("HDR10+", StringComparison.OrdinalIgnoreCase))
            notes.Add("HDR10+ dynamic metadata detected when exposed by FFprobe; verify playback support on the target display.");
        if (!string.IsNullOrWhiteSpace(probe.ColorPrimaries) || !string.IsNullOrWhiteSpace(probe.ColorTransfer))
            notes.Add($"Color metadata: {probe.ColorPrimaries} / {probe.ColorTransfer}.");
        if (probe.AudioChannels.HasValue && probe.AudioChannels.Value <= 2)
            notes.Add("Audio is stereo or mono.");
        if (probe.AudioStartOffsetSeconds is > 0.5)
            notes.Add($"At least one audio stream starts more than 0.5 seconds from the first video stream (maximum absolute start offset: {probe.AudioStartOffsetSeconds:0.000}s). This is a timestamp warning, not proof of audible desynchronization.");
        if (probe.SubtitleStartOffsetSeconds is > 2)
            notes.Add($"At least one subtitle stream starts more than 2 seconds from the first video stream (maximum absolute start offset: {probe.SubtitleStartOffsetSeconds:0.000}s). This can be intentional for forced/late subtitles.");
        if (probe.VideoBitrateBitsPerSecond is null)
            notes.Add("Video-stream bitrate is unavailable; format bitrate may include audio and container overhead.");
        if (probe.AudioBitrateBitsPerSecond is > 0 and < 128000)
            notes.Add("Audio bitrate is low; verify whether this is an intentional compressed track.");
        if (probe.SubtitleStreamCount == 0)
            notes.Add("No embedded subtitle stream; external subtitles may still be available.");
        if (probe.VideoStreamCount > 1)
            notes.Add($"Multiple video streams detected ({probe.VideoStreamCount}).");
        if (probe.AudioStreamCount > 1)
            notes.Add($"Multiple audio tracks detected ({probe.AudioStreamCount}).");
        if (probe.DurationSeconds is < 60)
            notes.Add("Very short or missing duration; verify this is a complete feature file.");
        if (probe.DurationSeconds is > 0 && probe.BitrateBitsPerSecond is > 0)
        {
            var estimatedBytes = probe.BitrateBitsPerSecond.Value * probe.DurationSeconds.Value / 8d;
            var ratio = actualSize / Math.Max(1d, estimatedBytes);
            if (ratio < 0.65 || ratio > 1.5)
                notes.Add("File size and reported container bitrate/duration differ substantially. Container overhead, variable bitrate, sparse metadata or incomplete probing may explain this; verify before classifying the file as damaged.");
        }
        if (probe.FrameRate.HasValue && probe.FrameRate.Value < 10)
            notes.Add("Unusually low frame rate.");
        if (storedSize > 0 && actualSize != storedSize)
            notes.Add("Current file size differs from the indexed size.");
        if (score < 45)
            notes.Add("Low estimated quality; compare with other available versions.");
        if (notes.Count == 0)
            notes.Add("Stream metadata analyzed. Score is a heuristic, not a perceptual quality measurement.");
        return string.Join(" ", notes);
    }

    private static string ResolveFfprobePath()
    {
        string? configured = null;
        try { configured = new MovieManager.Modules.Settings.Services.SettingsService().LoadAsync().GetAwaiter().GetResult().FfprobeExecutablePath; }
        catch { /* Fallback to legacy environment variable. */ }
        if (string.IsNullOrWhiteSpace(configured)) configured = Environment.GetEnvironmentVariable("MOVIEMANAGER_FFPROBE_PATH");
        return string.IsNullOrWhiteSpace(configured) ? "ffprobe" : configured.Trim().Trim('"');
    }

    private static JsonElement GetObject(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.Object ? value : default;

    private static string? GetString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? GetInt(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(property, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        return int.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : null;
    }

    private static long? GetLong(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)
            ? result : null;

    private static double? GetDouble(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var result)
            ? result : null;

    private static double? ParseFrameRate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts = value.Split('/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator) &&
            denominator != 0)
            return numerator / denominator;
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var fps)
            ? fps : null;
    }

    private sealed class ProbeTarget
    {
        public string GroupKey { get; init; } = "";
        public string MediaKind { get; init; } = "";
        public string Title { get; init; } = "";
        public string FilePath { get; init; } = "";
        public long StoredSizeBytes { get; init; }
    }

    private sealed record AudioTrackProbe(int Index, string Language, string? Title, string Codec,
        int? Channels, string? Layout, int? SampleRate, long? Bitrate, double? StartTime, bool IsDefault);
    private sealed record SubtitleTrackProbe(int Index, string Language, string? Title, string Codec,
        double? StartTime, bool IsDefault, bool IsForced);

    private sealed class ProbeResult
    {
        public bool Succeeded { get; init; }
        public bool ToolMissing { get; init; }
        public bool HasVideo { get; init; }
        public int VideoStreamCount { get; init; }
        public int AudioStreamCount { get; init; }
        public int SubtitleStreamCount { get; init; }
        public int? AudioChannels { get; init; }
        public string? AudioLayout { get; init; }
        public int? AudioSampleRate { get; init; }
        public long? AudioBitrateBitsPerSecond { get; init; }
        public long? VideoBitrateBitsPerSecond { get; init; }
        public IReadOnlyList<AudioTrackProbe> AudioTrackDetails { get; init; } = [];
        public IReadOnlyList<SubtitleTrackProbe> SubtitleTrackDetails { get; init; } = [];
        public double? AudioStartOffsetSeconds { get; init; }
        public double? SubtitleStartOffsetSeconds { get; init; }
        public string? VideoProfile { get; init; }
        public string? PixelFormat { get; init; }
        public int? BitDepth { get; init; }
        public string? ColorPrimaries { get; init; }
        public string? ColorTransfer { get; init; }
        public string? Container { get; init; }
        public int? Width { get; init; }
        public int? Height { get; init; }
        public string? VideoCodec { get; init; }
        public string? AudioCodec { get; init; }
        public string? DynamicRange { get; init; }
        public double? FrameRate { get; init; }
        public int? DurationSeconds { get; init; }
        public long? BitrateBitsPerSecond { get; init; }
        public string? ErrorMessage { get; init; }
    }
}
