using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using MovieManager.Modules.Settings.Models;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>Produces Persian metadata suggestions with the locally configured Ollama model.</summary>
public sealed class OllamaMetadataTranslationService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(3) };

    public async Task<string> TranslateToPersianAsync(
        string sourceText,
        string sourceField,
        AppSettings settings,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceText))
            throw new ArgumentException("Source text is required.", nameof(sourceText));
        if (!settings.OllamaEnabled)
            throw new InvalidOperationException("Ollama is disabled in Settings.");
        if (string.IsNullOrWhiteSpace(settings.OllamaModel))
            throw new InvalidOperationException("Select an Ollama model in Settings.");

        var endpoint = BuildEndpoint(settings.OllamaBaseUrl);
        var systemPrompt = "You are a professional Persian film metadata localizer. " +
            "Translate the supplied value into natural, accurate Persian (fa-IR). " +
            "Preserve names, facts, numbers, dates, titles, punctuation intent and meaning. " +
            "Do not add facts, explanations, quotation marks, labels, or alternatives. " +
            "For a person's or company's proper name, use its established Persian transliteration " +
            "when known; never translate the name semantically. Return only the Persian value.";

        using var response = await Http.PostAsJsonAsync(endpoint, new
        {
            model = settings.OllamaModel,
            stream = false,
            think = false,
            keep_alive = "30m",
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = $"Field: {sourceField}\nSource language: English\nTarget language: Persian (fa-IR)\nText:\n{sourceText}" }
            },
            options = new { temperature = 0.1, num_predict = 1024 }
        }, cancellationToken);

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Ollama returned {(int)response.StatusCode}: {Limit(body, 800)}");

        using var json = JsonDocument.Parse(body);
        var result = json.RootElement.TryGetProperty("message", out var message) &&
                     message.TryGetProperty("content", out var content)
            ? content.GetString()?.Trim()
            : null;
        if (string.IsNullOrWhiteSpace(result))
            throw new InvalidDataException("Ollama returned an empty Persian translation.");
        if (result.Length > 20000)
            throw new InvalidDataException("Ollama translation exceeded the 20,000 character limit.");
        return result;
    }

    private static Uri BuildEndpoint(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var root) ||
            (root.Scheme != Uri.UriSchemeHttp && root.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("Ollama URL must be a valid HTTP or HTTPS address.");
        return new Uri(new Uri(root.ToString().TrimEnd('/') + "/"), "api/chat");
    }

    private static string Limit(string value, int max) => value.Length <= max ? value : value[..max] + "…";
}
