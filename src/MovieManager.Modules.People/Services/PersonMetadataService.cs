using System.Net.Http;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.People.Services;

public sealed class PersonMetadataService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };

    public async Task RefreshBiographyAsync(int personId, CancellationToken ct = default)
    {
        var key = Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("Set MOVIEMANAGER_TMDB_API_KEY first.");

        await using var db = DatabaseBootstrapper.CreateContext();
        var person = await db.People.FirstOrDefaultAsync(x => x.Id == personId, ct)
            ?? throw new KeyNotFoundException("Person not found.");
        if (!person.TmdbId.HasValue) throw new InvalidOperationException("This person has no TMDB ID.");

        var english = await FetchAsync(person.TmdbId.Value, key, "en-US", ct);
        var persian = await FetchAsync(person.TmdbId.Value, key, "fa-IR", ct);

        // Do not replace existing biography with an empty provider response.
        if (!string.IsNullOrWhiteSpace(english.Biography))
            person.Biography = english.Biography;
        if (!string.IsNullOrWhiteSpace(persian.Biography))
            person.BiographyLocalized = persian.Biography;
        if (!string.IsNullOrWhiteSpace(english.Name))
            person.Name = english.Name;
        if (!string.IsNullOrWhiteSpace(persian.Name))
            person.NameLocalized = persian.Name;
        if (!string.IsNullOrWhiteSpace(english.PlaceOfBirth))
            person.PlaceOfBirth = english.PlaceOfBirth;
        if (DateTime.TryParse(english.Birthday, out var birthday))
            person.BirthDate = birthday.Date;
        if (DateTime.TryParse(english.Deathday, out var deathday))
            person.DeathDate = deathday.Date;
        person.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    private static async Task<PersonResponse> FetchAsync(int tmdbId, string key, string language, CancellationToken ct)
    {
        var uri = $"https://api.themoviedb.org/3/person/{tmdbId}?api_key={Uri.EscapeDataString(key)}&language={Uri.EscapeDataString(language)}";
        using var response = await Http.GetAsync(uri, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = json.RootElement;
        return new PersonResponse(
            Read(root, "name"), Read(root, "biography"), Read(root, "place_of_birth"),
            Read(root, "birthday"), Read(root, "deathday"));
    }

    private static string? Read(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private sealed record PersonResponse(string? Name, string? Biography, string? PlaceOfBirth,
        string? Birthday, string? Deathday);
}
