using System.Net.Http;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.People.Services;

public sealed record PersonCollaborationRow(
    int PersonId, string Name, string? ProfilePath, int SharedMovieCount, string SharedMovies);

public sealed class PersonDiscoveryService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public async Task<IReadOnlyList<PersonCollaborationRow>> GetCollaboratorsAsync(
        int personId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movieIds = await db.MovieCredits.AsNoTracking()
            .Where(x => x.PersonId == personId).Select(x => x.MovieId).Distinct().ToListAsync(ct);
        if (movieIds.Count == 0) return [];

        var credits = await db.MovieCredits.AsNoTracking()
            .Where(x => movieIds.Contains(x.MovieId) && x.PersonId != personId)
            .Include(x => x.Person).Include(x => x.Movie)
            .ToListAsync(ct);

        return credits.Where(x => x.Person is not null)
            .GroupBy(x => x.PersonId)
            .Select(group =>
            {
                var movies = group.Select(x => x.Movie)
                    .Where(x => x is not null).DistinctBy(x => x!.Id)
                    .Select(x => x!.TitleLocalized ?? x.TitleOriginal).ToList();
                var person = group.First().Person!;
                return new PersonCollaborationRow(person.Id,
                    person.NameLocalized ?? person.Name, person.ProfilePath,
                    movies.Count, string.Join(" · ", movies.Take(4)));
            })
            .OrderByDescending(x => x.SharedMovieCount)
            .ThenBy(x => x.Name)
            .Take(30).ToList();
    }

    public async Task<int> SyncKnownFilmographyAsync(int personId, CancellationToken ct = default)
    {
        var apiKey = Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Set MOVIEMANAGER_TMDB_API_KEY before syncing filmography.");

        await using var db = DatabaseBootstrapper.CreateContext();
        var person = await db.People.FirstOrDefaultAsync(x => x.Id == personId, ct)
            ?? throw new KeyNotFoundException("Person not found.");
        if (!person.TmdbId.HasValue)
            throw new InvalidOperationException("This person has no TMDB ID.");

        var url = $"https://api.themoviedb.org/3/person/{person.TmdbId.Value}/combined_credits" +
                  $"?api_key={Uri.EscapeDataString(apiKey)}&language=en-US";
        using var response = await Http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        var localMovies = await db.Movies.Where(x => x.TmdbId.HasValue)
            .Select(x => new { x.Id, TmdbId = x.TmdbId!.Value }).ToListAsync(ct);
        var movieMap = localMovies.GroupBy(x => x.TmdbId).ToDictionary(x => x.Key, x => x.First().Id);
        var existing = await db.MovieCredits.Where(x => x.PersonId == personId)
            .Select(x => new { x.MovieId, x.CreditType, x.CharacterName, x.Job }).ToListAsync(ct);
        var added = 0;

        foreach (var section in new[] { ("cast", "Cast"), ("crew", "Crew") })
        {
            if (!json.RootElement.TryGetProperty(section.Item1, out var items) ||
                items.ValueKind != JsonValueKind.Array) continue;

            foreach (var item in items.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                var mediaType = ReadString(item, "media_type");
                if (!string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase)) continue;
                var tmdbId = ReadInt(item, "id");
                if (!tmdbId.HasValue || !movieMap.TryGetValue(tmdbId.Value, out var movieId)) continue;

                var character = section.Item2 == "Cast" ? ReadString(item, "character") : null;
                var department = ReadString(item, "department");
                var job = section.Item2 == "Cast" ? "Actor" : ReadString(item, "job");
                var creditType = section.Item2 == "Cast" ? "Cast" : MapCrewType(department, job);
                var duplicate = existing.Any(x => x.MovieId == movieId &&
                    x.CreditType == creditType && x.CharacterName == character && x.Job == job);
                if (duplicate) continue;

                db.MovieCredits.Add(new MovieCredit
                {
                    MovieId = movieId,
                    PersonId = personId,
                    CreditType = creditType,
                    CharacterName = character,
                    Department = department,
                    Job = job,
                    SortOrder = ReadInt(item, "order") ?? 0
                });
                existing.Add(new { MovieId = movieId, CreditType = creditType, CharacterName = character, Job = job });
                added++;
            }
        }

        if (added > 0)
        {
            person.UpdatedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        return added;
    }

    private static string MapCrewType(string? department, string? job)
    {
        if (string.Equals(job, "Director", StringComparison.OrdinalIgnoreCase)) return "Director";
        if (string.Equals(department, "Writing", StringComparison.OrdinalIgnoreCase)) return "Writer";
        if (string.Equals(department, "Production", StringComparison.OrdinalIgnoreCase) &&
            (job?.Contains("producer", StringComparison.OrdinalIgnoreCase) ?? false)) return "Producer";
        if (string.Equals(department, "Camera", StringComparison.OrdinalIgnoreCase)) return "Cinematographer";
        if (string.Equals(department, "Sound", StringComparison.OrdinalIgnoreCase)) return "Composer";
        if (string.Equals(department, "Editing", StringComparison.OrdinalIgnoreCase)) return "Editor";
        return "Other";
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static int? ReadInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var number) ? number : null;
}
