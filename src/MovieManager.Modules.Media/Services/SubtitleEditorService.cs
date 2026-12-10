using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>Loads, validates and safely writes editable SRT and WebVTT subtitle documents.</summary>
public sealed class SubtitleEditorService
{
    private static readonly Regex TimingLine = new(
        @"^(?<start>(?:\d{2,}:)?\d{2}:\d{2}[,.]\d{3})\s*-->\s*(?<end>(?:\d{2,}:)?\d{2}:\d{2}[,.]\d{3})(?<settings>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<(SubtitleEditorDocument Document, List<SubtitleEditorCue> Cues)> LoadAsync(
        string path, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new FileNotFoundException("Subtitle file was not found.", path);
        var info = new FileInfo(path);
        if (info.Length > 32L * 1024 * 1024)
            throw new InvalidDataException("Subtitle file exceeds the 32 MiB editor limit.");

        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".srt" or ".vtt" or ".ass" or ".ssa"))
            throw new NotSupportedException("The subtitle editor supports SRT, WebVTT, ASS and SSA files.");

        var content = await File.ReadAllTextAsync(path, Encoding.UTF8, ct);
        var newLine = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (extension is ".ass" or ".ssa")
            return ParseAss(path, content, newLine, ct);
        var normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        var blocks = Regex.Split(normalized, @"\n[ \t]*\n");
        var header = new StringBuilder();
        var cues = new List<SubtitleEditorCue>();
        var isVtt = extension == ".vtt";

        foreach (var rawBlock in blocks)
        {
            if (string.IsNullOrWhiteSpace(rawBlock)) continue;
            var lines = rawBlock.Split('\n').ToList();
            var timingIndex = lines.FindIndex(line => TimingLine.IsMatch(line.Trim()));
            if (timingIndex < 0)
            {
                if (cues.Count == 0) header.Append(rawBlock.TrimEnd('\n')).Append("\n\n");
                continue;
            }

            var match = TimingLine.Match(lines[timingIndex].Trim());
            var body = string.Join("\n", lines.Skip(timingIndex + 1)).TrimEnd();
            if (string.IsNullOrWhiteSpace(body)) continue;

            var identifier = isVtt && timingIndex > 0 ? lines[timingIndex - 1].Trim() : "";
            if (identifier.StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase) ||
                identifier.StartsWith("NOTE", StringComparison.OrdinalIgnoreCase) ||
                identifier.StartsWith("STYLE", StringComparison.OrdinalIgnoreCase))
                identifier = "";

            cues.Add(new SubtitleEditorCue
            {
                Number = cues.Count + 1,
                StartTime = NormalizeTimestamp(match.Groups["start"].Value),
                EndTime = NormalizeTimestamp(match.Groups["end"].Value),
                Text = body,
                Identifier = identifier,
                TimingSettings = match.Groups["settings"].Value
            });
        }

        if (cues.Count == 0)
            throw new InvalidDataException("No valid SRT or WebVTT subtitle cues were found.");

        return (new SubtitleEditorDocument
        {
            SourcePath = Path.GetFullPath(path),
            Header = header.ToString().Replace("\n", newLine),
            IsWebVtt = isVtt,
            NewLine = newLine
        }, cues);
    }

    private static (SubtitleEditorDocument Document, List<SubtitleEditorCue> Cues) ParseAss(
        string path, string content, string newline, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        var eventFormat = new List<string>();
        var styleFormat = new List<string>();
        var styles = new List<SubtitleAssStyle>();
        var cues = new List<SubtitleEditorCue>();
        var section = "";
        var eventFormatSeen = false;
        var styleFormatSeen = false;
        var eventFormatSection = "Events";
        var styleSection = "V4+ Styles";

        for (var index = 0; index < lines.Count; index++)
        {
            var trimmed = lines[index].Trim();
            if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
            {
                section = trimmed[1..^1];
                if (section.Equals("Events", StringComparison.OrdinalIgnoreCase)) eventFormatSection = section;
                if (section.Equals("V4+ Styles", StringComparison.OrdinalIgnoreCase) ||
                    section.Equals("V4 Styles", StringComparison.OrdinalIgnoreCase)) styleSection = section;
                continue;
            }

            if (section.Equals("Events", StringComparison.OrdinalIgnoreCase))
            {
                if (trimmed.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
                {
                    eventFormat = SplitCsv(trimmed[(trimmed.IndexOf(':') + 1)..])
                        .Select(x => x.Trim()).ToList();
                    eventFormatSeen = true;
                    continue;
                }

                if (trimmed.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
                {
                    if (!eventFormatSeen)
                        throw new InvalidDataException("ASS [Events] section is missing its Format: declaration.");
                    var values = SplitAssDialogue(trimmed[(trimmed.IndexOf(':') + 1)..], eventFormat.Count);
                    if (values.Count != eventFormat.Count)
                        throw new InvalidDataException($"Invalid ASS Dialogue row at line {index + 1}.");
                    var map = eventFormat.Select((name, i) => (name: name.Trim(), value: values[i]))
                        .ToDictionary(x => x.name, x => x.value, StringComparer.OrdinalIgnoreCase);
                    if (!map.TryGetValue("Start", out var start) || !map.TryGetValue("End", out var end) ||
                        !map.TryGetValue("Text", out var text))
                        throw new InvalidDataException("ASS Events Format must contain Start, End and Text fields.");

                    cues.Add(new SubtitleEditorCue
                    {
                        Number = cues.Count + 1,
                        StartTime = NormalizeAssTimestamp(start),
                        EndTime = NormalizeAssTimestamp(end),
                        Text = text,
                        AssLayer = Get(map, "Layer", Get(map, "Marked", "0")),
                        AssStyle = Get(map, "Style", "Default"),
                        AssActor = Get(map, "Name", ""),
                        AssEffect = Get(map, "Effect", ""),
                        AssOriginalLineIndex = index,
                        AssFields = values
                    });
                }
            }
            else if (section.Equals("V4+ Styles", StringComparison.OrdinalIgnoreCase) ||
                     section.Equals("V4 Styles", StringComparison.OrdinalIgnoreCase))
            {
                if (trimmed.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
                {
                    styleFormat = SplitCsv(trimmed[(trimmed.IndexOf(':') + 1)..])
                        .Select(x => x.Trim()).ToList();
                    styleFormatSeen = true;
                    continue;
                }

                if (trimmed.StartsWith("Style:", StringComparison.OrdinalIgnoreCase))
                {
                    if (!styleFormatSeen)
                        throw new InvalidDataException("ASS Styles section is missing its Format: declaration.");
                    var values = SplitCsv(trimmed[(trimmed.IndexOf(':') + 1)..]);
                    if (values.Count != styleFormat.Count)
                        throw new InvalidDataException($"Invalid ASS Style row at line {index + 1}.");
                    var style = new SubtitleAssStyle
                    {
                        OriginalLineIndex = index,
                        Fields = values,
                        RawFormat = styleSection
                    };
                    ApplyStyleFields(style, styleFormat, values);
                    style.OriginalName = style.Name;
                    styles.Add(style);
                }
            }
        }

        if (cues.Count == 0)
            throw new InvalidDataException("No Dialogue rows were found in the ASS/SSA Events section.");
        if (eventFormat.Count == 0)
            throw new InvalidDataException("ASS/SSA Events Format declaration is invalid.");
        if (!eventFormat[^1].Equals("Text", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("ASS/SSA Events Format must place Text as its final field so dialogue commas can be preserved.");

        return (new SubtitleEditorDocument
        {
            SourcePath = Path.GetFullPath(path),
            IsAss = true,
            AssLines = lines,
            AssEventFormat = eventFormat,
            AssStyleFormat = styleFormat,
            AssStyles = styles,
            NewLine = newline
        }, cues);
    }

    private static List<string> SplitCsv(string value) =>
        value.Split(',').Select(x => x.Trim()).ToList();

    private static List<string> SplitAssDialogue(string value, int fieldCount)
    {
        var result = new List<string>();
        var start = 0;
        for (var i = 0; i < value.Length && result.Count < fieldCount - 1; i++)
        {
            if (value[i] != ',') continue;
            result.Add(value[start..i].Trim());
            start = i + 1;
        }
        result.Add(value[start..]);
        return result;
    }

    private static string Get(IReadOnlyDictionary<string, string> map, string key, string fallback) =>
        map.TryGetValue(key, out var value) ? value : fallback;

    private static string NormalizeAssTimestamp(string value)
    {
        if (TryParseAssTimestamp(value, out var seconds)) return FormatAssTimestamp(seconds);
        return value.Trim();
    }

    public static bool TryParseAssTimestamp(string value, out double seconds)
    {
        seconds = 0;
        var parts = (value ?? "").Trim().Split(':');
        if (parts.Length != 3 ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes))
            return false;
        var secondParts = parts[2].Split('.');
        if (secondParts.Length != 2 ||
            !int.TryParse(secondParts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var wholeSeconds) ||
            !int.TryParse(secondParts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var centiseconds) ||
            hours < 0 || minutes is < 0 or > 59 || wholeSeconds is < 0 or > 59 || centiseconds is < 0 or > 99)
            return false;
        seconds = hours * 3600d + minutes * 60d + wholeSeconds + centiseconds / 100d;
        return true;
    }

    public static string FormatAssTimestamp(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        var totalCs = (long)Math.Round(seconds * 100d, MidpointRounding.AwayFromZero);
        return $"{totalCs / 360000:0}:{totalCs / 6000 % 60:00}:{totalCs / 100 % 60:00}.{totalCs % 100:00}";
    }

    private static void ApplyStyleFields(SubtitleAssStyle style, IReadOnlyList<string> format, IReadOnlyList<string> values)
    {
        for (var i = 0; i < format.Count; i++)
        {
            var value = values[i];
            switch (format[i].Trim().ToLowerInvariant())
            {
                case "name": style.Name = value; break;
                case "fontname": style.FontName = value; break;
                case "fontsize": style.FontSize = value; break;
                case "primarycolour": case "primarycolor": style.PrimaryColour = value; break;
                case "secondarycolour": case "secondarycolor": style.SecondaryColour = value; break;
                case "outlinecolour": case "outlinecolor": style.OutlineColour = value; break;
                case "tertiarycolour": case "tertiarycolor": style.TertiaryColour = value; break;
                case "alphalevel": style.AlphaLevel = value; break;
                case "kerning": style.Kerning = value; break;
                case "backcolour": case "backcolor": style.BackColour = value; break;
                case "bold": style.Bold = value; break;
                case "italic": style.Italic = value; break;
                case "underline": style.Underline = value; break;
                case "strikeout": style.StrikeOut = value; break;
                case "scalex": style.ScaleX = value; break;
                case "scaley": style.ScaleY = value; break;
                case "spacing": style.Spacing = value; break;
                case "angle": style.Angle = value; break;
                case "borderstyle": style.BorderStyle = value; break;
                case "outline": style.Outline = value; break;
                case "shadow": style.Shadow = value; break;
                case "alignment": style.Alignment = value; break;
                case "marginl": style.MarginL = value; break;
                case "marginr": style.MarginR = value; break;
                case "marginv": style.MarginV = value; break;
                case "encoding": style.Encoding = value; break;
            }
        }
    }

    private static List<string> BuildStyleFields(SubtitleAssStyle style, IReadOnlyList<string> format)
    {
        var values = style.Fields.ToList();
        while (values.Count < format.Count) values.Add("");
        for (var i = 0; i < format.Count; i++)
        {
            values[i] = format[i].Trim().ToLowerInvariant() switch
            {
                "name" => style.Name,
                "fontname" => style.FontName,
                "fontsize" => style.FontSize,
                "primarycolour" or "primarycolor" => style.PrimaryColour,
                "secondarycolour" or "secondarycolor" => style.SecondaryColour,
                "outlinecolour" or "outlinecolor" => style.OutlineColour,
                "tertiarycolour" or "tertiarycolor" => style.TertiaryColour,
                "alphalevel" => style.AlphaLevel,
                "kerning" => style.Kerning,
                "backcolour" or "backcolor" => style.BackColour,
                "bold" => style.Bold,
                "italic" => style.Italic,
                "underline" => style.Underline,
                "strikeout" => style.StrikeOut,
                "scalex" => style.ScaleX,
                "scaley" => style.ScaleY,
                "spacing" => style.Spacing,
                "angle" => style.Angle,
                "borderstyle" => style.BorderStyle,
                "outline" => style.Outline,
                "shadow" => style.Shadow,
                "alignment" => style.Alignment,
                "marginl" => style.MarginL,
                "marginr" => style.MarginR,
                "marginv" => style.MarginV,
                "encoding" => style.Encoding,
                _ => values[i]
            };
        }
        return values;
    }

    private static string BuildAssDialogue(SubtitleEditorCue cue, IReadOnlyList<string> format)
    {
        var values = cue.AssFields.ToList();
        while (values.Count < format.Count) values.Add("");
        for (var i = 0; i < format.Count; i++)
        {
            values[i] = format[i].Trim().ToLowerInvariant() switch
            {
                "layer" => cue.AssLayer,
                "marked" => cue.AssLayer.StartsWith("Marked=", StringComparison.OrdinalIgnoreCase)
                    ? cue.AssLayer
                    : "Marked=" + (int.TryParse(cue.AssLayer, out var marked) ? marked : 0),
                "start" => ToAssTimestamp(cue.StartTime),
                "end" => ToAssTimestamp(cue.EndTime),
                "style" => cue.AssStyle,
                "name" => cue.AssActor,
                "effect" => cue.AssEffect,
                "text" => cue.Text,
                _ => values[i]
            };
        }
        return "Dialogue: " + string.Join(",", values);
    }

    public SubtitleEditorValidation Validate(IReadOnlyList<SubtitleEditorCue> cues)
    {
        var invalidTimestamps = 0;
        var invalidDurations = 0;
        var empty = 0;
        var overlaps = 0;
        var parsed = new List<(double Start, double End)>();

        foreach (var cue in cues)
        {
            if (!TryParseTimestamp(cue.StartTime, out var start) ||
                !TryParseTimestamp(cue.EndTime, out var end))
            {
                invalidTimestamps++;
                continue;
            }
            if (end <= start) invalidDurations++;
            if (string.IsNullOrWhiteSpace(cue.Text)) empty++;
            parsed.Add((start, end));
        }

        var ordered = parsed.OrderBy(x => x.Start).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            for (var j = i + 1; j < ordered.Count && ordered[j].Start < ordered[i].End; j++)
                overlaps++;
        }

        return new SubtitleEditorValidation
        {
            InvalidTimestampCount = invalidTimestamps,
            InvalidDurationCount = invalidDurations,
            OverlapCount = overlaps,
            EmptyTextCount = empty
        };
    }

    public async Task SaveAsync(
        SubtitleEditorDocument document,
        IReadOnlyList<SubtitleEditorCue> cues,
        string outputPath,
        bool createBackup,
        CancellationToken ct = default)
    {
        if (cues.Count == 0) throw new InvalidOperationException("A subtitle file must contain at least one cue.");
        var validation = Validate(cues);
        if (!validation.IsValid)
            throw new InvalidDataException(
                $"Cannot save: {validation.InvalidTimestampCount} invalid timestamp(s), " +
                $"{validation.InvalidDurationCount} invalid duration(s), {validation.EmptyTextCount} empty cue(s). " +
                "Resolve these errors first. Overlaps are warnings and can be intentional.");

        var fullPath = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(directory);
        var newline = document.NewLine;
        var output = new StringBuilder();
        output.Append(document.Header);
        if (document.IsAss)
        {
            var lines = document.AssLines.ToList();
            var dialogueIndices = Enumerable.Range(0, lines.Count)
                .Where(i => lines[i].TrimStart().StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
                .ToList();
            for (var i = 0; i < dialogueIndices.Count; i++)
            {
                var lineIndex = dialogueIndices[i];
                lines[lineIndex] = i < cues.Count
                    ? BuildAssDialogue(cues[i], document.AssEventFormat)
                    : "";
            }

            var existingStyleIndexes = new HashSet<int>(document.AssStyles
                .Where(x => x.OriginalLineIndex >= 0).Select(x => x.OriginalLineIndex));
            for (var i = 0; i < lines.Count; i++)
            {
                if (!lines[i].TrimStart().StartsWith("Style:", StringComparison.OrdinalIgnoreCase)) continue;
                if (!existingStyleIndexes.Contains(i)) lines[i] = "";
            }
            foreach (var style in document.AssStyles)
            {
                if (style.OriginalLineIndex >= 0 && style.OriginalLineIndex < lines.Count)
                    lines[style.OriginalLineIndex] = "Style: " +
                        string.Join(",", BuildStyleFields(style, document.AssStyleFormat));
            }

            var newStyles = document.AssStyles.Where(x => x.OriginalLineIndex < 0)
                .Select(x => "Style: " + string.Join(",", BuildStyleFields(x, document.AssStyleFormat))).ToList();
            if (newStyles.Count > 0)
            {
                var styleSection = lines.FindIndex(x =>
                    x.Trim().Equals("[V4+ Styles]", StringComparison.OrdinalIgnoreCase) ||
                    x.Trim().Equals("[V4 Styles]", StringComparison.OrdinalIgnoreCase));
                var insertStyleAt = styleSection >= 0
                    ? lines.FindIndex(styleSection + 1, x => x.Trim().StartsWith("[", StringComparison.Ordinal))
                    : -1;
                if (insertStyleAt < 0) insertStyleAt = lines.Count;
                lines.InsertRange(insertStyleAt, newStyles);
            }

            var lastDialogue = lines.FindLastIndex(x => x.TrimStart().StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase));
            var newDialogues = cues.Skip(dialogueIndices.Count)
                .Select(x => BuildAssDialogue(x, document.AssEventFormat)).ToList();
            if (newDialogues.Count > 0)
            {
                var insertAt = lastDialogue >= 0 ? lastDialogue + 1 : lines.FindIndex(x =>
                    x.Trim().Equals("[Fonts]", StringComparison.OrdinalIgnoreCase) ||
                    x.Trim().Equals("[Graphics]", StringComparison.OrdinalIgnoreCase));
                if (insertAt < 0) insertAt = lines.Count;
                lines.InsertRange(insertAt, newDialogues);
            }

            output.Clear();
            output.Append(string.Join(newline, lines));
        }
        else
        for (var i = 0; i < cues.Count; i++)
        {
            var cue = cues[i];
            if (i > 0)
                output.Append(newline);
            if (document.IsWebVtt)
            {
                if (!string.IsNullOrWhiteSpace(cue.Identifier)) output.Append(cue.Identifier).Append(newline);
                output.Append(ToVttTimestamp(cue.StartTime)).Append(" --> ")
                    .Append(ToVttTimestamp(cue.EndTime)).Append(cue.TimingSettings).Append(newline);
            }
            else
            {
                output.Append(i + 1).Append(newline)
                    .Append(ToSrtTimestamp(cue.StartTime)).Append(" --> ")
                    .Append(ToSrtTimestamp(cue.EndTime)).Append(newline);
            }
            output.Append(cue.Text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", newline));
            output.Append(newline);
        }

        var temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var backup = fullPath + ".bak";
        try
        {
            await File.WriteAllTextAsync(temporary, output.ToString(), new UTF8Encoding(true), ct);
            if (File.Exists(fullPath) && createBackup)
                File.Copy(fullPath, backup, true);
            File.Move(temporary, fullPath, true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public static bool TryParseTimestamp(string value, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var normalized = value.Trim().Replace(',', '.');
        var parts = normalized.Split(':');
        if (parts.Length is < 2 or > 3) return false;
        if (!double.TryParse(parts[^1], NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var sec) || sec < 0 || sec >= 60) return false;
        if (!int.TryParse(parts[^2], NumberStyles.None, CultureInfo.InvariantCulture, out var min) || min is < 0 or > 59)
            return false;
        var hours = 0;
        if (parts.Length == 3 && (!int.TryParse(parts[0], NumberStyles.None,
                CultureInfo.InvariantCulture, out hours) || hours < 0)) return false;
        seconds = hours * 3600d + min * 60d + sec;
        return double.IsFinite(seconds);
    }

    public static string FormatTimestamp(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        var totalMs = (long)Math.Round(seconds * 1000d, MidpointRounding.AwayFromZero);
        var hours = totalMs / 3_600_000;
        var minutes = totalMs / 60_000 % 60;
        var secs = totalMs / 1_000 % 60;
        var millis = totalMs % 1_000;
        return $"{hours:00}:{minutes:00}:{secs:00}.{millis:000}";
    }

    private static string NormalizeTimestamp(string value)
    {
        if (!TryParseTimestamp(value, out var seconds)) return value.Replace(',', '.');
        return FormatTimestamp(seconds);
    }

    private static string ToSrtTimestamp(string value) => value.Replace('.', ',');
    private static string ToVttTimestamp(string value) => value.Replace(',', '.');
    private static string ToAssTimestamp(string value)
    {
        if (!TryParseTimestamp(value, out var seconds))
            throw new InvalidDataException($"Invalid ASS timestamp: {value}");
        return FormatAssTimestamp(seconds);
    }
}
