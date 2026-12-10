using System.Net;
using System.Net.Http;
using System.Text.Json;
using MovieManager.Modules.Metadata.Models;
using MovieManager.Modules.Settings.Services;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>Fetches official TMDB collection metadata for preview only; it never writes to the database.</summary>
public sealed class MovieCollectionMetadataPreviewService
{
    private const string ApiRoot = "https://api.themoviedb.org/3";
    private const string ImageRoot = "https://image.tmdb.org/t/p/";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly SettingsService _settingsService;

    public MovieCollectionMetadataPreviewService(SettingsService? settingsService = null)
        => _settingsService = settingsService ?? new SettingsService();

    public async Task<MovieCollectionPreview?> FetchForMovieAsync(int movieTmdbId, CancellationToken ct = default)
    {
        if (movieTmdbId <= 0) throw new ArgumentOutOfRangeException(nameof(movieTmdbId));
        var settings = await _settingsService.LoadAsync(ct);
        var apiKey = settings.TmdbApiKey?.Trim();
        if (string.IsNullOrWhiteSpace(apiKey))
            apiKey = Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY")?.Trim();
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("TMDB API Key is missing. Configure it in Settings > Providers.");

        using var movie = await GetJsonAsync($"{ApiRoot}/movie/{movieTmdbId}?api_key={Uri.EscapeDataString(apiKey)}&language=en-US", ct);
        if (!movie.RootElement.TryGetProperty("belongs_to_collection", out var belongs) ||
            belongs.ValueKind != JsonValueKind.Object || !belongs.TryGetProperty("id", out var idElement) ||
            !idElement.TryGetInt32(out var collectionId) || collectionId <= 0)
            return null;

        // English is the canonical source. An error in the optional Persian locale
        // must not discard a valid official TMDB collection and its artwork.
        var en = await GetCollectionAsync(collectionId, apiKey, "en-US", ct);
        CollectionLanguageData fa;
        try
        {
            fa = await GetCollectionAsync(collectionId, apiKey, "fa-IR", ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            System.Diagnostics.Trace.TraceWarning($"TMDB collection {collectionId} fa-IR unavailable: {ex.Message}");
            fa = new CollectionLanguageData(null, null, null, null);
        }
        var nameEnglish = First(en.Name, ReadString(belongs, "name"));
        var namePersian = DifferentOrNull(fa.Name, nameEnglish);
        var poster = First(fa.PosterPath, en.PosterPath);
        var backdrop = First(fa.BackdropPath, en.BackdropPath);

        return new MovieCollectionPreview
        {
            TmdbId = collectionId, NameEnglish = nameEnglish, NamePersian = namePersian,
            OverviewEnglish = en.Overview, OverviewPersian = DifferentOrNull(fa.Overview, en.Overview),
            PosterPath = poster, BackdropPath = backdrop,
            PosterUrl = string.IsNullOrWhiteSpace(poster) ? null : $"{ImageRoot}w500{poster}",
            BackdropUrl = string.IsNullOrWhiteSpace(backdrop) ? null : $"{ImageRoot}w1280{backdrop}"
        };
    }

    private static async Task<CollectionLanguageData> GetCollectionAsync(int id, string apiKey, string language, CancellationToken ct)
    {
        using var json = await GetJsonAsync($"{ApiRoot}/collection/{id}?api_key={Uri.EscapeDataString(apiKey)}&language={Uri.EscapeDataString(language)}", ct);
        var root = json.RootElement;
        return new CollectionLanguageData(ReadString(root, "name"), ReadString(root, "overview"),
            ReadString(root, "poster_path"), ReadString(root, "backdrop_path"));
    }

    private static async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) throw new HttpRequestException("TMDB collection was not found (404).");
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static string First(params string?[] values) => values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "";
    private static string? DifferentOrNull(string? value, string english) =>
        string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), english.Trim(), StringComparison.OrdinalIgnoreCase) ? null : value.Trim();
    private sealed record CollectionLanguageData(string? Name, string? Overview, string? PosterPath, string? BackdropPath);
}
