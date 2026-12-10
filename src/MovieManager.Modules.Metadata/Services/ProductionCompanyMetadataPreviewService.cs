using System.Net;
using System.Net.Http;
using System.Text.Json;
using MovieManager.Modules.Metadata.Models;
using MovieManager.Modules.Settings.Services;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>
/// Retrieves production-company data from TMDB for preview only. This service deliberately has
/// no DbContext dependency and never creates or updates ProductionCompany rows.
/// </summary>
public sealed class ProductionCompanyMetadataPreviewService
{
    private const string ApiRoot = "https://api.themoviedb.org/3";
    private const string ImageRoot = "https://image.tmdb.org/t/p/";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly SettingsService _settingsService;

    public ProductionCompanyMetadataPreviewService(SettingsService? settingsService = null)
        => _settingsService = settingsService ?? new SettingsService();

    public async Task<ProductionCompanyPreviewResult> FetchForMovieAsync(
        int movieTmdbId, CancellationToken cancellationToken = default)
    {
        if (movieTmdbId <= 0) throw new ArgumentOutOfRangeException(nameof(movieTmdbId));
        var settings = await _settingsService.LoadAsync(cancellationToken);
        var apiKey = settings.TmdbApiKey?.Trim();
        if (string.IsNullOrWhiteSpace(apiKey))
            apiKey = Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY")?.Trim();
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("TMDB API Key is missing. Configure it in Settings > Providers.");

        var warnings = new List<string>();
        using var movieJson = await GetJsonAsync(
            $"{ApiRoot}/movie/{movieTmdbId}?api_key={Uri.EscapeDataString(apiKey)}&language=en-US",
            cancellationToken);
        if (!movieJson.RootElement.TryGetProperty("production_companies", out var companiesElement) ||
            companiesElement.ValueKind != JsonValueKind.Array)
            return new ProductionCompanyPreviewResult(movieTmdbId, [], ["TMDB did not return production companies for this movie."], DateTime.UtcNow);

        var companies = companiesElement.EnumerateArray()
            .Select((item, index) => new CompanyStub(
                ReadInt(item, "id"), ReadString(item, "name") ?? "", ReadString(item, "origin_country"),
                ReadString(item, "logo_path"), index))
            .Where(x => x.Id > 0 && !string.IsNullOrWhiteSpace(x.Name))
            .GroupBy(x => x.Id).Select(x => x.First()).ToArray();

        var result = new List<ProductionCompanyPreview>(companies.Length);
        using var gate = new SemaphoreSlim(3, 3);
        var tasks = companies.Select(async stub =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                var englishTask = GetCompanyAsync(stub.Id, apiKey, "en-US", cancellationToken);
                var persianTask = GetCompanyAsync(stub.Id, apiKey, "fa-IR", cancellationToken);
                await Task.WhenAll(englishTask, persianTask);
                var en = await englishTask;
                var fa = await persianTask;
                var logoPath = en.LogoPath ?? fa.LogoPath ?? stub.LogoPath;
                return new ProductionCompanyPreview
                {
                    TmdbId = stub.Id,
                    NameEnglish = FirstNonEmpty(en.Name, stub.Name),
                    TmdbNameEnglish = FirstNonEmpty(en.Name, stub.Name),
                    NamePersian = DifferentOrNull(fa.Name, FirstNonEmpty(en.Name, stub.Name)),
                    CountryCode = FirstNonEmpty(en.OriginCountry, stub.CountryCode),
                    Homepage = en.Homepage ?? fa.Homepage,
                    LogoPath = logoPath,
                    LogoUrl = string.IsNullOrWhiteSpace(logoPath) ? null : $"{ImageRoot}original{logoPath}",
                    TmdbLogoUrl = string.IsNullOrWhiteSpace(logoPath) ? null : $"{ImageRoot}original{logoPath}",
                    SortOrder = stub.SortOrder
                };
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
            {
                lock (warnings) warnings.Add($"Company {stub.Name} (TMDB {stub.Id}) could not be fully loaded: {ex.Message}");
                return new ProductionCompanyPreview
                {
                    TmdbId = stub.Id,
                    NameEnglish = stub.Name,
                    CountryCode = stub.CountryCode,
                    LogoPath = stub.LogoPath,
                    LogoUrl = string.IsNullOrWhiteSpace(stub.LogoPath) ? null : $"{ImageRoot}original{stub.LogoPath}",
                    TmdbLogoUrl = string.IsNullOrWhiteSpace(stub.LogoPath) ? null : $"{ImageRoot}original{stub.LogoPath}",
                    SortOrder = stub.SortOrder
                };
            }
            finally { gate.Release(); }
        }).ToArray();

        var fetched = await Task.WhenAll(tasks);
        result.AddRange(fetched.OrderBy(x => x.SortOrder));
        return new ProductionCompanyPreviewResult(movieTmdbId, result, warnings, DateTime.UtcNow);
    }

    private static async Task<CompanyLanguageData> GetCompanyAsync(int id, string apiKey, string language, CancellationToken ct)
    {
        using var json = await GetJsonAsync(
            $"{ApiRoot}/company/{id}?api_key={Uri.EscapeDataString(apiKey)}&language={Uri.EscapeDataString(language)}", ct);
        var root = json.RootElement;
        return new CompanyLanguageData(ReadString(root, "name"), ReadString(root, "origin_country"),
            ReadString(root, "logo_path"), ReadString(root, "homepage"));
    }

    private static async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new HttpRequestException("TMDB resource was not found (404).");
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
    private static int ReadInt(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.TryGetInt32(out var number) ? number : 0;
    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "";
    private static string? DifferentOrNull(string? value, string english) =>
        string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), english.Trim(), StringComparison.OrdinalIgnoreCase)
            ? null : value.Trim();

    private sealed record CompanyStub(int Id, string Name, string? CountryCode, string? LogoPath, int SortOrder);
    private sealed record CompanyLanguageData(string? Name, string? OriginCountry, string? LogoPath, string? Homepage);
}
