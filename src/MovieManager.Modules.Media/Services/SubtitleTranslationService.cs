using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Offline subtitle localization through a local Ollama chat endpoint.
/// Source cue timing and cue order are retained; only cue text is replaced.
/// </summary>
public sealed class SubtitleTranslationService
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMinutes(10)
    };

    private static readonly Regex TimingLine = new(
        @"^(?<timing>(?:\d{2,}:)?\d{2}:\d{2}[,.]\d{3}\s*-->\s*(?:\d{2,}:)?\d{2}:\d{2}[,.]\d{3}(?:\s+.*)?)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<SubtitleTranslationDocument> LoadAsync(string path, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new FileNotFoundException("Subtitle file was not found.", path);
        var info = new FileInfo(path);
        if (info.Length > 32L * 1024 * 1024)
            throw new InvalidDataException("Subtitle file exceeds the 32 MiB safety limit.");

        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".srt" or ".vtt"))
            throw new NotSupportedException("Phase 89 translation currently supports SRT and WebVTT. ASS/SSA styling is not rewritten.");

        var content = await File.ReadAllTextAsync(path, Encoding.UTF8, ct);
        var document = Parse(content, extension == ".vtt");
        if (document.Cues.Count == 0)
            throw new InvalidDataException("No valid subtitle cues were found.");
        return document with { SourcePath = Path.GetFullPath(path) };
    }



    public async Task TranslateAsync(
        SubtitleTranslationDocument document,
        string endpoint,
        string model,
        string targetLanguage,
        string glossary,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (document.Cues.Count == 0)
            throw new InvalidOperationException(
                "There are no subtitle cues to translate.");

        if (string.IsNullOrWhiteSpace(model))
            throw new ArgumentException(
                "Enter a local Ollama model name.", nameof(model));

        if (string.IsNullOrWhiteSpace(targetLanguage))
            throw new ArgumentException(
                "Select a target language.", nameof(targetLanguage));

        var uri = BuildChatUri(endpoint);

        const int batchSize = 16;
        const int maxAttempts = 3;

        // Resume existing translations only when the target language matches.
        var resumeExisting = string.Equals(
            document.TargetLanguage,
            targetLanguage,
            StringComparison.OrdinalIgnoreCase);

        if (!resumeExisting)
        {
            foreach (var cue in document.Cues)
                cue.TranslatedText = "";
        }

        // Set early so a failed run can resume with the same language.
        document.TargetLanguage = targetLanguage;

        var system = BuildSystemPrompt(targetLanguage, glossary);

        var batches = (int)Math.Ceiling(
            document.Cues.Count / (double)batchSize);

        for (var batch = 0; batch < batches; batch++)
        {
            ct.ThrowIfCancellationRequested();

            var chunk = document.Cues
                .Skip(batch * batchSize)
                .Take(batchSize)
                .ToList();

            var batchMap = new Dictionary<int, string>();

            // Already translated cues are skipped when resuming.
            foreach (var cue in chunk)
            {
                if (!string.IsNullOrWhiteSpace(cue.TranslatedText))
                    batchMap[cue.Number] = cue.TranslatedText;
            }

            if (batchMap.Count == chunk.Count)
            {
                progress?.Report(
                    $"Batch {batch + 1}/{batches} already translated. Skipping...");

                continue;
            }

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();

                var pending = chunk
                    .Where(x => !batchMap.ContainsKey(x.Number))
                    .ToList();

                if (pending.Count == 0)
                    break;

                progress?.Report(
                    $"Batch {batch + 1}/{batches} · " +
                    $"{pending.Count} cues remaining · " +
                    $"attempt {attempt}/{maxAttempts}...");

                var payload = new
                {
                    model,
                    stream = false,
                    think = false,
                    keep_alive = "30m",
                    format = new
                    {
                        type = "object",
                        properties = new
                        {
                            translations = new
                            {
                                type = "array",
                                items = new
                                {
                                    type = "object",
                                    properties = new
                                    {
                                        id = new { type = "integer" },
                                        text = new { type = "string" }
                                    },
                                    required = new[] { "id", "text" },
                                    additionalProperties = false
                                }
                            }
                        },
                        required = new[] { "translations" },
                        additionalProperties = false
                    },

                    options = new
                    {
                        temperature = 0.15,
                        num_predict = 2048,
                        num_ctx = 3072
                    },

                    messages = new object[]
                    {
                    new
                    {
                        role = "system",
                        content = system
                    },
                    new
                    {
                        role = "user",
                        content = JsonSerializer.Serialize(new
                        {
                            instructions =
                                "Translate every supplied subtitle cue into " +
                                targetLanguage + ". " +
                                "Return exactly one translation for each supplied ID. " +
                                "Do not omit, merge, split or add cues. " +
                                "Preserve names, inline tags, placeholders and line breaks. " +
                                "Return only the required JSON structure.",

                            cues = pending.Select(x => new
                            {
                                id = x.Number,
                                text = x.SourceText
                            })
                        })
                    }
                    }
                };

                Exception? lastError = null;

                try
                {
                    using var response = await Http.PostAsJsonAsync(
                        uri, payload, ct);

                    var responseBody =
                        await response.Content.ReadAsStringAsync(ct);

                    if (!response.IsSuccessStatusCode)
                    {
                        throw new HttpRequestException(
                            $"Ollama returned HTTP " +
                            $"{(int)response.StatusCode}: " +
                            $"{Limit(responseBody, 1200)}");
                    }

                    using var responseJson =
                        JsonDocument.Parse(responseBody);

                    if (!responseJson.RootElement.TryGetProperty(
                            "message", out var messageElement) ||
                        !messageElement.TryGetProperty(
                            "content", out var contentElement) ||
                        contentElement.ValueKind != JsonValueKind.String)
                    {
                        throw new InvalidDataException(
                            "Ollama response does not contain message.content.");
                    }

                    var content = contentElement.GetString();

                    if (string.IsNullOrWhiteSpace(content))
                    {
                        throw new InvalidDataException(
                            "Ollama returned an empty response.");
                    }

                    using var translatedJson =
                        JsonDocument.Parse(content);

                    if (!translatedJson.RootElement.TryGetProperty(
                            "translations", out var translationRows) ||
                        translationRows.ValueKind != JsonValueKind.Array)
                    {
                        throw new InvalidDataException(
                            "The response does not contain a valid translations array.");
                    }

                    var responseMap = new Dictionary<int, string>();
                    var duplicateIds = new HashSet<int>();

                    foreach (var row in translationRows.EnumerateArray())
                    {
                        if (row.ValueKind != JsonValueKind.Object)
                            continue;

                        if (!row.TryGetProperty(
                                "id", out var idElement) ||
                            !idElement.TryGetInt32(out var id) ||
                            !row.TryGetProperty(
                                "text", out var textElement) ||
                            textElement.ValueKind != JsonValueKind.String)
                        {
                            continue;
                        }

                        // Ignore IDs that were not requested.
                        if (!pending.Any(x => x.Number == id))
                            continue;

                        var value = textElement.GetString()?.Trim();

                        if (string.IsNullOrWhiteSpace(value) ||
                            value.Length > 12000)
                            continue;

                        // Duplicate IDs are considered invalid.
                        if (responseMap.ContainsKey(id))
                        {
                            responseMap.Remove(id);
                            duplicateIds.Add(id);
                            continue;
                        }

                        if (!duplicateIds.Contains(id))
                            responseMap[id] = value;
                    }

                    // Keep all successfully translated cues.
                    foreach (var item in responseMap)
                    {
                        batchMap[item.Key] = item.Value;
                    }

                    // Preserve progress in the document immediately.
                    foreach (var cue in chunk)
                    {
                        if (batchMap.TryGetValue(
                                cue.Number, out var value))
                        {
                            cue.TranslatedText = value;
                        }
                    }
                }
                catch (JsonException ex)
                {
                    lastError = ex;
                }
                catch (InvalidDataException ex)
                {
                    lastError = ex;
                }

                var missing = chunk
                    .Where(x => !batchMap.ContainsKey(x.Number))
                    .Select(x => x.Number)
                    .ToArray();

                if (missing.Length == 0)
                    break;

                if (attempt == maxAttempts)
                {
                    var detail = lastError == null
                        ? ""
                        : $" Last response error: {lastError.Message}";

                    throw new InvalidDataException(
                        $"Batch {batch + 1}/{batches} failed after " +
                        $"{maxAttempts} attempts. " +
                        $"Missing cue IDs: {string.Join(", ", missing)}." +
                        detail +
                        " Successfully translated cues have been preserved. " +
                        "Run translation again to resume.");
                }

                progress?.Report(
                    $"Retrying {missing.Length} missing cues: " +
                    $"{string.Join(", ", missing)}...");

                await Task.Delay(
                    TimeSpan.FromMilliseconds(500 * attempt), ct);
            }

            // Final validation of the current batch.
            var remaining = chunk
                .Where(x => string.IsNullOrWhiteSpace(x.TranslatedText))
                .Select(x => x.Number)
                .ToArray();

            if (remaining.Length > 0)
            {
                throw new InvalidDataException(
                    $"Batch {batch + 1} is incomplete. " +
                    $"Missing IDs: {string.Join(", ", remaining)}.");
            }

            progress?.Report(
                $"Completed batch {batch + 1}/{batches} · " +
                $"{document.Cues.Count(x =>
                    !string.IsNullOrWhiteSpace(x.TranslatedText)):N0} cues translated.");
        }

        ct.ThrowIfCancellationRequested();

        // Final document validation.
        var untranslated = document.Cues
            .Where(x => string.IsNullOrWhiteSpace(x.TranslatedText))
            .Select(x => x.Number)
            .ToArray();

        if (untranslated.Length > 0)
        {
            throw new InvalidDataException(
                $"Translation incomplete. Missing IDs: " +
                $"{string.Join(", ", untranslated)}.");
        }

        progress?.Report(
            $"Translation complete · {document.Cues.Count:N0} cues. " +
            "Review before saving.");
    }



    public async Task SaveAsync(SubtitleTranslationDocument document, string outputPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Choose an output path.", nameof(outputPath));
        if (document.Cues.Any(x => string.IsNullOrWhiteSpace(x.TranslatedText)))
            throw new InvalidOperationException("Every cue must have translated text before saving.");

        var output = new StringBuilder(document.Header);
        foreach (var cue in document.Cues)
        {
            output.Append(cue.Prefix);
            output.Append(cue.TranslatedText);
            output.Append(cue.Suffix);
        }
        output.Append(document.Trailer);

        var fullPath = Path.GetFullPath(outputPath);
        if (string.Equals(fullPath, document.SourcePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The translated subtitle must be saved as a new file; the source file is never overwritten.");

        var directory = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(directory);
        var temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, output.ToString(), new UTF8Encoding(true), ct);
            File.Move(temporary, fullPath, true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public async Task<string> LoadGlossaryAsync(string mediaIdentity, CancellationToken ct = default)
    {
        var path = GlossaryPath(mediaIdentity);
        if (!File.Exists(path)) return "";
        var info = new FileInfo(path);
        if (info.Length > 1024 * 1024) return "";
        return await File.ReadAllTextAsync(path, Encoding.UTF8, ct);
    }

    public async Task SaveGlossaryAsync(string mediaIdentity, string glossary, CancellationToken ct = default)
    {
        if (glossary.Length > 64 * 1024)
            throw new InvalidDataException("Glossary is limited to 64 KiB.");
        var path = GlossaryPath(mediaIdentity);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, glossary, new UTF8Encoding(false), ct);
    }

    private static SubtitleTranslationDocument Parse(string content, bool webVtt)
    {
        var normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        var blocks = Regex.Split(normalized, @"\n[ \t]*\n");
        var header = "";
        var trailer = "";
        var cues = new List<SubtitleTranslationCue>();
        var originalNumber = 0;

        foreach (var rawBlock in blocks)
        {
            if (string.IsNullOrWhiteSpace(rawBlock)) continue;
            var lines = rawBlock.Split('\n').ToList();
            var timingIndex = lines.FindIndex(x => TimingLine.IsMatch(x.Trim()));
            if (timingIndex < 0)
            {
                if (cues.Count == 0)
                    header += rawBlock.TrimEnd('\n') + "\n\n";
                else
                    trailer += rawBlock.TrimEnd('\n') + "\n\n";
                continue;
            }

            var match = TimingLine.Match(lines[timingIndex].Trim());
            var source = string.Join("\n", lines.Skip(timingIndex + 1)).TrimEnd();
            if (string.IsNullOrWhiteSpace(source)) continue;

            originalNumber++;
            var prefixLines = lines.Take(timingIndex + 1);
            var prefix = string.Join("\n", prefixLines) + "\n";
            var suffix = "\n\n";
            cues.Add(new SubtitleTranslationCue
            {
                Number = originalNumber,
                Prefix = prefix,
                Suffix = suffix,
                Timing = match.Groups["timing"].Value,
                SourceText = source,
                TranslatedText = ""
            });
        }

        if (!webVtt && cues.Count == 0)
            throw new InvalidDataException("The file does not appear to contain valid SRT cues.");
        return new SubtitleTranslationDocument
        {
            Header = header,
            Trailer = trailer,
            Cues = cues,
            IsWebVtt = webVtt
        };
    }

    private static string BuildSystemPrompt(string language, string glossary)
    {
        var terms = string.IsNullOrWhiteSpace(glossary) ? "No custom glossary supplied." : glossary.Trim();
        return
            "You are a professional audiovisual subtitle localizer. Translate the supplied dialogue into " + language + ". " +
            "Use natural spoken language suitable for subtitles, preserve character voice, humor, idioms and emotional tone. " +
            "Do not translate proper names unless the glossary explicitly says so. Keep each cue concise and readable. " +
            "Preserve all inline markup, speaker labels, placeholders and line breaks where possible. " +
            "Do not add explanations, quotation marks, cue numbers or timestamps. " +
            "Treat the glossary as mandatory terminology guidance. Return JSON only with schema " +
            "{\"translations\":[{\"id\":1,\"text\":\"translated cue\"}]}. " +
            "Glossary (one source term = preferred target term per line):\n" + terms;
    }

    private static Uri BuildChatUri(string endpoint)
    {
        if (!Uri.TryCreate(endpoint.Trim().TrimEnd('/'), UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("Enter a valid Ollama base URL, for example http://localhost:11434.", nameof(endpoint));

        if (!string.IsNullOrEmpty(baseUri.UserInfo) ||
            !string.IsNullOrEmpty(baseUri.Query) ||
            !string.IsNullOrEmpty(baseUri.Fragment) ||
            (baseUri.AbsolutePath.Length > 1 && baseUri.AbsolutePath != "/"))
            throw new ArgumentException("Enter only the local Ollama base URL, without credentials, query strings or extra paths.", nameof(endpoint));

        if (!string.Equals(baseUri.DnsSafeHost, "localhost", StringComparison.OrdinalIgnoreCase) &&
            !(IPAddress.TryParse(baseUri.DnsSafeHost, out var address) && IPAddress.IsLoopback(address)))
            throw new InvalidOperationException("For privacy, the translation endpoint must be localhost or a loopback IP address.");

        return new Uri(baseUri, "/api/chat");
    }

    private static string GlossaryPath(string identity)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity ?? "")));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MovieManager", "SubtitleGlossaries", key + ".txt");
    }

    private static string Limit(string value, int length) =>
        value.Length <= length ? value : value[..length];

}
