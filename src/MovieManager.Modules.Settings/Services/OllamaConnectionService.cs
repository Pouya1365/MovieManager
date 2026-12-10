using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace MovieManager.Modules.Settings.Services;

public sealed class OllamaConnectionService
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(120)
    };

    public async Task<IReadOnlyList<string>> GetModelsAsync(
        string baseUrl, CancellationToken cancellationToken = default)
    {
        var endpoint = BuildEndpoint(baseUrl, "api/tags");
        using var response = await Http.GetAsync(endpoint, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (!document.RootElement.TryGetProperty("models", out var models) ||
            models.ValueKind != JsonValueKind.Array)
            return [];

        return models.EnumerateArray()
            .Select(item => item.TryGetProperty("name", out var name) ? name.GetString() : null)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<string> TestModelAsync(
        string baseUrl, string model, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(model))
            throw new InvalidOperationException("Select or enter an installed Ollama model first.");

        var endpoint = BuildEndpoint(baseUrl, "api/chat");
        using var response = await Http.PostAsJsonAsync(endpoint, new
        {
            model,
            messages = new[]
            {
                new { role = "user", content = "Reply with exactly: MovieManager Ollama connection OK" }
            },
            stream = false,
            think = false,
            options = new { num_predict = 128, temperature = 0.1 }
        }, cancellationToken);

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (document.RootElement.TryGetProperty("message", out var message) &&
            message.TryGetProperty("content", out var content))
            return content.GetString() ?? "";

        throw new InvalidOperationException("Ollama responded, but the chat response did not contain message.content.");
    }

    private static Uri BuildEndpoint(string baseUrl, string relativePath)
    {
        if (!Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var root) ||
            (root.Scheme != Uri.UriSchemeHttp && root.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("Ollama URL must be a valid HTTP or HTTPS address.");

        var normalizedRoot = root.ToString().TrimEnd('/') + "/";
        return new Uri(new Uri(normalizedRoot), relativePath);
    }
}
