using System.Text.Json;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Statistics.Models;

namespace MovieManager.Modules.Statistics.Services;

public sealed class StatisticsService
{
    public async Task<IReadOnlyList<StatisticsProfileOption>> GetProfilesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var profiles = await db.UserProfiles.AsNoTracking().OrderBy(x => x.DisplayName).ToListAsync(ct);
        return new[] { new StatisticsProfileOption { Id = null, DisplayName = "All profiles / همه پروفایل‌ها" } }
            .Concat(profiles.Select(x => new StatisticsProfileOption { Id = x.Id, DisplayName = x.DisplayName }))
            .ToList();
    }

    public async Task<YearlyCinemaRecap> GetYearlyRecapAsync(int? profileId, int year, CancellationToken ct = default)
    {
        if (year < 1900 || year > DateTime.Now.Year + 1) throw new ArgumentOutOfRangeException(nameof(year));
        await using var db = DatabaseBootstrapper.CreateContext();
        var localStart = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Local);
        var localEnd = localStart.AddYears(1);
        var startUtc = localStart.ToUniversalTime();
        var endUtc = localEnd.ToUniversalTime();
        var historyQuery = db.ProfileWatchHistory.AsNoTracking()
            .Where(x => x.WatchedAtUtc >= startUtc && x.WatchedAtUtc < endUtc);
        if (profileId.HasValue) historyQuery = historyQuery.Where(x => x.ProfileId == profileId.Value);
        var history = await historyQuery.ToListAsync(ct);
        var movieIds = history.Where(x => x.CatalogType == "Movie").Select(x => x.CatalogItemId).Distinct().ToList();
        var movies = await db.Movies.AsNoTracking().Where(x => movieIds.Contains(x.Id)).ToListAsync(ct);
        var genres = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var movie in movies)
            foreach (var genre in ParseGenres(movie.GenresJson)) genres[genre] = genres.GetValueOrDefault(genre) + 1;

        var credits = await db.MovieCredits.AsNoTracking()
            .Where(x => movieIds.Contains(x.MovieId))
            .Select(x => new { x.PersonId, x.CreditType, x.Job, Name = x.Person == null ? "" : (x.Person.NameLocalized ?? x.Person.Name) })
            .ToListAsync(ct);
        var topActor = credits.Where(x => x.CreditType.Equals("Cast", StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => x.Name).OrderByDescending(x => x.Count()).Select(x => x.Key).FirstOrDefault() ?? "—";
        var topDirector = credits.Where(x => x.CreditType.Equals("Director", StringComparison.OrdinalIgnoreCase) ||
                (x.Job?.Contains("director", StringComparison.OrdinalIgnoreCase) ?? false))
            .GroupBy(x => x.Name).OrderByDescending(x => x.Count()).Select(x => x.Key).FirstOrDefault() ?? "—";
        var best = movies.Where(x => x.PersonalRating.HasValue).OrderByDescending(x => x.PersonalRating).FirstOrDefault();
        var busiestMonth = history.GroupBy(x => x.WatchedAtUtc.ToLocalTime().Month)
            .OrderByDescending(x => x.Count()).Select(x => x.Key).FirstOrDefault();
        var monthName = busiestMonth == 0 ? "—" : CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(busiestMonth);
        return new YearlyCinemaRecap(
            year, history.Count, movieIds.Count,
            Math.Round(history.Sum(x => Math.Max(0, x.DurationSeconds ?? 0)) / 3600d, 1),
            genres.OrderByDescending(x => x.Value).Select(x => x.Key).FirstOrDefault() ?? "—",
            topActor, topDirector,
            best?.TitleLocalized ?? best?.TitleOriginal ?? "—", best?.PersonalRating ?? 0,
            monthName);
    }

    public async Task<StatisticsSnapshot> GetSnapshotAsync(int? profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movies = await db.Movies.AsNoTracking().ToListAsync(ct);
        var series = await db.TvSeries.AsNoTracking().ToListAsync(ct);
        var episodes = await db.Episodes.AsNoTracking().ToListAsync(ct);
        var stateQuery = db.ProfileCatalogWatchStates.AsNoTracking();
        var historyQuery = db.ProfileWatchHistory.AsNoTracking();
        if (profileId.HasValue)
        {
            stateQuery = stateQuery.Where(x => x.ProfileId == profileId.Value);
            historyQuery = historyQuery.Where(x => x.ProfileId == profileId.Value);
        }

        var watchStates = await stateQuery.ToListAsync(ct);
        var history = await historyQuery.ToListAsync(ct);
        var movieFiles = await db.MovieFiles.AsNoTracking().ToListAsync(ct);
        var episodeFiles = await db.EpisodeFiles.AsNoTracking().ToListAsync(ct);
        var audioTracks = await db.AudioTracks.AsNoTracking().ToListAsync(ct);
        var subtitleTracks = await db.SubtitleTracks.AsNoTracking().ToListAsync(ct);
        var credits = await db.MovieCredits.AsNoTracking().ToListAsync(ct);
        var people = await db.People.AsNoTracking().ToListAsync(ct);
        var awards = await db.MovieAwardRecords.AsNoTracking().ToListAsync(ct);

        var movieIds = movies.Select(x => x.Id).ToHashSet();
        var episodeIds = episodes.Select(x => x.Id).ToHashSet();
        var watchedMovieIds = watchStates
            .Where(x => x.CatalogType == "Movie" && x.IsWatched && movieIds.Contains(x.CatalogItemId))
            .Select(x => x.CatalogItemId)
            .Concat(history.Where(x => x.CatalogType == "Movie" && movieIds.Contains(x.CatalogItemId)).Select(x => x.CatalogItemId))
            .ToHashSet();
        var watchedEpisodeIds = watchStates
            .Where(x => x.CatalogType == "Episode" && x.IsWatched && episodeIds.Contains(x.CatalogItemId))
            .Select(x => x.CatalogItemId)
            .Concat(history.Where(x => x.CatalogType == "Episode" && episodeIds.Contains(x.CatalogItemId)).Select(x => x.CatalogItemId))
            .ToHashSet();

        var watchedMovies = movies.Where(x => watchedMovieIds.Contains(x.Id)).ToList();
        var watchedHistory = history.OrderBy(x => x.WatchedAtUtc).ToList();
        var localWatchDates = watchedHistory.Select(x => x.WatchedAtUtc.ToLocalTime().Date).Distinct().OrderBy(x => x).ToList();
        var streaks = CalculateStreaks(localWatchDates);

        var genreCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var movie in watchedMovies)
        {
            foreach (var genre in ParseGenres(movie.GenresJson))
                genreCounts[genre] = genreCounts.GetValueOrDefault(genre) + 1;
        }

        var releaseYears = watchedMovies.Where(x => x.ReleaseYear.HasValue)
            .GroupBy(x => x.ReleaseYear!.Value).OrderByDescending(x => x.Key).Take(12)
            .ToDictionary(x => x.Key.ToString(), x => x.Count());
        var decades = watchedMovies.Where(x => x.ReleaseYear.HasValue)
            .GroupBy(x => (x.ReleaseYear!.Value / 10) * 10)
            .OrderByDescending(x => x.Key)
            .ToDictionary(x => $"{x.Key}s", x => x.Count());

        var monthly = watchedHistory.GroupBy(x => new DateTime(x.WatchedAtUtc.ToLocalTime().Year, x.WatchedAtUtc.ToLocalTime().Month, 1))
            .OrderByDescending(x => x.Key).Take(12).OrderBy(x => x.Key)
            .ToDictionary(x => x.Key.ToString("yyyy-MM"), x => x.Count());
        var annual = watchedHistory.GroupBy(x => x.WatchedAtUtc.ToLocalTime().Year)
            .OrderByDescending(x => x.Key).Take(8).OrderBy(x => x.Key)
            .ToDictionary(x => x.Key.ToString(), x => x.Count());

        var watchedCreditRows = credits.Where(x => watchedMovieIds.Contains(x.MovieId)).ToList();
        var peopleById = people.ToDictionary(x => x.Id, x => x.NameLocalized ?? x.Name);
        var topPeople = CountPeople(watchedCreditRows, peopleById, _ => true);
        var topActors = CountPeople(watchedCreditRows, peopleById,
            x => x.CreditType.Equals("Cast", StringComparison.OrdinalIgnoreCase));
        var topDirectors = CountPeople(watchedCreditRows, peopleById,
            x => x.CreditType.Equals("Director", StringComparison.OrdinalIgnoreCase) ||
                 (x.Job?.Contains("director", StringComparison.OrdinalIgnoreCase) ?? false));

        var watchedAwards = awards.Where(x => watchedMovieIds.Contains(x.MovieId)).ToList();
        var awardWins = watchedAwards.Count(x => x.IsWinner == true);
        var nominations = watchedAwards.Count(x => x.IsWinner == false);
        var oscarMovies = watchedAwards.Where(x => x.IsWinner == true &&
                ((x.AwardOrganization?.Contains("academy", StringComparison.OrdinalIgnoreCase) ?? false) ||
                 (x.AwardText?.Contains("oscar", StringComparison.OrdinalIgnoreCase) ?? false) ||
                 (x.AwardOrganization?.Contains("oscar", StringComparison.OrdinalIgnoreCase) ?? false)))
            .Select(x => x.MovieId).Distinct().Count();

        var allFiles = movieFiles.Select(x => x.Resolution ?? "")
            .Concat(episodeFiles.Select(x => x.Resolution ?? "")).ToList();
        var count720 = allFiles.Count(x => x.Contains("720", StringComparison.OrdinalIgnoreCase));
        var count4k = allFiles.Count(x => x.Contains("2160", StringComparison.OrdinalIgnoreCase) || x.Contains("4K", StringComparison.OrdinalIgnoreCase));
        var count1080 = allFiles.Count(x => x.Contains("1080", StringComparison.OrdinalIgnoreCase));
        var watchedSeconds = watchStates.Sum(x => Math.Max(0, x.TotalWatchedSeconds));
        var personalRatings = watchedMovies.Where(x => x.PersonalRating.HasValue).Select(x => x.PersonalRating!.Value).ToList();
        var topRated = watchedMovies.Where(x => x.PersonalRating.HasValue)
            .GroupBy(x => x.TitleLocalized ?? x.TitleOriginal, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { Title = g.Key, Rating = g.Max(x => x.PersonalRating!.Value) })
            .OrderByDescending(x => x.Rating).Take(8)
            .ToDictionary(x => x.Title, x => (int)Math.Round(x.Rating * 10));

        return new StatisticsSnapshot
        {
            TotalMovies = movies.Count,
            WatchedMovies = watchedMovieIds.Count,
            UnwatchedMovies = Math.Max(0, movies.Count - watchedMovieIds.Count),
            TotalSeries = series.Count,
            WatchedEpisodes = watchedEpisodeIds.Count,
            TotalEpisodes = episodes.Count,
            TotalWatchHours = (int)Math.Floor(watchedSeconds / 3600d),
            WatchSessions = watchedHistory.Count,
            CurrentStreakDays = streaks.Current,
            LongestStreakDays = streaks.Longest,
            AveragePersonalRating = Average(personalRatings),
            AverageImdb = Average(movies.Where(x => x.ImdbRating.HasValue).Select(x => x.ImdbRating!.Value).ToList()),
            AverageTmdb = Average(movies.Where(x => x.TmdbRating.HasValue).Select(x => x.TmdbRating!.Value).ToList()),
            AverageRottenTomatoes = Average(movies.Where(x => x.RottenTomatoesCriticScore.HasValue).Select(x => x.RottenTomatoesCriticScore!.Value).ToList()),
            AwardWins = awardWins,
            AwardNominations = nominations,
            OscarWinningMoviesWatched = oscarMovies,
            Files720p = count720,
            Files1080p = count1080,
            Files4k = count4k,
            PersianAudioTracks = audioTracks.Count(x => IsPersian(x.LanguageCode)),
            EnglishAudioTracks = audioTracks.Count(x => IsEnglish(x.LanguageCode)),
            DubbedAudioTracks = audioTracks.Count(x => x.IsDubbed),
            PersianSubtitles = subtitleTracks.Count(x => IsPersian(x.LanguageCode)),
            EnglishSubtitles = subtitleTracks.Count(x => IsEnglish(x.LanguageCode)),
            Genres = ToBars(genreCounts),
            ReleaseYears = ToBars(releaseYears),
            FavoriteDecades = ToBars(decades),
            MonthlyActivity = ToBars(monthly),
            AnnualActivity = ToBars(annual),
            TopPeople = ToBars(topPeople),
            TopActors = ToBars(topActors),
            TopDirectors = ToBars(topDirectors),
            TopRatedMovies = ToBars(topRated),
            GeneratedUtc = DateTime.UtcNow
        };
    }

    private static (int Current, int Longest) CalculateStreaks(IReadOnlyList<DateTime> dates)
    {
        if (dates.Count == 0) return (0, 0);
        var longest = 1;
        var currentRun = 1;
        for (var i = 1; i < dates.Count; i++)
        {
            if ((dates[i] - dates[i - 1]).Days == 1) currentRun++;
            else currentRun = 1;
            longest = Math.Max(longest, currentRun);
        }
        var today = DateTime.Today;
        var current = dates[^1] >= today.AddDays(-1) ? 1 : 0;
        if (current == 1)
        {
            current = 1;
            for (var i = dates.Count - 1; i > 0 && (dates[i] - dates[i - 1]).Days == 1; i--) current++;
        }
        return (current, longest);
    }

    private static Dictionary<string, int> CountPeople(
        IEnumerable<MovieCredit> credits,
        IReadOnlyDictionary<int, string> names,
        Func<MovieCredit, bool> predicate)
    {
        return credits.Where(predicate).GroupBy(x => x.PersonId)
            .Select(g => new { Name = names.GetValueOrDefault(g.Key, "Unknown"), Count = g.Select(x => x.MovieId).Distinct().Count() })
            .Where(x => !string.IsNullOrWhiteSpace(x.Name))
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { Name = g.Key, Count = g.Sum(x => x.Count) })
            .OrderByDescending(x => x.Count).Take(8)
            .ToDictionary(x => x.Name, x => x.Count, StringComparer.OrdinalIgnoreCase);
    }

    private static double Average(IReadOnlyCollection<double> values) =>
        values.Count == 0 ? 0 : Math.Round(values.Average(), 1);

    private static bool IsPersian(string? code) =>
        code?.StartsWith("fa", StringComparison.OrdinalIgnoreCase) == true ||
        code?.StartsWith("per", StringComparison.OrdinalIgnoreCase) == true;
    private static bool IsEnglish(string? code) =>
        code?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true ||
        code?.StartsWith("eng", StringComparison.OrdinalIgnoreCase) == true;

    private static IReadOnlyList<string> ParseGenres(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];
            return document.RootElement.EnumerateArray()
                .Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() :
                    x.ValueKind == JsonValueKind.Object && x.TryGetProperty("name", out var name) ? name.GetString() : null)
                .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (JsonException) { return []; }
    }

    private static IReadOnlyList<StatisticBar> ToBars<TKey>(Dictionary<TKey, int> data) where TKey : notnull
    {
        var max = Math.Max(1, data.Values.DefaultIfEmpty(1).Max());
        return data.OrderByDescending(x => x.Value).Select(x => new StatisticBar
        {
            Label = x.Key.ToString() ?? "",
            Value = x.Value,
            Width = Math.Max(2, x.Value * 100.0 / max)
        }).ToList();
    }
}
