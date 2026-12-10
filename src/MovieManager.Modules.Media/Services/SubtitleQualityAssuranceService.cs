using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Deterministic subtitle checks plus optional local-model linguistic review.
/// Findings are advisory and never rewrite subtitle cues automatically.
/// </summary>
public sealed class SubtitleQualityAssuranceService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly Regex Timestamp = new(
        @"(?:(?<h>\d{2,}):)?(?<m>\d{2}):(?<s>\d{2})[,.](?<ms>\d{3})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Markup = new(
        @"</?[^>]+>|\\[A-Za-z]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Placeholder = new(
        @"\{[^{}]+\}|\[[^\[\]]+\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public SubtitleQualityReport AnalyzeDeterministic(
        SubtitleTranslationDocument document,
        string glossary)
    {
        var findings = new List<SubtitleQualityFinding>();
        var checkedCount = 0;
        var cpsTotal = 0d;
        var cpsCount = 0;
        var previous = "";

        foreach (var cue in document.Cues)
        {
            var text = cue.TranslatedText ?? "";
            var visible = StripMarkup(text);
            if (string.IsNullOrWhiteSpace(text))
            {
                findings.Add(Finding(cue, "Error", "Missing translation",
                    "This cue has no translated text.", "Fill in the translation before saving."));
                continue;
            }

            checkedCount++;
            var source = StripMarkup(cue.SourceText);
            var normalizedSource = Normalize(source);
            var normalizedTarget = Normalize(visible);

            if (normalizedSource.Length > 0 && normalizedSource == normalizedTarget)
            {
                findings.Add(Finding(cue, "Warning", "Possibly untranslated",
                    "The translated cue is identical to the source after normalization.",
                    "Check whether this dialogue should remain in the original language."));
            }

            var lines = visible.Replace("\r", "").Split('\n');
            if (lines.Length > 2)
            {
                findings.Add(Finding(cue, "Warning", "Too many lines",
                    $"The cue contains {lines.Length} visible lines; two lines are usually easier to read.",
                    "Reflow the text into no more than two concise lines."));
            }

            var longest = lines.Select(x => x.Trim().Length).DefaultIfEmpty(0).Max();
            if (longest > 42)
            {
                findings.Add(Finding(cue, "Warning", "Long subtitle line",
                    $"The longest line has {longest} characters (recommended maximum: 42).",
                    "Shorten or reflow the sentence while preserving its meaning."));
            }

            if (TryGetDuration(cue.Timing, out var duration) && duration > 0)
            {
                var characterCount = visible.Count(c => !char.IsWhiteSpace(c));
                var cps = characterCount / duration;
                cpsTotal += cps;
                cpsCount++;
                if (cps > 25)
                    findings.Add(Finding(cue, "Error", "Reading speed",
                        $"Reading speed is {cps:F1} characters/second; this is very fast.",
                        "Condense the translation or request a longer display duration."));
                else if (cps > 20)
                    findings.Add(Finding(cue, "Warning", "Reading speed",
                        $"Reading speed is {cps:F1} characters/second; consider simplifying the cue.",
                        "Use a shorter, more natural subtitle phrase."));
            }

            if (MarkupTokens(cue.SourceText) != MarkupTokens(text))
                findings.Add(Finding(cue, "Warning", "Markup mismatch",
                    "Inline formatting tags differ between source and translation.",
                    "Restore any missing or altered formatting tags."));

            if (PlaceholderTokens(cue.SourceText) != PlaceholderTokens(text))
                findings.Add(Finding(cue, "Warning", "Placeholder mismatch",
                    "Bracketed placeholders or stage directions differ from the source.",
                    "Check that required placeholders and cues such as [MUSIC] are preserved."));

            if (normalizedTarget.Length > 0 && normalizedTarget == previous)
                findings.Add(Finding(cue, "Info", "Repeated adjacent translation",
                    "This cue repeats the previous translated cue exactly.",
                    "Confirm that the repeated dialogue is intentional."));
            previous = normalizedTarget;

            foreach (var mapping in ParseGlossary(glossary))
            {
                if (ContainsTerm(cue.SourceText, mapping.Source) &&
                    !ContainsTerm(text, mapping.Target))
                {
                    findings.Add(Finding(cue, "Warning", "Glossary inconsistency",
                        $"The source contains “{mapping.Source}”, but the preferred term “{mapping.Target}” was not found in the translation.",
                        $"Use the preferred glossary term: {mapping.Target}."));
                }
            }
        }

        return new SubtitleQualityReport
        {
            CueCount = document.Cues.Count,
            CheckedCueCount = checkedCount,
            ErrorCount = findings.Count(x => x.Severity == "Error"),
            WarningCount = findings.Count(x => x.Severity == "Warning"),
            InfoCount = findings.Count(x => x.Severity == "Info"),
            AverageCharactersPerSecond = cpsCount == 0 ? 0 : cpsTotal / cpsCount,
            QualityScore = CalculateQualityScore(document.Cues.Count, findings),
            Findings = findings
        };
    }

    public static double CalculateQualityScore(
        int cueCount, IEnumerable<SubtitleQualityFinding> findings)
    {
        var items = findings.ToList();
        var errors = items.Count(x => x.Severity == "Error");
        var warnings = items.Count(x => x.Severity == "Warning");
        var info = items.Count(x => x.Severity == "Info");
        var weightedPenalty = (errors * 10d) + (warnings * 4d) + info;
        return Math.Clamp(100d - (weightedPenalty * 100d / Math.Max(1, cueCount)), 0d, 100d);
    }

    public async Task<IReadOnlyList<SubtitleQualityFinding>> ReviewWithLocalModelAsync(
        SubtitleTranslationDocument document,
        string endpoint,
        string model,
        string glossary,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(model))
            throw new ArgumentException("Enter the local Ollama model name.", nameof(model));

        var uri = BuildChatUri(endpoint);
        const int batchSize = 10;
        var findings = new List<SubtitleQualityFinding>();
        var batches = (int)Math.Ceiling(document.Cues.Count / (double)batchSize);

        for (var batch = 0; batch < batches; batch++)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = document.Cues.Skip(batch * batchSize).Take(batchSize).ToList();
            progress?.Report($"AI language review batch {batch + 1}/{batches}…");

            var payload = new
            {
                model,
                stream = false,
                format = "json",
                options = new { temperature = 0.1 },
                messages = new object[]
                {
                    new
                    {
                        role = "system",
                        content =
                            "You are a careful subtitle quality reviewer. Compare each translated subtitle with its source. " +
                            "Find only clear translation problems: incorrect meaning, unnatural grammar, mistranslation, omitted meaning, " +
                            "inconsistent names/terms, broken speaker voice, or awkward localization. Do not flag subjective stylistic preferences. " +
                            "Do not rewrite correct dialogue. Treat the glossary as mandatory. Return JSON only: " +
                            "{\"findings\":[{\"id\":1,\"severity\":\"Warning\",\"category\":\"Meaning\",\"message\":\"short explanation\",\"suggestion\":\"complete replacement translation\"}]}. " +
                            "Severity must be Error, Warning, or Info. Suggestion must be empty when no correction is necessary. " +
                            "Never invent source context beyond the supplied cues. Glossary:\n" + glossary
                    },
                    new
                    {
                        role = "user",
                        content = JsonSerializer.Serialize(new
                        {
                            targetLanguage = document.TargetLanguage,
                            cues = chunk.Select(x => new { id = x.Number, source = x.SourceText, translation = x.TranslatedText })
                        })
                    }
                }
            };

            using var response = await Http.PostAsJsonAsync(uri, payload, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(
                    $"Local quality-review endpoint returned {(int)response.StatusCode}: {Limit(body, 1000)}");

            using var outer = JsonDocument.Parse(body);
            var content = outer.RootElement.GetProperty("message").GetProperty("content").GetString();
            if (string.IsNullOrWhiteSpace(content))
                throw new InvalidOperationException("The local model returned an empty quality-review response.");

            using var parsed = JsonDocument.Parse(content);
            if (!parsed.RootElement.TryGetProperty("findings", out var rows) ||
                rows.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("The model response must contain a findings array.");

            foreach (var row in rows.EnumerateArray())
            {
                if (!row.TryGetProperty("id", out var idValue) || !idValue.TryGetInt32(out var id))
                    continue;
                var cue = chunk.FirstOrDefault(x => x.Number == id);
                if (cue is null) continue;

                var message = ReadString(row, "message");
                if (string.IsNullOrWhiteSpace(message)) continue;
                var severity = ReadString(row, "severity");
                if (severity is not ("Error" or "Warning" or "Info")) severity = "Warning";
                var suggestion = ReadString(row, "suggestion");
                if (suggestion.Length > 12000) suggestion = suggestion[..12000];

                findings.Add(new SubtitleQualityFinding
                {
                    CueNumber = cue.Number,
                    Severity = severity,
                    Category = Limit(ReadString(row, "category"), 80),
                    Message = Limit(message, 500),
                    SuggestedText = suggestion,
                    CurrentText = cue.TranslatedText,
                    Source = "Local AI"
                });
            }
        }

        return findings;
    }

    private static SubtitleQualityFinding Finding(
        SubtitleTranslationCue cue, string severity, string category, string message, string suggestion) =>
        new()
        {
            CueNumber = cue.Number,
            Severity = severity,
            Category = category,
            Message = message,
            SuggestedText = suggestion,
            CurrentText = cue.TranslatedText,
            Source = "Rule"
        };

    private static string StripMarkup(string text) =>
        Markup.Replace(text ?? "", "").Trim();

    private static string Normalize(string text) =>
        new string(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static string MarkupTokens(string text) =>
        string.Join("|", Markup.Matches(text ?? "").Cast<Match>().Select(x => x.Value.ToLowerInvariant()));

    private static string PlaceholderTokens(string text) =>
        string.Join("|", Placeholder.Matches(text ?? "").Cast<Match>().Select(x => x.Value.ToLowerInvariant()));

    private static bool ContainsTerm(string text, string term)
    {
        if (string.IsNullOrWhiteSpace(term)) return false;
        return (text ?? "").Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<(string Source, string Target)> ParseGlossary(string glossary) =>
        (glossary ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(new[] { '=', '→' }, 2))
            .Where(parts => parts.Length == 2 && !string.IsNullOrWhiteSpace(parts[0]) &&
                            !string.IsNullOrWhiteSpace(parts[1]))
            .Select(parts => (parts[0].Trim(), parts[1].Trim()))
            .ToList();

    private static bool TryGetDuration(string timing, out double duration)
    {
        duration = 0;
        var matches = Timestamp.Matches(timing ?? "");
        if (matches.Count < 2) return false;
        if (!TryTime(matches[0], out var start) || !TryTime(matches[1], out var end) || end <= start)
            return false;
        duration = end - start;
        return true;
    }

    private static bool TryTime(Match match, out double seconds)
    {
        seconds = 0;
        var hours = 0;
        if (match.Groups["h"].Success &&
            !int.TryParse(match.Groups["h"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out hours))
            return false;
        if (!int.TryParse(match.Groups["m"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) ||
            !int.TryParse(match.Groups["s"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var secs) ||
            !int.TryParse(match.Groups["ms"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var millis))
            return false;
        seconds = (hours * 3600d) + (minutes * 60d) + secs + millis / 1000d;
        return true;
    }

    private static Uri BuildChatUri(string endpoint)
    {
        if (!Uri.TryCreate((endpoint ?? "").Trim().TrimEnd('/'), UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("Enter a valid local Ollama base URL, for example http://localhost:11434.");
        if (!string.IsNullOrEmpty(baseUri.UserInfo) || !string.IsNullOrEmpty(baseUri.Query) ||
            !string.IsNullOrEmpty(baseUri.Fragment) || baseUri.AbsolutePath.Length > 1)
            throw new ArgumentException("Enter only the local Ollama base URL without credentials or extra paths.");
        if (!string.Equals(baseUri.DnsSafeHost, "localhost", StringComparison.OrdinalIgnoreCase) &&
            !(IPAddress.TryParse(baseUri.DnsSafeHost, out var address) && IPAddress.IsLoopback(address)))
            throw new InvalidOperationException("For privacy, the quality-review endpoint must be localhost or a loopback IP address.");
        return new Uri(baseUri, "/api/chat");
    }

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    private static string Limit(string value, int length) =>
        value.Length <= length ? value : value[..length];
}
