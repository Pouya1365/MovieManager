using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using MovieManager.Modules.Metadata.Models;
using MovieManager.Modules.Settings.Services;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>
/// Fetches TMDB genres, keywords, countries, languages, release certifications and financial figures.
/// Preview-only: this service has no DbContext and never writes to the catalog database.
/// </summary>
public sealed class MovieProductionDetailsPreviewService
{
    private const string ApiRoot = "https://api.themoviedb.org/3";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly SettingsService _settings;

    public MovieProductionDetailsPreviewService(SettingsService? settings = null)
        => _settings = settings ?? new SettingsService();

    public async Task<MovieProductionDetailsPreview> FetchAsync(int tmdbId, CancellationToken ct = default)
    {
        if (tmdbId <= 0) throw new ArgumentOutOfRangeException(nameof(tmdbId));
        var appSettings = await _settings.LoadAsync(ct);
        var apiKey = appSettings.TmdbApiKey?.Trim();
        if (string.IsNullOrWhiteSpace(apiKey))
            apiKey = Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY")?.Trim();
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("TMDB API Key is missing. Configure it in Settings > Providers.");

        using var english = await GetJsonAsync(BuildMovieUrl(tmdbId, apiKey, "en-US"), ct);
        using var persian = await GetJsonAsync(BuildMovieUrl(tmdbId, apiKey, "fa-IR"), ct);
        var en = english.RootElement;
        var fa = persian.RootElement;
        var warnings = new List<string>();

        var genres = ReadLocalizedArray(en, fa, "genres", "id", "name", id => id);
        var keywordsRoot = Get(en, "keywords");
        if (keywordsRoot.ValueKind == JsonValueKind.Object) keywordsRoot = Get(keywordsRoot, "keywords");
        var keywordsFaRoot = Get(fa, "keywords");
        if (keywordsFaRoot.ValueKind == JsonValueKind.Object) keywordsFaRoot = Get(keywordsFaRoot, "keywords");
        var keywords = ReadLocalizedItems(keywordsRoot, keywordsFaRoot);

        var countries = ReadCodeItems(Get(en, "production_countries"), Get(fa, "production_countries"), "iso_3166_1", "name");
        var languages = ReadLanguageItems(Get(en, "spoken_languages"), Get(fa, "spoken_languages"), GetString(en, "original_language"));

        var certifications = new List<MovieCertificationPreview>();
        var releaseDates = Get(Get(en, "release_dates"), "results");
        if (releaseDates.ValueKind == JsonValueKind.Array)
        {
            foreach (var country in releaseDates.EnumerateArray())
            {
                var countryCode = GetString(country, "iso_3166_1");
                var dates = Get(country, "release_dates");
                if (string.IsNullOrWhiteSpace(countryCode) || dates.ValueKind != JsonValueKind.Array) continue;
                foreach (var item in dates.EnumerateArray())
                {
                    var rating = GetString(item, "certification");
                    if (string.IsNullOrWhiteSpace(rating)) continue;
                    var note = GetString(item, "note");
                    if (certifications.Any(x => x.CountryCode == countryCode && x.RatingCode == rating)) continue;
                    certifications.Add(new MovieCertificationPreview(countryCode, rating, note, "TMDB"));
                }
            }
        }

        var financials = new List<MovieFinancialPreview>();
        AddFinancial(financials, "Budget", GetDecimal(en, "budget"));
        AddFinancial(financials, "WorldwideGross", GetDecimal(en, "revenue"));
        if (financials.Count == 0) warnings.Add("TMDB did not provide budget or revenue figures for this title.");
        if (certifications.Count == 0) warnings.Add("No country certification was returned by TMDB. Certification availability varies by release market.");
        warnings.Add("TMDB does not provide reliable filming-location records through the standard movie details endpoint; filming locations were not fabricated and require another verified source.");

        return new MovieProductionDetailsPreview
        {
            TmdbId = tmdbId,
            Genres = genres,
            Keywords = keywords,
            Countries = countries,
            Languages = languages,
            Certifications = certifications,
            Financials = financials,
            Warnings = warnings,
            RetrievedUtc = DateTime.UtcNow
        };
    }

    private static string BuildMovieUrl(int id, string key, string language) =>
        $"{ApiRoot}/movie/{id}?api_key={Uri.EscapeDataString(key)}&language={Uri.EscapeDataString(language)}&append_to_response=keywords,release_dates";

    private static async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new HttpRequestException("TMDB movie was not found (404).");
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    private static List<MovieGenrePreview> ReadLocalizedArray(JsonElement en, JsonElement fa, string property, string idKey, string nameKey, Func<int, int> idMap)
    {
        var english = Get(en, property); var persian = Get(fa, property);
        var faMap = new Dictionary<int, string>();
        if (persian.ValueKind == JsonValueKind.Array)
            foreach (var item in persian.EnumerateArray()) { var id = GetInt(item, idKey); var name = GetString(item, nameKey); if (id > 0 && !string.IsNullOrWhiteSpace(name)) faMap[id] = name; }
        var result = new List<MovieGenrePreview>();
        if (english.ValueKind == JsonValueKind.Array)
            foreach (var item in english.EnumerateArray()) { var id = GetInt(item, idKey); var name = GetString(item, nameKey); if (id > 0 && !string.IsNullOrWhiteSpace(name)) result.Add(new(idMap(id), name, faMap.GetValueOrDefault(id))); }
        return result;
    }

    private static List<MovieKeywordPreview> ReadLocalizedItems(JsonElement en, JsonElement fa)
    {
        var faMap = new Dictionary<int, string>();
        if (fa.ValueKind == JsonValueKind.Array)
            foreach (var item in fa.EnumerateArray()) { var id = GetInt(item, "id"); var name = GetString(item, "name"); if (id > 0 && !string.IsNullOrWhiteSpace(name)) faMap[id] = name; }
        var result = new List<MovieKeywordPreview>();
        if (en.ValueKind == JsonValueKind.Array)
            foreach (var item in en.EnumerateArray()) { var id = GetInt(item, "id"); var name = GetString(item, "name"); if (id > 0 && !string.IsNullOrWhiteSpace(name)) result.Add(new(id, name, faMap.GetValueOrDefault(id))); }
        return result;
    }

    private static List<MovieCountryPreview> ReadCodeItems(JsonElement en, JsonElement fa, string codeKey, string nameKey, string? originalCode = null)
    {
        var faMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (fa.ValueKind == JsonValueKind.Array)
            foreach (var item in fa.EnumerateArray()) { var code = GetString(item, codeKey); var name = GetString(item, nameKey); if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(name)) faMap[code] = name; }
        var result = new List<MovieCountryPreview>();
        if (en.ValueKind == JsonValueKind.Array)
            foreach (var item in en.EnumerateArray())
            {
                var code = GetString(item, codeKey); var name = GetString(item, nameKey);
                if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(name))
                    result.Add(new(code, name, faMap.GetValueOrDefault(code), string.Equals(code, originalCode, StringComparison.OrdinalIgnoreCase)));
            }
        return result;
    }


    private static List<MovieLanguagePreview> ReadLanguageItems(JsonElement en, JsonElement fa, string? originalCode)
    {
        var faMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (fa.ValueKind == JsonValueKind.Array)
            foreach (var item in fa.EnumerateArray())
            {
                var code = GetString(item, "iso_639_1");
                var name = GetString(item, "name");
                if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(name)) faMap[code] = name;
            }
        var result = new List<MovieLanguagePreview>();
        if (en.ValueKind == JsonValueKind.Array)
            foreach (var item in en.EnumerateArray())
            {
                var code = GetString(item, "iso_639_1");
                var name = GetString(item, "english_name");
                if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(name))
                    result.Add(new(code, name, faMap.GetValueOrDefault(code), string.Equals(code, originalCode, StringComparison.OrdinalIgnoreCase)));
            }
        return result;
    }

    private static void AddFinancial(List<MovieFinancialPreview> list, string type, decimal? amount)
    {
        if (amount is > 0) list.Add(new(type, amount.Value, "USD", "TMDB"));
    }

    private static JsonElement Get(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) ? value : default;
    private static string? GetString(JsonElement element, string property) =>
        Get(element, property).ValueKind == JsonValueKind.String ? Get(element, property).GetString() : null;
    private static int GetInt(JsonElement element, string property) => Get(element, property).TryGetInt32(out var value) ? value : 0;
    private static decimal? GetDecimal(JsonElement element, string property) =>
        Get(element, property).ValueKind == JsonValueKind.Number && Get(element, property).TryGetDecimal(out var value) ? value : null;
}
