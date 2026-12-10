using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Local, offline speech-to-subtitle alignment using FFmpeg and whisper.cpp.
/// No media or subtitle content is sent to a remote service.
/// </summary>
public sealed class AudioSubtitleAlignmentService
{
    private const int MaxMediaHours = 4;
    private const int MaxSubtitleBytes = 32 * 1024 * 1024;
    private const double MinimumTextConfidence = 0.42;
    private static readonly Regex CueRegex = new(
        @"(?m)^(?<start>(?:\d{2,}:)?\d{2}:\d{2}[,.]\d{3})\s*-->\s*(?<end>(?:\d{2,}:)?\d{2}:\d{2}[,.]\d{3})[^\r\n]*\r?\n(?<body>.*?)(?=\r?\n\s*\r?\n|\z)",
        RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.CultureInvariant);
    private static readonly Regex TokenRegex = new(@"[\p{L}\p{N}]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly SubtitleSyncEngine _syncEngine = new();

    public async Task<AudioSubtitleAlignmentResult> AnalyzeAsync(
        string mediaPath,
        string? externalSubtitlePath,
        int? embeddedSubtitleStreamIndex,
        string ffmpegPath,
        string whisperCliPath,
        string whisperModelPath,
        double? mediaDurationSeconds = null,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(mediaPath) || !File.Exists(mediaPath))
            throw new FileNotFoundException("The media file could not be found.", mediaPath);
        if (string.IsNullOrWhiteSpace(ffmpegPath))
            throw new ArgumentException("Select ffmpeg.exe or add FFmpeg to PATH.", nameof(ffmpegPath));
        if (string.IsNullOrWhiteSpace(whisperCliPath))
            throw new ArgumentException("Select whisper-cli.exe or add it to PATH.", nameof(whisperCliPath));
        if (string.IsNullOrWhiteSpace(whisperModelPath) || !File.Exists(whisperModelPath))
            throw new FileNotFoundException("Select a valid local Whisper model file (GGML format).", whisperModelPath);

        var workDirectory = Path.Combine(Path.GetTempPath(), "MovieManager-AudioSync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDirectory);
        try
        {
            var subtitlePath = externalSubtitlePath;
            if (!string.IsNullOrWhiteSpace(subtitlePath) && File.Exists(subtitlePath))
            {
                var info = new FileInfo(subtitlePath);
                if (info.Length > MaxSubtitleBytes)
                    throw new InvalidDataException("The subtitle file is larger than the 32 MiB safety limit.");
            }
            else
            {
                if (!embeddedSubtitleStreamIndex.HasValue || embeddedSubtitleStreamIndex.Value < 0)
                    throw new FileNotFoundException("This track has no accessible external subtitle file or FFmpeg stream index.");
                subtitlePath = Path.Combine(workDirectory, "embedded-subtitle.srt");
                progress?.Report("Extracting the selected embedded subtitle stream with FFmpeg…");
                await RunProcessAsync(ffmpegPath, new[]
                {
                    "-hide_banner", "-loglevel", "error", "-y", "-i", mediaPath,
                    "-map", "0:" + embeddedSubtitleStreamIndex.Value.ToString(CultureInfo.InvariantCulture),
                    "-t", (MaxMediaHours * 3600).ToString(CultureInfo.InvariantCulture),
                    "-f", "srt", subtitlePath
                }, TimeSpan.FromMinutes(5), cancellationToken);
            }

            var cues = await ReadCuesAsync(subtitlePath!, cancellationToken);
            if (cues.Count < 2)
                throw new InvalidDataException("At least two readable subtitle cues are required for audio alignment.");

            var audioPath = Path.Combine(workDirectory, "audio-16khz-mono.wav");
            progress?.Report("Extracting mono 16 kHz audio from the media file…");
            await RunProcessAsync(ffmpegPath, new[]
            {
                "-hide_banner", "-loglevel", "error", "-y", "-i", mediaPath,
                "-vn", "-t", (MaxMediaHours * 3600).ToString(CultureInfo.InvariantCulture),
                "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", audioPath
            }, TimeSpan.FromMinutes(10), cancellationToken);

            if (!File.Exists(audioPath) || new FileInfo(audioPath).Length < 1024)
                throw new InvalidDataException("FFmpeg did not produce a usable audio stream.");

            var outputPrefix = Path.Combine(workDirectory, "whisper-transcript");
            progress?.Report("Running local Whisper speech recognition. Processing time depends on the model and hardware…");
            await RunProcessAsync(whisperCliPath, new[]
            {
                "-m", whisperModelPath, "-f", audioPath,
                "-oj", "-of", outputPrefix, "-np"
            }, TimeSpan.FromMinutes(45), cancellationToken);

            var jsonPath = outputPrefix + ".json";
            if (!File.Exists(jsonPath))
                throw new InvalidDataException("Whisper completed without producing its expected JSON transcript. Confirm that the selected executable is whisper.cpp whisper-cli.");

            var speech = await ReadSpeechSegmentsAsync(jsonPath, cancellationToken);
            if (speech.Count < 2)
                throw new InvalidDataException("Whisper did not recognize enough speech segments to align this subtitle.");

            progress?.Report("Matching recognized dialogue against subtitle cues…");
            var matches = MatchCues(cues, speech);
            if (matches.Count < 2)
                throw new InvalidDataException(
                    $"Only {matches.Count} reliable dialogue matches were found. Check the subtitle language, audio clarity and Whisper model.");

            var anchors = matches.Select(x => new SubtitleSyncAnchor(x.SubtitleSeconds, x.SpeechSeconds,
                $"Whisper match {x.Confidence:P0}")).ToList();
            var analysis = _syncEngine.Analyze(anchors, mediaDurationSeconds);
            var averageConfidence = matches.Average(x => x.Confidence);
            var summary = analysis.IsValid
                ? analysis.Summary
                : "Speech matching completed, but the calculated fit needs review: " + analysis.Summary;

            return new AudioSubtitleAlignmentResult(
                matches.Count, cues.Count, speech.Count, averageConfidence,
                matches, anchors, analysis, summary);
        }
        finally
        {
            try { if (Directory.Exists(workDirectory)) Directory.Delete(workDirectory, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
        }
    }

    private static async Task<List<SubtitleCue>> ReadCuesAsync(string path, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxSubtitleBytes)
            throw new InvalidDataException("The subtitle file is larger than the 32 MiB safety limit.");
        var text = await File.ReadAllTextAsync(path, Encoding.UTF8, ct);
        if (text.Length > MaxSubtitleBytes)
            throw new InvalidDataException("The subtitle text exceeds the 32 MiB safety limit.");

        var result = new List<SubtitleCue>();
        foreach (Match match in CueRegex.Matches(text))
        {
            if (!TryTimestamp(match.Groups["start"].Value, out var start) ||
                !TryTimestamp(match.Groups["end"].Value, out var end) || end <= start)
                continue;

            var body = Regex.Replace(match.Groups["body"].Value, @"<[^>]+>", " ");
            body = WebUtility.HtmlDecode(body);
            body = Regex.Replace(body, @"\{\\[^}]+\}", " ");
            body = body.Replace('\u200e', ' ').Replace('\u200f', ' ');
            var normalized = NormalizeText(body);
            if (TokenRegex.Matches(normalized).Count < 2)
                continue;
            result.Add(new SubtitleCue(start, end, normalized));
        }

        return result.OrderBy(x => x.StartSeconds).ToList();
    }

    private static async Task<List<SpeechSegment>> ReadSpeechSegmentsAsync(string path, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (info.Length > 256L * 1024 * 1024)
            throw new InvalidDataException("The Whisper transcript JSON exceeds the 256 MiB safety limit.");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = document.RootElement;
        JsonElement array = default;
        if (root.TryGetProperty("transcription", out var transcription) && transcription.ValueKind == JsonValueKind.Array)
            array = transcription;
        else if (root.TryGetProperty("segments", out var segments) && segments.ValueKind == JsonValueKind.Array)
            array = segments;

        if (array.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The Whisper JSON does not contain a supported transcription/segments array.");

        var result = new List<SpeechSegment>();
        foreach (var item in array.EnumerateArray())
        {
            var text = item.TryGetProperty("text", out var textElement) ? textElement.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(text)) continue;

            double start;
            double end;
            if (item.TryGetProperty("timestamps", out var timestamps) &&
                timestamps.ValueKind == JsonValueKind.Object)
            {
                if (!timestamps.TryGetProperty("from", out var from) ||
                    !timestamps.TryGetProperty("to", out var to) ||
                    !TryTimestamp(from.GetString(), out start) ||
                    !TryTimestamp(to.GetString(), out end))
                    continue;
            }
            else if (!TryNumber(item, "start", out start) || !TryNumber(item, "end", out end))
            {
                continue;
            }

            if (!double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end <= start)
                continue;
            result.Add(new SpeechSegment(start, end, NormalizeText(text)));
        }

        return result.OrderBy(x => x.StartSeconds).ToList();
    }

    private static List<AudioSubtitleMatch> MatchCues(
        IReadOnlyList<SubtitleCue> cues, IReadOnlyList<SpeechSegment> speech)
    {
        var matches = new List<AudioSubtitleMatch>();
        var cursor = 0;
        foreach (var cue in cues)
        {
            while (cursor < speech.Count && speech[cursor].EndSeconds < cue.StartSeconds - 120)
                cursor++;

            var bestScore = 0d;
            var bestStart = -1;
            var bestEnd = -1;
            var searchEnd = Math.Min(speech.Count, cursor + 80);

            for (var start = cursor; start < searchEnd; start++)
            {
                var combined = new StringBuilder();
                for (var end = start; end < Math.Min(speech.Count, start + 3); end++)
                {
                    if (end > start) combined.Append(' ');
                    combined.Append(speech[end].Text);
                    var score = TextSimilarity(cue.Text, combined.ToString());
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestStart = start;
                        bestEnd = end;
                    }
                }
            }

            if (bestStart < 0 || bestScore < MinimumTextConfidence)
            {
                if (cursor < speech.Count) cursor++;
                continue;
            }

            matches.Add(new AudioSubtitleMatch(
                cue.StartSeconds, speech[bestStart].StartSeconds,
                bestScore, cue.Text, string.Join(" ", speech.Skip(bestStart).Take(bestEnd - bestStart + 1).Select(x => x.Text))));
            cursor = bestEnd + 1;
        }

        return matches;
    }

    private static double TextSimilarity(string left, string right)
    {
        var a = TokenRegex.Matches(left).Cast<Match>().Select(x => x.Value).ToArray();
        var b = TokenRegex.Matches(right).Cast<Match>().Select(x => x.Value).ToArray();
        if (a.Length == 0 || b.Length == 0) return 0;

        var aSet = a.ToHashSet(StringComparer.Ordinal);
        var bSet = b.ToHashSet(StringComparer.Ordinal);
        var overlap = aSet.Count(bSet.Contains);
        var tokenDice = 2d * overlap / (aSet.Count + bSet.Count);
        var charDice = DiceBigrams(left, right);
        return 0.68 * tokenDice + 0.32 * charDice;
    }

    private static double DiceBigrams(string left, string right)
    {
        var a = Bigrams(left);
        var b = Bigrams(right);
        if (a.Count == 0 || b.Count == 0) return 0;
        var overlap = a.Intersect(b).Count();
        return 2d * overlap / (a.Count + b.Count);
    }

    private static HashSet<string> Bigrams(string value)
    {
        var compact = new string(value.Where(char.IsLetterOrDigit).ToArray());
        var result = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i + 1 < compact.Length; i++)
            result.Add(compact.Substring(i, 2));
        return result;
    }

    private static string NormalizeText(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormKC).ToLowerInvariant()
            .Replace('ي', 'ی').Replace('ك', 'ک').Replace('ۀ', 'ه')
            .Replace('ة', 'ه').Replace('ؤ', 'و').Replace('أ', 'ا')
            .Replace('إ', 'ا').Replace('ٱ', 'ا');
        var builder = new StringBuilder(normalized.Length);
        foreach (var character in normalized)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
                continue;
            builder.Append(char.IsLetterOrDigit(character) ? character : ' ');
        }
        return Regex.Replace(builder.ToString(), @"\s+", " ").Trim();
    }

    private static bool TryTimestamp(string? value, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var parts = value.Trim().Replace(',', '.').Split(':');
        if (parts.Length is not (2 or 3)) return false;
        var hour = parts.Length == 3 ? parts[0] : "0";
        var minute = parts.Length == 3 ? parts[1] : parts[0];
        var second = parts.Length == 3 ? parts[2] : parts[1];
        if (!int.TryParse(hour, NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) ||
            !int.TryParse(minute, NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ||
            !double.TryParse(second, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ||
            h < 0 || m is < 0 or > 59 || !double.IsFinite(s) || s is < 0 or >= 60)
            return false;
        seconds = h * 3600d + m * 60d + s;
        return true;
    }

    private static bool TryNumber(JsonElement item, string name, out double value)
    {
        value = 0;
        return item.TryGetProperty(name, out var element) &&
            element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out value);
    }

    private static async Task RunProcessAsync(string executable, IReadOnlyList<string> arguments,
        TimeSpan timeout, CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
                throw new InvalidOperationException($"Could not start process: {executable}");

            var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = process.StandardError.ReadToEndAsync(ct);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
                if (ct.IsCancellationRequested) throw;
                throw new TimeoutException($"Process timed out: {Path.GetFileName(executable)}");
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            if (process.ExitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                if (detail.Length > 1800) detail = detail[^1800..];
                throw new InvalidOperationException(
                    $"{Path.GetFileName(executable)} exited with code {process.ExitCode}. {detail}");
            }
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException(
                $"Could not launch {Path.GetFileName(executable)}. Verify the executable path and its dependencies.", ex);
        }
    }

    private sealed record SubtitleCue(double StartSeconds, double EndSeconds, string Text);
    private sealed record SpeechSegment(double StartSeconds, double EndSeconds, string Text);
}

public sealed record AudioSubtitleMatch(
    double SubtitleSeconds,
    double SpeechSeconds,
    double Confidence,
    string SubtitleText,
    string RecognizedText);

public sealed record AudioSubtitleAlignmentResult(
    int MatchedCueCount,
    int TotalCueCount,
    int SpeechSegmentCount,
    double AverageConfidence,
    IReadOnlyList<AudioSubtitleMatch> Matches,
    IReadOnlyList<SubtitleSyncAnchor> Anchors,
    SubtitleSyncAnalysis Analysis,
    string Summary);
