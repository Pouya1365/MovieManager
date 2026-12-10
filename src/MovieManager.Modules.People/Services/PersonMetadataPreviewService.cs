using System.Net.Http;
using System.Text.Json;

namespace MovieManager.Modules.People.Services;

/// <summary>Read-only TMDB person preview. It never writes to the catalog database.</summary>
public sealed class PersonMetadataPreviewService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private const string ApiRoot = "https://api.themoviedb.org/3";
    private const string ImageRoot = "https://image.tmdb.org/t/p/";

    public async Task<PersonMetadataPreview> FetchAsync(int tmdbPersonId, CancellationToken ct = default)
    {
        if (tmdbPersonId <= 0) throw new ArgumentOutOfRangeException(nameof(tmdbPersonId));
        var key = Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("TMDB API Key is missing. Configure it in MovieManager settings.");

        var englishTask = GetPersonAsync(tmdbPersonId, key, "en-US", ct);
        var persianTask = GetPersonAsync(tmdbPersonId, key, "fa-IR", ct);
        var imagesTask = GetImagesAsync(tmdbPersonId, key, ct);
        var creditsTask = GetCreditsAsync(tmdbPersonId, key, ct);
        await Task.WhenAll(englishTask, persianTask, imagesTask, creditsTask);

        var en = await englishTask;
        var fa = await persianTask;
        return new PersonMetadataPreview(
            tmdbPersonId,
            en.Name,
            fa.Name,
            en.Biography,
            fa.Biography,
            en.Birthday,
            en.Deathday,
            en.PlaceOfBirth,
            en.KnownForDepartment,
            imagesTask.Result,
            creditsTask.Result,
            DateTime.UtcNow);
    }

    private static async Task<PersonLanguagePreview> GetPersonAsync(int id, string key, string language, CancellationToken ct)
    {
        using var json = await GetJsonAsync($"{ApiRoot}/person/{id}?api_key={Uri.EscapeDataString(key)}&language={Uri.EscapeDataString(language)}", ct);
        var root = json.RootElement;
        return new PersonLanguagePreview(Read(root, "name"), Read(root, "biography"), Read(root, "birthday"),
            Read(root, "deathday"), Read(root, "place_of_birth"), Read(root, "known_for_department"));
    }

    private static async Task<IReadOnlyList<PersonProfileImagePreview>> GetImagesAsync(int id, string key, CancellationToken ct)
    {
        using var json = await GetJsonAsync($"{ApiRoot}/person/{id}/images?api_key={Uri.EscapeDataString(key)}", ct);
        if (!json.RootElement.TryGetProperty("profiles", out var profiles) || profiles.ValueKind != JsonValueKind.Array)
            return Array.Empty<PersonProfileImagePreview>();
        return profiles.EnumerateArray().Select((x, index) =>
        {
            var path = Read(x, "file_path");
            return new PersonProfileImagePreview(path,
                string.IsNullOrWhiteSpace(path) ? null : $"{ImageRoot}original{path}",
                Int(x, "width"), Int(x, "height"), Read(x, "iso_639_1"), Read(x, "vote_average"), index);
        }).Where(x => !string.IsNullOrWhiteSpace(x.FilePath)).ToArray();
    }

    private static async Task<IReadOnlyList<PersonFilmographyPreview>> GetCreditsAsync(int id, string key, CancellationToken ct)
    {
        using var json = await GetJsonAsync($"{ApiRoot}/person/{id}/combined_credits?api_key={Uri.EscapeDataString(key)}&language=en-US", ct);
        if (!json.RootElement.TryGetProperty("cast", out var cast) || cast.ValueKind != JsonValueKind.Array)
            return Array.Empty<PersonFilmographyPreview>();
        return cast.EnumerateArray().Select(x => new PersonFilmographyPreview(
            Int(x, "id"), Read(x, "title") ?? Read(x, "name"), Read(x, "media_type"),
            Read(x, "character"), Read(x, "release_date") ?? Read(x, "first_air_date"),
            Int(x, "order"), Read(x, "poster_path") is { } poster ? $"{ImageRoot}w342{poster}" : null))
            .Where(x => x.TmdbId > 0 && !string.IsNullOrWhiteSpace(x.Title))
            .OrderBy(x => x.ReleaseDate, StringComparer.Ordinal).ToArray();
    }

    private static async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    private static string? Read(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static int Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;
}

public sealed record PersonMetadataPreview(
    int TmdbPersonId, string? NameEnglish, string? NamePersian, string? BiographyEnglish,
    string? BiographyPersian, string? Birthday, string? Deathday, string? PlaceOfBirth,
    string? KnownForDepartment, IReadOnlyList<PersonProfileImagePreview> Images,
    IReadOnlyList<PersonFilmographyPreview> Filmography, DateTime FetchedUtc);

public sealed record PersonProfileImagePreview(string? FilePath, string? ImageUrl, int Width,
    int Height, string? LanguageCode, string? VoteAverage, int ProviderOrder);

public sealed record PersonFilmographyPreview(int TmdbId, string? Title, string? MediaType,
    string? Character, string? ReleaseDate, int Order, string? PosterUrl);

internal sealed record PersonLanguagePreview(string? Name, string? Biography, string? Birthday,
    string? Deathday, string? PlaceOfBirth, string? KnownForDepartment);
