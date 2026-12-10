using System.IO;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Movies.Models;
using MovieManager.Modules.Profiles.Services;

namespace MovieManager.Modules.Movies.Services;

public sealed class AdvancedSearchService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private string StatePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MovieManager", "search-state.json");

    public async Task<IReadOnlyList<AdvancedSearchResult>> SearchAsync(
        AdvancedSearchCriteria criteria, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        List<Movie> movies = criteria.CatalogType is "All" or "Movies"
            ? await db.Movies.AsNoTracking().ToListAsync(ct) : [];
        List<TvSeries> series = criteria.CatalogType is "All" or "Series"
            ? await db.TvSeries.AsNoTracking().ToListAsync(ct) : [];

        var profileId = ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue)
            profileId = await db.UserProfiles.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
        List<ProfileCatalogWatchState> profileStates = profileId.HasValue
            ? await db.ProfileCatalogWatchStates.AsNoTracking()
                .Where(x => x.ProfileId == profileId.Value &&
                    (x.CatalogType == "Movie" || x.CatalogType == "Series"))
                .ToListAsync(ct)
            : [];
        var movieStatuses = profileStates.Where(x => x.CatalogType == "Movie")
            .ToDictionary(x => x.CatalogItemId, x => x.Status);
        var seriesStatuses = profileStates.Where(x => x.CatalogType == "Series")
            .ToDictionary(x => x.CatalogItemId, x => x.Status);

        var movieIds = movies.Select(x => x.Id).ToHashSet();
        var credits = await db.MovieCredits.AsNoTracking().Include(x => x.Person)
            .Where(x => movieIds.Contains(x.MovieId)).ToListAsync(ct);
        var files = await db.MovieFiles.AsNoTracking().Where(x => movieIds.Contains(x.MovieId)).ToListAsync(ct);
        var fileIds = files.Select(x => x.Id).ToHashSet();
        var audio = await db.AudioTracks.AsNoTracking().Where(x => fileIds.Contains(x.MovieFileId)).ToListAsync(ct);
        var subtitles = await db.SubtitleTracks.AsNoTracking().Where(x => fileIds.Contains(x.MovieFileId)).ToListAsync(ct);

        var results = new List<AdvancedSearchResult>();
        foreach (var movie in movies)
        {
            var movieCredits = credits.Where(x => x.MovieId == movie.Id).ToList();
            var movieFiles = files.Where(x => x.MovieId == movie.Id).ToList();
            var movieAudio = audio.Where(x => movieFiles.Any(f => f.Id == x.MovieFileId)).ToList();
            var movieSubs = subtitles.Where(x => movieFiles.Any(f => f.Id == x.MovieFileId)).ToList();
            var genres = ParseGenres(movie.GenresJson);
            var watchStatus = movieStatuses.GetValueOrDefault(movie.Id, "PlanToWatch");
            var personMatch = string.IsNullOrWhiteSpace(criteria.Person) ||
                movieCredits.Any(x =>
                    (criteria.CreditType == "Any" ||
                     (criteria.CreditType == "Actor" && x.CreditType == "Cast") ||
                     (criteria.CreditType == "Director" && (x.CreditType == "Director" ||
                         x.Job?.Contains("director", StringComparison.OrdinalIgnoreCase) == true))) &&
                    Contains(x.Person?.Name, criteria.Person, x.Person?.NameLocalized));
            var result = new AdvancedSearchResult
            {
                CatalogType = "Movie", Id = movie.Id,
                Title = movie.TitleLocalized ?? movie.TitleOriginal,
                OriginalTitle = movie.TitleOriginal,
                Year = movie.ReleaseYear,
                Genres = string.Join(", ", genres),
                Country = movie.CountryCodes ?? "",
                ImdbId = movie.ImdbId ?? "",
                ImdbRating = movie.ImdbRating,
                TmdbRating = movie.TmdbRating,
                RottenTomatoesScore = movie.RottenTomatoesCriticScore,
                Resolution = string.Join(", ", movieFiles.Select(x => x.Resolution).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct()),
                AudioLanguages = string.Join(", ", movieAudio.Select(x => x.LanguageCode).Distinct()),
                SubtitleLanguages = string.Join(", ", movieSubs.Select(x => x.LanguageCode).Distinct()),
                WatchStatus = watchStatus,
                PosterPath = movie.PosterPath ?? ""
            };
            if (MatchesText(criteria.Query, movie.TitleOriginal, movie.TitleLocalized, movie.ImdbId) &&
                personMatch && ContainsAny(genres, criteria.Genre) && Contains(movie.CountryCodes, criteria.Country) &&
                YearMatches(movie.ReleaseYear, criteria) &&
                RatingMatches(movie.ImdbRating, criteria.ImdbMinimum) &&
                RatingMatches(movie.TmdbRating, criteria.TmdbMinimum) &&
                RatingMatches(movie.RottenTomatoesCriticScore, criteria.RottenTomatoesMinimum) &&
                ResolutionMatches(movieFiles.Select(x => x.Resolution), criteria.Resolution) &&
                LanguageMatches(movieAudio.Select(x => x.LanguageCode), criteria.AudioLanguage) &&
                LanguageMatches(movieSubs.Select(x => x.LanguageCode), criteria.SubtitleLanguage) &&
                (criteria.WatchStatus == "Any" || string.Equals(watchStatus, criteria.WatchStatus, StringComparison.OrdinalIgnoreCase)))
                results.Add(result);
        }

        foreach (var item in series)
        {
            var genres = ParseGenres(item.GenresJson);
            var watchStatus = seriesStatuses.GetValueOrDefault(item.Id, "PlanToWatch");
            if (!MatchesText(criteria.Query, item.TitleOriginal, item.TitleLocalized, item.ImdbId) ||
                !ContainsAny(genres, criteria.Genre) || !Contains(item.CountryCodes, criteria.Country) ||
                !YearMatches(item.ReleaseYear, criteria) ||
                (criteria.WatchStatus != "Any" && !string.Equals(watchStatus, criteria.WatchStatus, StringComparison.OrdinalIgnoreCase)) ||
                criteria.Person.Length > 0 || criteria.ImdbMinimum.HasValue || criteria.TmdbMinimum.HasValue ||
                criteria.RottenTomatoesMinimum.HasValue || criteria.Resolution != "Any" ||
                criteria.AudioLanguage != "Any" || criteria.SubtitleLanguage != "Any")
                continue;

            results.Add(new AdvancedSearchResult
            {
                CatalogType = "Series", Id = item.Id,
                Title = item.TitleLocalized ?? item.TitleOriginal,
                OriginalTitle = item.TitleOriginal,
                Year = item.ReleaseYear,
                Genres = string.Join(", ", genres),
                Country = item.CountryCodes ?? "",
                ImdbId = item.ImdbId ?? "",
                WatchStatus = watchStatus,
                PosterPath = item.PosterPath ?? ""
            });
        }

        return results.OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<SearchState> LoadStateAsync(CancellationToken ct = default)
    {
        if (!File.Exists(StatePath)) return new SearchState();
        try
        {
            var json = await File.ReadAllTextAsync(StatePath, ct);
            return JsonSerializer.Deserialize<SearchState>(json) ?? new SearchState();
        }
        catch (JsonException) { return new SearchState(); }
    }

    public async Task SaveStateAsync(SearchState state, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        var temp = StatePath + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(state, JsonOptions), ct);
        File.Move(temp, StatePath, true);
    }

    private static bool Contains(string? source, string value, string? alternate = null) =>
        string.IsNullOrWhiteSpace(value) ||
        (source?.Contains(value, StringComparison.OrdinalIgnoreCase) ?? false) ||
        (alternate?.Contains(value, StringComparison.OrdinalIgnoreCase) ?? false);

    private static bool MatchesText(string query, params string?[] values) =>
        string.IsNullOrWhiteSpace(query) || values.Any(x => Contains(x, query));

    private static bool ContainsAny(IEnumerable<string> values, string query) =>
        string.IsNullOrWhiteSpace(query) || values.Any(x => Contains(x, query));

    private static bool YearMatches(int? year, AdvancedSearchCriteria c) =>
        (!c.YearFrom.HasValue || year >= c.YearFrom) && (!c.YearTo.HasValue || year <= c.YearTo);

    private static bool RatingMatches(double? rating, double? minimum) =>
        !minimum.HasValue || (rating.HasValue && rating.Value >= minimum.Value);

    private static bool ResolutionMatches(IEnumerable<string?> values, string filter) =>
        filter == "Any" || values.Any(x => x?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true ||
            (filter == "4K" && x?.Contains("2160", StringComparison.OrdinalIgnoreCase) == true));

    private static bool LanguageMatches(IEnumerable<string> values, string filter) =>
        filter == "Any" || values.Any(x => filter == "Persian"
            ? x.StartsWith("fa", StringComparison.OrdinalIgnoreCase) || x.StartsWith("per", StringComparison.OrdinalIgnoreCase)
            : filter == "English"
                ? x.StartsWith("en", StringComparison.OrdinalIgnoreCase) || x.StartsWith("eng", StringComparison.OrdinalIgnoreCase)
                : string.Equals(x, filter, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<string> ParseGenres(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            return doc.RootElement.EnumerateArray().Select(x =>
                x.ValueKind == JsonValueKind.String ? x.GetString() :
                x.ValueKind == JsonValueKind.Object && x.TryGetProperty("name", out var name) ? name.GetString() : null)
                .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToList();
        }
        catch (JsonException) { return []; }
    }
}
