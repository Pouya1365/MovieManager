using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Read-only subtitle inspection for registered external and embedded subtitle tracks.
/// Does not rewrite subtitle content or modify database records.
/// </summary>
public sealed class SubtitleIntelligenceService
{
    private const int MaxTextBytes = 16 * 1024 * 1024;
    private static readonly Regex SrtCue = new(
        @"(?m)^\s*\d+\s*\r?\n\s*\d{2}:\d{2}:\d{2}[,.]\d{3}\s*-->\s*\d{2}:\d{2}:\d{2}[,.]\d{3}",
        RegexOptions.Compiled);
    private static readonly Regex VttCue = new(
        @"(?m)^\s*(?:\d{2}:)?\d{2}:\d{2}\.\d{3}\s*-->\s*(?:\d{2}:)?\d{2}:\d{2}\.\d{3}",
        RegexOptions.Compiled);
    private static readonly Regex AssDialogue = new(
        @"(?m)^Dialogue\s*:", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex TextTag = new(
        @"<[^>]+>|\{\\[^}]*\}", RegexOptions.Compiled);
    private static readonly Regex CueTime = new(
        @"(?<start>(?:\d{1,2}:)?\d{2}:\d{2}[,.]\d{3})\s*-->\s*(?<end>(?:\d{1,2}:)?\d{2}:\d{2}[,.]\d{3})",
        RegexOptions.Compiled);

    public async Task<SubtitleIntelligenceReport> AnalyzeAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var media = new List<MediaSource>();

        progress?.Report("Loading registered movie files...");
        media.AddRange(await db.MovieFiles.AsNoTracking().Select(x => new MediaSource
        {
            GroupKey = $"MovieFile:{x.Id}",
            MediaKind = "Movie",
            Owner = x.Movie!.TitleLocalized ?? x.Movie.TitleOriginal ?? $"Movie #{x.MovieId}",
            FilePath = x.FilePath
        }).ToListAsync(ct));

        progress?.Report("Loading registered episode files...");
        media.AddRange(await db.EpisodeFiles.AsNoTracking().Select(x => new MediaSource
        {
            GroupKey = $"EpisodeFile:{x.Id}",
            MediaKind = "Episode",
            Owner = (x.Episode!.Season!.TvSeries!.TitleLocalized ??
                     x.Episode.Season.TvSeries.TitleOriginal ?? $"Series #{x.Episode.Season.TvSeriesId}") +
                    $" · S{x.Episode.Season.SeasonNumber:00}E{x.Episode.EpisodeNumber:00}" +
                    (string.IsNullOrWhiteSpace(x.Episode.Name) ? "" : $" · {x.Episode.Name}"),
            FilePath = x.FilePath
        }).ToListAsync(ct));

        var sources = new List<SubtitleSource>();
        progress?.Report("Loading registered external subtitle records...");
        sources.AddRange(await db.SubtitleTracks.AsNoTracking()
            .Select(x => new SubtitleSource
            {
                GroupKey = $"MovieFile:{x.MovieFileId}",
                MediaKind = "Movie",
                Owner = x.MovieFile!.Movie!.TitleLocalized ?? x.MovieFile.Movie.TitleOriginal ?? $"Movie #{x.MovieFile.MovieId}",
                LanguageStored = x.LanguageCode,
                FilePath = x.FilePath,
                IsDefault = x.IsDefault,
                IsRegistered = true,
                IsForced = x.IsForced
            }).ToListAsync(ct));

        sources.AddRange(await db.EpisodeSubtitleTracks.AsNoTracking()
            .Select(x => new SubtitleSource
            {
                GroupKey = $"EpisodeFile:{x.EpisodeFileId}",
                MediaKind = "Episode",
                Owner = (x.EpisodeFile!.Episode!.Season!.TvSeries!.TitleLocalized ??
                         x.EpisodeFile.Episode.Season.TvSeries.TitleOriginal ??
                         $"Series #{x.EpisodeFile.Episode.Season.TvSeriesId}") +
                        $" · S{x.EpisodeFile.Episode.Season.SeasonNumber:00}E{x.EpisodeFile.Episode.EpisodeNumber:00}" +
                        (string.IsNullOrWhiteSpace(x.EpisodeFile.Episode.Name)
                            ? "" : $" · {x.EpisodeFile.Episode.Name}"),
                LanguageStored = x.LanguageCode,
                FilePath = x.FilePath ?? "",
                IsDefault = x.IsDefault,
                IsRegistered = true,
                IsForced = x.IsForced,
                IsEmbedded = !x.IsExternal,
                IsHearingImpaired = false,
                StreamIndex = x.StreamIndex,
                Codec = x.Codec
            }).ToListAsync(ct));

        // Probe each registered video once to discover embedded tracks, including movie tracks
        // which do not have a dedicated embedded-subtitle table in the current schema.
        var embeddedProbeAvailability = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < media.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = media[i];
            foreach (var existingTrack in sources.Where(x => x.IsEmbedded && x.GroupKey == item.GroupKey))
                existingTrack.FilePath = item.FilePath;
            progress?.Report($"Inspecting embedded subtitle streams {i + 1}/{media.Count}: {Path.GetFileName(item.FilePath)}");
            var probeResult = await ProbeEmbeddedSubtitlesAsync(item, ct);
            embeddedProbeAvailability[item.GroupKey] = probeResult.Succeeded;
            foreach (var externalSource in sources.Where(x => x.GroupKey == item.GroupKey && !x.IsEmbedded))
                externalSource.MediaDurationSeconds = probeResult.MediaDurationSeconds;
            foreach (var track in probeResult.Tracks)
            {
                var existingEmbedded = sources.FirstOrDefault(x => x.IsEmbedded &&
                    x.GroupKey == item.GroupKey &&
                    (x.StreamIndex == track.StreamIndex ||
                     (!x.StreamIndex.HasValue &&
                      string.Equals(x.Codec, track.Codec, StringComparison.OrdinalIgnoreCase) &&
                      string.Equals(x.LanguageStored, track.Language, StringComparison.OrdinalIgnoreCase))));
                if (existingEmbedded is not null)
                {
                    existingEmbedded.FilePath = item.FilePath;
                    existingEmbedded.IsEmbeddedVerified = true;
                    existingEmbedded.MediaDurationSeconds = track.MediaDurationSeconds;
                    existingEmbedded.TrackStartSeconds = track.StartSeconds;
                    existingEmbedded.TrackDurationSeconds = track.DurationSeconds;
                    existingEmbedded.Codec ??= track.Codec;
                    existingEmbedded.IsForced |= track.IsForced;
                    existingEmbedded.IsHearingImpaired |= track.IsHearingImpaired;
                    continue;
                }
                sources.Add(new SubtitleSource
                {
                    GroupKey = item.GroupKey,
                    MediaKind = item.MediaKind,
                    Owner = item.Owner,
                    LanguageStored = track.Language,
                    FilePath = item.FilePath,
                    IsDefault = track.IsDefault,
                    IsForced = track.IsForced,
                    IsEmbedded = true,
                    IsEmbeddedVerified = true,
                    IsRegistered = true,
                    IsHearingImpaired = track.IsHearingImpaired,
                    StreamIndex = track.StreamIndex,
                    Codec = track.Codec,
                    MediaDurationSeconds = track.MediaDurationSeconds,
                    TrackStartSeconds = track.StartSeconds,
                    TrackDurationSeconds = track.DurationSeconds
                });
            }
        }

        // Discover adjacent sidecar files even when they have not yet been linked in the catalog.
        // These are suggestions only; discovery never writes database records.
        foreach (var item in media)
        {
            foreach (var sidecar in DiscoverAdjacentSidecars(item.FilePath))
            {
                if (sources.Any(x => x.GroupKey == item.GroupKey &&
                    !string.IsNullOrWhiteSpace(x.FilePath) &&
                    PathsEqual(x.FilePath, sidecar)))
                    continue;

                sources.Add(new SubtitleSource
                {
                    GroupKey = item.GroupKey,
                    MediaKind = item.MediaKind,
                    Owner = item.Owner,
                    LanguageStored = InferLanguageFromFilename(sidecar),
                    FilePath = sidecar,
                    IsRegistered = false,
                    IsForced = HasTrackMarker(sidecar, "forced"),
                    IsHearingImpaired = HasTrackMarker(sidecar, "sdh", "hi", "hearing-impaired", "cc")
                });
            }
        }

        var rows = new List<SubtitleIntelligenceRow>(sources.Count + media.Count);
        for (var i = 0; i < sources.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var source = sources[i];
            progress?.Report($"Analyzing subtitle {i + 1}/{sources.Count}: {Path.GetFileName(source.FilePath)}");
            rows.Add(await AnalyzeOneAsync(source, ct));
        }

        // A media file with no registered or embedded subtitle gets an explicit Missing row.
        foreach (var item in media)
        {
            if (rows.Any(x => x.GroupKey == item.GroupKey &&
                              x.Status != "Missing" && x.Status != "Unavailable" && x.Status != "Unanalyzed"))
                continue;

            if (!rows.Any(x => x.GroupKey == item.GroupKey))
            {
                var probeSucceeded = embeddedProbeAvailability.TryGetValue(item.GroupKey, out var succeeded) && succeeded;
                rows.Add(new SubtitleIntelligenceRow
                {
                    MediaKind = item.MediaKind,
                    Owner = item.Owner,
                    FilePath = item.FilePath,
                    GroupKey = item.GroupKey,
                    IsRegistered = false,
                    Status = probeSucceeded ? "Missing" : "Unavailable",
                    Recommendation = probeSucceeded
                        ? "No registered external or embedded subtitle track was found."
                        : "Configure FFprobe or check media access before confirming subtitle absence.",
                    Details = probeSucceeded
                        ? "FFprobe found no embedded subtitle stream and no external subtitle record is registered."
                        : "Embedded tracks could not be verified because FFprobe was unavailable or the media could not be probed. This is not proof that subtitles are absent."
                });
            }
        }

        foreach (var duplicateGroup in rows.Where(x => !x.IsEmbedded &&
                                                        !string.IsNullOrWhiteSpace(x.Sha256) &&
                                                        x.Status is "Analyzed" or "Warning")
                     .GroupBy(x => x.Sha256, StringComparer.OrdinalIgnoreCase)
                     .Where(x => x.Count() > 1))
        {
            foreach (var duplicate in duplicateGroup)
            {
                duplicate.Status = "Duplicate";
                duplicate.Recommendation = "Byte-identical subtitle found; review before unlinking any record.";
                duplicate.Details = $"Same SHA-256 content is referenced by {duplicateGroup.Count()} subtitle record(s). " +
                                    duplicate.Details;
            }
        }

        foreach (var group in rows.Where(x => x.Status is "Analyzed" or "Duplicate" or "Embedded")
                     .GroupBy(x => x.GroupKey, StringComparer.OrdinalIgnoreCase))
        {
            var preferred = group.OrderByDescending(x => x.IsDefault)
                .ThenByDescending(x => x.LanguageDetected == "Persian")
                .ThenByDescending(x => x.LanguageDetected.Contains("English", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(x => x.IsEmbedded)
                .FirstOrDefault();
            if (preferred is not null)
            {
                const string note = "Preferred candidate based on default flag, language and track availability; verify playback.";
                preferred.Recommendation = string.IsNullOrWhiteSpace(preferred.Recommendation)
                    ? note : preferred.Recommendation + " " + note;
            }
        }

        progress?.Report("Subtitle intelligence analysis complete.");
        return new SubtitleIntelligenceReport
        {
            Rows = rows.OrderBy(x => StatusOrder(x.Status))
                .ThenBy(x => x.Owner, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.LanguageDetected)
                .ToList()
        };
    }

    private static async Task<SubtitleIntelligenceRow> AnalyzeOneAsync(SubtitleSource source, CancellationToken ct)
    {
        var row = new SubtitleIntelligenceRow
        {
            MediaKind = source.MediaKind,
            Owner = source.Owner,
            LanguageStored = source.LanguageStored,
            FilePath = source.FilePath,
            IsDefault = source.IsDefault,
            IsForced = source.IsForced || (!source.IsEmbedded && HasTrackMarker(source.FilePath, "forced")),
            IsEmbedded = source.IsEmbedded,
            IsEmbeddedVerified = source.IsEmbeddedVerified,
            IsRegistered = source.IsRegistered,
            IsHearingImpaired = source.IsHearingImpaired ||
                (!source.IsEmbedded && HasTrackMarker(source.FilePath, "sdh", "hi", "hearing-impaired", "cc")),
            StreamIndex = source.StreamIndex,
            GroupKey = source.GroupKey
        };

        if (source.IsEmbedded)
        {
            if (!source.IsEmbeddedVerified)
            {
                row.Status = "Unavailable";
                row.TimingStatus = "Not checked";
                row.Recommendation = "An embedded subtitle record exists, but FFprobe could not verify the current stream.";
                row.Details = File.Exists(source.FilePath)
                    ? "The catalog contains an embedded subtitle record, but the current media probe did not confirm its stream index/codec/language."
                    : "The source media file is missing or inaccessible; the embedded subtitle record cannot be verified.";
                return row;
            }

            row.Format = string.IsNullOrWhiteSpace(source.Codec) ? "Embedded" : source.Codec.ToUpperInvariant();
            row.EncodingName = "Container stream";
            row.LanguageDetected = NormalizeLanguage(source.LanguageStored);
            row.Status = "Embedded";
            row.TimingStatus = EvaluateEmbeddedTiming(source);
            row.Details = $"Embedded subtitle stream #{source.StreamIndex?.ToString() ?? "?"}. " +
                          $"Language: {source.LanguageStored}; codec: {source.Codec ?? "unknown"}." +
                          (source.IsHearingImpaired ? " Hearing-impaired/SDH disposition is set." : "") +
                          (source.IsForced ? " Forced disposition is set." : "");
            row.Recommendation = "Embedded track detected. Review language, forced/SDH flags and playback rendering.";
            if (row.TimingStatus == "Warning")
                row.Details += " Stream timestamps fall outside the media duration tolerance.";
            return row;
        }

        if (string.IsNullOrWhiteSpace(source.FilePath) || !File.Exists(source.FilePath))
        {
            row.Status = "Missing";
            row.Recommendation = "Relink or replace this subtitle file.";
            row.Details = "The registered external subtitle path does not exist.";
            return row;
        }

        try
        {
            var info = new FileInfo(source.FilePath);
            info.Refresh();
            var initialLength = info.Length;
            var initialWrite = info.LastWriteTimeUtc;
            if (initialLength == 0)
            {
                row.Status = "Invalid";
                row.Recommendation = "Replace this empty subtitle file.";
                row.Details = "File exists but contains zero bytes.";
                return row;
            }

            var extension = Path.GetExtension(source.FilePath).ToLowerInvariant();
            if (initialLength > 64L * 1024 * 1024)
            {
                row.Status = "Unanalyzed";
                row.Recommendation = "Manual inspection required; file exceeds the safe automatic subtitle-analysis limit.";
                row.Details = $"File size is {initialLength:N0} bytes; automatic hashing/text inspection is limited to 64 MiB.";
                row.Format = DetectFormat(source.FilePath, "");
                return row;
            }

            row.Sha256 = await ComputeSha256Async(source.FilePath, ct);
            if (extension == ".sup" || (extension == ".sub" && IsLikelyBinarySubtitle(source.FilePath, initialLength)))
            {
                row.Format = extension == ".sup" ? "PGS bitmap" : "VobSub bitmap (likely)";
                row.EncodingName = "Binary subtitle";
                row.Status = "Unanalyzed";
                row.LanguageDetected = NormalizeLanguage(source.LanguageStored);
                row.Recommendation = "Bitmap subtitle detected. Text language, cue contents and OCR are not analyzed.";
                row.Details = "The file appears to be image-based. Its presence and SHA-256 were checked, but OCR and visual timing validation are not performed.";
                return row;
            }

            if (initialLength > MaxTextBytes)
            {
                row.Status = "Unanalyzed";
                row.Recommendation = "Inspect manually; file exceeds the automatic text-analysis limit.";
                row.Details = $"File size is {initialLength:N0} bytes; text analysis is limited to {MaxTextBytes:N0} bytes.";
                row.Format = DetectFormat(source.FilePath, "");
                return row;
            }

            var bytes = await File.ReadAllBytesAsync(source.FilePath, ct);
            info.Refresh();
            if (!info.Exists || info.Length != initialLength || info.LastWriteTimeUtc != initialWrite)
            {
                row.Status = "Unanalyzed";
                row.Recommendation = "Run analysis again after the subtitle file stops changing.";
                row.Details = "The subtitle changed while it was being read; analysis results were discarded.";
                row.Sha256 = "";
                return row;
            }

            var decoded = DecodeText(bytes);
            row.EncodingName = decoded.EncodingName;
            row.Format = DetectFormat(source.FilePath, decoded.Text);
            row.CueCount = CountCues(row.Format, decoded.Text);
            var plainText = CleanText(decoded.Text);
            row.TextLineCount = plainText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
            var textLanguage = DetectLanguage(plainText);
            var metadataLanguage = NormalizeLanguage(source.LanguageStored);
            row.LanguageDetected = textLanguage;
            if (metadataLanguage != "Unknown" &&
                (textLanguage is "Unknown" or "Latin script (language uncertain)" or
                    "Arabic-script (Persian/Arabic/Urdu)"))
                row.LanguageDetected = metadataLanguage;
            row.TimingStatus = AnalyzeCueTiming(row.Format, decoded.Text, source.MediaDurationSeconds, out var timingDetails);

            if (decoded.HadDecodingErrors)
            {
                row.Status = "Invalid";
                row.Recommendation = "Convert to UTF-8 or UTF-8 with BOM after making a backup.";
                row.Details = "Text could not be decoded as strict UTF-8/UTF-16. Display may contain replacement characters.";
                return row;
            }

            if (string.IsNullOrWhiteSpace(plainText))
            {
                row.Status = "Invalid";
                row.Recommendation = "Replace or repair this subtitle; no readable text was found.";
                row.Details = "No readable subtitle text remains after removing format markup.";
                return row;
            }

            if (row.CueCount == 0)
            {
                row.Status = "Warning";
                row.Recommendation = "Check whether this is a valid subtitle format or a plain-text transcript.";
                row.Details = "No recognizable cue timing/dialogue records were detected.";
                return row;
            }

            if (row.LanguageDetected == "Unknown")
            {
                row.Status = "Warning";
                row.Recommendation = "Set the language manually after reviewing the subtitle.";
                row.Details = "Not enough script-specific characters were found for a reliable language guess. " + timingDetails;
                return row;
            }

            row.Status = "Analyzed";
            row.Recommendation = row.LanguageDetected == "Persian"
                ? "Persian text detected; verify rendering and synchronization in playback."
                : row.LanguageDetected.Contains("English", StringComparison.OrdinalIgnoreCase)
                    ? "English text detected; verify synchronization in playback."
                    : "Language detected heuristically; verify before relying on the result.";
            row.Details = (decoded.HadBom
                ? "Encoding marker detected. Language detection is heuristic."
                : "No byte-order mark detected. Language detection is heuristic.") + " " + timingDetails;
            if (!source.IsRegistered)
                row.Recommendation = "Adjacent subtitle discovered but not linked in the catalog. Review it before importing or linking.";
            return row;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            row.Status = "Unavailable";
            row.Recommendation = "Check file permissions or storage availability.";
            row.Details = ex.Message;
            return row;
        }
    }

    private static string EvaluateEmbeddedTiming(SubtitleSource source)
    {
        if (!source.MediaDurationSeconds.HasValue ||
            !source.TrackStartSeconds.HasValue && !source.TrackDurationSeconds.HasValue)
            return "Not checked";

        var start = source.TrackStartSeconds ?? 0;
        var end = source.TrackDurationSeconds.HasValue
            ? start + source.TrackDurationSeconds.Value : start;
        if (start < -2 || end > source.MediaDurationSeconds.Value + 30)
            return "Warning";
        return "Within media duration";
    }

    private static string AnalyzeCueTiming(string format, string text, double? mediaDuration, out string details)
    {
        if (format is not ("SRT" or "WebVTT"))
        {
            details = "Cue timing validation is not available for this subtitle format.";
            return "Not checked";
        }

        var matches = CueTime.Matches(text);
        if (matches.Count == 0)
        {
            details = "No timestamp pairs were available for timing validation.";
            return "Warning";
        }

        var previousStart = -1d;
        var invalid = 0;
        var outOfRange = 0;
        foreach (Match match in matches)
        {
            if (!TryParseTimestamp(match.Groups["start"].Value, out var start) ||
                !TryParseTimestamp(match.Groups["end"].Value, out var end) || end <= start)
            {
                invalid++;
                continue;
            }

            if (start < previousStart) invalid++;
            previousStart = start;
            if (mediaDuration.HasValue && (start < -0.5 || end > mediaDuration.Value + 30))
                outOfRange++;
        }

        if (invalid > 0 || outOfRange > 0)
        {
            details = $"Timing structure warning: {invalid} invalid/out-of-order cue(s), {outOfRange} cue(s) outside the media duration tolerance.";
            return "Warning";
        }

        details = $"Validated {matches.Count:N0} timestamp pair(s); cue order and media-duration bounds look plausible. This does not prove audio/video synchronization.";
        return "OK";
    }

    private static bool TryParseTimestamp(string value, out double seconds)
    {
        seconds = 0;
        value = value.Replace(',', '.');
        var parts = value.Split(':');
        if (parts.Length is not (2 or 3)) return false;
        var hour = parts.Length == 3 ? parts[0] : "0";
        var minute = parts.Length == 3 ? parts[1] : parts[0];
        var second = parts.Length == 3 ? parts[2] : parts[1];
        if (!int.TryParse(hour, NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) ||
            !int.TryParse(minute, NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ||
            !double.TryParse(second, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ||
            m > 59 || s < 0 || s >= 60) return false;
        seconds = h * 3600d + m * 60d + s;
        return true;
    }

    private static async Task<EmbeddedProbeResult> ProbeEmbeddedSubtitlesAsync(
        MediaSource media, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(media.FilePath) || !File.Exists(media.FilePath))
            return new EmbeddedProbeResult(false, [], null);

        Process? process = null;
        try
        {
            var executable = Environment.GetEnvironmentVariable("MOVIEMANAGER_FFPROBE_PATH");
            var start = new ProcessStartInfo
            {
                FileName = string.IsNullOrWhiteSpace(executable) ? "ffprobe" : executable.Trim().Trim('"'),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var arg in new[] { "-v", "error", "-show_streams", "-show_format", "-of", "json", media.FilePath })
                start.ArgumentList.Add(arg);

            process = new Process { StartInfo = start };
            if (!process.Start()) return new EmbeddedProbeResult(false, [], null);
            var outputTask = process.StandardOutput.ReadToEndAsync(ct);
            var errorTask = process.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            await process.WaitForExitAsync(timeout.Token);
            var output = await outputTask;
            _ = await errorTask;
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
                return new EmbeddedProbeResult(false, [], null);

            using var doc = JsonDocument.Parse(output);
            var root = doc.RootElement;
            var duration = ReadDouble(root, "format", "duration");
            if (!root.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array)
                return new EmbeddedProbeResult(true, [], duration);

            var result = new List<EmbeddedSubtitleProbe>();
            foreach (var stream in streams.EnumerateArray())
            {
                if (ReadString(stream, "codec_type") != "subtitle") continue;
                var tags = ReadObject(stream, "tags");
                var disposition = ReadObject(stream, "disposition");
                var streamDuration = ReadDouble(stream, "duration");
                result.Add(new EmbeddedSubtitleProbe(
                    ReadInt(stream, "index") ?? -1,
                    ReadString(tags, "language") ?? "und",
                    ReadString(stream, "codec_name") ?? "unknown",
                    ReadInt(disposition, "default") == 1,
                    ReadInt(disposition, "forced") == 1,
                    ReadInt(disposition, "hearing_impaired") == 1 ||
                        ReadInt(disposition, "captions") == 1,
                    duration,
                    ReadDouble(stream, "start_time"),
                    streamDuration));
            }
            return new EmbeddedProbeResult(true, result, duration);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { if (process is { HasExited: false }) process.Kill(true); } catch (InvalidOperationException) { }
            return new EmbeddedProbeResult(false, [], null);
        }
        catch (OperationCanceledException)
        {
            try { if (process is { HasExited: false }) process.Kill(true); } catch (InvalidOperationException) { }
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   System.ComponentModel.Win32Exception or JsonException or InvalidOperationException or
                                   System.Security.SecurityException)
        {
            return new EmbeddedProbeResult(false, [], null);
        }
        finally { process?.Dispose(); }
    }

    private static JsonElement ReadObject(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.Object ? value : default;

    private static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? ReadInt(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        int.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)
            ? result : null;

    private static double? ReadDouble(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var result)
            ? result : null;

    private static double? ReadDouble(JsonElement element, string parent, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(parent, out var nested)
            ? ReadDouble(nested, property) : null;

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
    }

    private static DecodedSubtitle DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return new DecodedSubtitle(new UTF8Encoding(true, true).GetString(bytes, 3, bytes.Length - 3), "UTF-8 BOM", true, false);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return new DecodedSubtitle(new UnicodeEncoding(false, true, true).GetString(bytes, 2, bytes.Length - 2), "UTF-16 LE", true, false);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return new DecodedSubtitle(new UnicodeEncoding(true, true, true).GetString(bytes, 2, bytes.Length - 2), "UTF-16 BE", true, false);

        try
        {
            return new DecodedSubtitle(new UTF8Encoding(false, true).GetString(bytes), "UTF-8", false, false);
        }
        catch (DecoderFallbackException)
        {
            return new DecodedSubtitle(Encoding.UTF8.GetString(bytes), "Invalid UTF-8 / legacy encoding suspected", false, true);
        }
    }

    private static string DetectFormat(string path, string text)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".srt") return "SRT";
        if (ext == ".vtt" || text.TrimStart().StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase)) return "WebVTT";
        if (ext == ".ass" || ext == ".ssa" || text.Contains("[Events]", StringComparison.OrdinalIgnoreCase)) return "ASS/SSA";
        if (ext == ".sub") return "SUB";
        return ext.TrimStart('.').ToUpperInvariant() is { Length: > 0 } value ? value : "Unknown";
    }

    private static int CountCues(string format, string text) => format switch
    {
        "SRT" => SrtCue.Matches(text).Count,
        "WebVTT" => VttCue.Matches(text).Count,
        "ASS/SSA" => AssDialogue.Matches(text).Count,
        _ => 0
    };

    private static string CleanText(string text)
    {
        var withoutTags = TextTag.Replace(text, " ");
        var lines = withoutTags.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 &&
                !Regex.IsMatch(line, @"^\d+$") &&
                !Regex.IsMatch(line, @"^\d{2}:\d{2}:\d{2}[,.]\d{3}\s*-->") &&
                !Regex.IsMatch(line, @"^(WEBVTT|NOTE|STYLE|\[Events\]|\[Script Info\])$", RegexOptions.IgnoreCase) &&
                !line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase));
        return string.Join('\n', lines);
    }

    private static string DetectLanguage(string text)
    {
        var letters = text.Where(char.IsLetter).ToList();
        if (letters.Count < 8) return "Unknown";

        var arabicScript = letters.Count(c => c is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F');
        var latinScript = letters.Count(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z');
        var cyrillic = letters.Count(c => c is >= '\u0400' and <= '\u04FF');
        var greek = letters.Count(c => c is >= '\u0370' and <= '\u03FF');
        var hebrew = letters.Count(c => c is >= '\u0590' and <= '\u05FF');
        var devanagari = letters.Count(c => c is >= '\u0900' and <= '\u097F');
        var cjk = letters.Count(c => c is >= '\u4E00' and <= '\u9FFF' or >= '\u3040' and <= '\u30FF' or >= '\uAC00' and <= '\uD7AF');
        var total = Math.Max(1, letters.Count);

        if (arabicScript / (double)total >= 0.30)
        {
            var persianSpecific = letters.Count(c => "پچژگکی".Contains(c));
            return persianSpecific > 0 ? "Persian" : "Arabic-script (Persian/Arabic/Urdu)";
        }
        if (cyrillic / (double)total >= 0.35) return "Cyrillic script";
        if (greek / (double)total >= 0.35) return "Greek";
        if (hebrew / (double)total >= 0.35) return "Hebrew";
        if (devanagari / (double)total >= 0.35) return "Devanagari script";
        if (cjk / (double)total >= 0.25) return "CJK script";

        if (latinScript / (double)total >= 0.45)
        {
            var words = Regex.Matches(text.ToLowerInvariant(), @"\b[\p{L}']+\b")
                .Cast<Match>().Select(x => x.Value).ToHashSet(StringComparer.Ordinal);
            var dictionaries = new Dictionary<string, string[]>
            {
                ["English"] = ["the", "and", "you", "that", "this", "with", "have", "what", "not", "are", "for", "but", "was", "your"],
                ["French"] = ["le", "la", "les", "des", "une", "est", "pas", "vous", "que", "qui", "dans", "pour", "avec"],
                ["German"] = ["der", "die", "das", "und", "ist", "nicht", "ich", "du", "mit", "ein", "eine", "was", "wir"],
                ["Spanish"] = ["el", "la", "los", "las", "que", "de", "no", "una", "por", "para", "con", "está", "como"],
                ["Italian"] = ["il", "lo", "la", "gli", "che", "non", "una", "per", "con", "sono", "come", "questo"],
                ["Portuguese"] = ["o", "os", "as", "que", "não", "uma", "para", "com", "você", "está", "por", "mais"]
            };
            var ranked = dictionaries.Select(x => new
                {
                    Language = x.Key,
                    Score = x.Value.Count(words.Contains)
                })
                .OrderByDescending(x => x.Score).First();
            if (ranked.Score >= 3) return ranked.Language;
            return "Latin script (language uncertain)";
        }

        return "Unknown";
    }

    private static bool PathsEqual(string left, string right)
    {
        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static IReadOnlyList<string> DiscoverAdjacentSidecars(string mediaPath)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(mediaPath) || !File.Exists(mediaPath)) return result;

        try
        {
            var directory = Path.GetDirectoryName(mediaPath) ?? "";
            var mediaStem = Path.GetFileNameWithoutExtension(mediaPath);
            if (!Directory.Exists(directory) || string.IsNullOrWhiteSpace(mediaStem)) return result;

            foreach (var candidate in Directory.EnumerateFiles(directory))
            {
                var extension = Path.GetExtension(candidate);
                if (!new[] { ".srt", ".ass", ".ssa", ".vtt", ".sub", ".sup" }
                    .Contains(extension, StringComparer.OrdinalIgnoreCase))
                    continue;

                var candidateStem = Path.GetFileNameWithoutExtension(candidate);
                if (candidateStem.Equals(mediaStem, StringComparison.OrdinalIgnoreCase) ||
                    candidateStem.StartsWith(mediaStem + ".", StringComparison.OrdinalIgnoreCase) ||
                    candidateStem.StartsWith(mediaStem + " ", StringComparison.OrdinalIgnoreCase) ||
                    candidateStem.StartsWith(mediaStem + "_", StringComparison.OrdinalIgnoreCase) ||
                    candidateStem.StartsWith(mediaStem + "-", StringComparison.OrdinalIgnoreCase))
                    result.Add(candidate);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            // An inaccessible media directory should not abort the full library report.
        }

        return result;
    }

    private static string InferLanguageFromFilename(string path)
    {
        var tokens = Path.GetFileNameWithoutExtension(path)
            .Split(new[] { '.', ' ', '_', '-' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var token in tokens.Reverse())
        {
            var code = token.ToLowerInvariant();
            if (code is "fa" or "per" or "fas") return "fa";
            if (code is "en" or "eng") return "en";
            if (code is "ar" or "ara") return "ar";
            if (code is "ur" or "urd") return "ur";
        }
        return "und";
    }

    private static bool HasTrackMarker(string path, params string[] markers)
    {
        var name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        return markers.Any(marker => Regex.IsMatch(name,
            $@"(?:^|[ ._\-]){Regex.Escape(marker.ToLowerInvariant())}(?:$|[ ._\-])",
            RegexOptions.IgnoreCase));
    }

    private static bool IsLikelyBinarySubtitle(string path, long length)
    {
        if (length > 1024 * 1024) return true;
        try
        {
            var sample = File.ReadAllBytes(path).Take(4096).ToArray();
            return sample.Any(x => x == 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return true; }
    }

    private static string NormalizeLanguage(string? language) => (language ?? "").Trim().ToLowerInvariant() switch
    {
        "fa" or "per" or "fas" => "Persian",
        "en" or "eng" => "English",
        "ar" or "ara" => "Arabic",
        "ur" or "urd" => "Urdu",
        "und" or "" => "Unknown",
        var other => other.ToUpperInvariant() + " (metadata)"
    };

    private static int StatusOrder(string status) => status switch
    {
        "Invalid" => 0, "Missing" => 1, "Duplicate" => 2,
        "Warning" => 3, "Unavailable" => 4, "Unanalyzed" => 5,
        "Embedded" => 6, _ => 7
    };

    private sealed class MediaSource
    {
        public string GroupKey { get; init; } = "";
        public string MediaKind { get; init; } = "";
        public string Owner { get; init; } = "";
        public string FilePath { get; init; } = "";
    }

    private sealed class SubtitleSource
    {
        public string GroupKey { get; init; } = "";
        public string MediaKind { get; init; } = "";
        public string Owner { get; init; } = "";
        public string LanguageStored { get; init; } = "";
        public string FilePath { get; set; } = "";
        public bool IsDefault { get; init; }
        public bool IsForced { get; set; }
        public bool IsEmbedded { get; init; }
        public bool IsEmbeddedVerified { get; set; }
        public bool IsRegistered { get; init; } = true;
        public bool IsHearingImpaired { get; set; }
        public int? StreamIndex { get; init; }
        public string? Codec { get; set; }
        public string? Format { get; init; }
        public double? MediaDurationSeconds { get; set; }
        public double? TrackStartSeconds { get; set; }
        public double? TrackDurationSeconds { get; set; }
    }

    private sealed record EmbeddedSubtitleProbe(int StreamIndex, string Language, string Codec,
        bool IsDefault, bool IsForced, bool IsHearingImpaired, double? MediaDurationSeconds,
        double? StartSeconds, double? DurationSeconds);
    private sealed record EmbeddedProbeResult(bool Succeeded, IReadOnlyList<EmbeddedSubtitleProbe> Tracks,
        double? MediaDurationSeconds);

    private sealed record DecodedSubtitle(string Text, string EncodingName, bool HadBom, bool HadDecodingErrors);
}
