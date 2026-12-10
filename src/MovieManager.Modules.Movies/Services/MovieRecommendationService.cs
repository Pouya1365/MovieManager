using System.IO;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Movies.Models;

namespace MovieManager.Modules.Movies.Services;

public sealed class MovieRecommendationService
{
    public async Task<IReadOnlyList<UserProfile>> GetProfilesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.UserProfiles.AsNoTracking()
            .OrderBy(x => x.DisplayName).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<MovieRecommendationItem>> GetRecommendationsAsync(
        int profileId, int take = 40, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();

        var movies = await db.Movies.AsNoTracking().ToListAsync(ct);
        if (movies.Count == 0) return [];

        // A movie's chosen poster and its downloaded gallery files are stored independently.
        // Use an existing local file first, so cards are not blank when Movie.PosterPath is stale.
        var movieIds = movies.Select(x => x.Id).ToArray();
        var posterAssets = await db.PosterAssets.AsNoTracking()
            .Where(x => x.CatalogType == "Movie" && x.AssetType == "Poster" &&
                        movieIds.Contains(x.CatalogItemId))
            .Select(x => new { x.CatalogItemId, x.LocalPath, x.SourceUrl,
                               x.LanguageCode, x.DownloadedUtc, x.Id })
            .ToListAsync(ct);
        var usablePosters = new Dictionary<int, string>();
        foreach (var movie in movies)
        {
            var assets = posterAssets.Where(x => x.CatalogItemId == movie.Id)
                .OrderByDescending(x => string.Equals(x.LanguageCode, "fa", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(x => x.DownloadedUtc).ThenByDescending(x => x.Id).ToList();
            // Match the library's preference for a saved Persian poster, but never use a missing file.
            var persianFile = assets.Where(x => string.Equals(x.LanguageCode, "fa", StringComparison.OrdinalIgnoreCase))
                .Select(x => GetExistingLocalImage(x.LocalPath)).FirstOrDefault(x => x is not null);
            var originalFile = GetExistingLocalImage(movie.PosterPath);
            var galleryFile = assets.Select(x => GetExistingLocalImage(x.LocalPath))
                .FirstOrDefault(x => x is not null);
            var remote = ResolveRemotePoster(movie.PosterPath) ??
                assets.Select(x => ResolveRemotePoster(x.SourceUrl)).FirstOrDefault(x => x is not null);
            var chosen = persianFile ?? originalFile ?? galleryFile ?? remote;
            if (!string.IsNullOrWhiteSpace(chosen)) usablePosters[movie.Id] = chosen;
        }

        var watchedIds = await db.ProfileCatalogWatchStates.AsNoTracking()
            .Where(x => x.ProfileId == profileId && x.CatalogType == "Movie" && x.IsWatched)
            .Select(x => x.CatalogItemId).Distinct().ToListAsync(ct);
        var watchedSet = watchedIds.ToHashSet();
        var feedbackRows = await db.RecommendationFeedback.AsNoTracking()
            .Where(x => x.ProfileId == profileId && x.CatalogType == "Movie")
            .ToListAsync(ct);
        var feedbackByMovie = feedbackRows.ToDictionary(x => x.CatalogItemId, x => x.FeedbackType);

        var history = await db.WatchHistory.AsNoTracking()
            .Where(x => x.ProfileId == profileId)
            .ToListAsync(ct);

        // Watch-history ratings are profile-scoped; do not mix another profile's taste.
        var profileFavorites = await db.ProfileFavorites.AsNoTracking()
            .Where(x => x.ProfileId == profileId).ToListAsync(ct);
        var dislikedMovieIds = history.Where(x => x.Rating.HasValue && x.Rating.Value <= 4)
            .Select(x => x.MovieId).Distinct().ToHashSet();
        var dislikedMovies = movies.Where(x => dislikedMovieIds.Contains(x.Id)).ToList();
        var avoidedGenreWeights = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var movie in dislikedMovies)
            foreach (var genre in ParseGenres(movie.GenresJson))
                avoidedGenreWeights[genre] = avoidedGenreWeights.GetValueOrDefault(genre) + 1;

        var likedMovieIds = history.Where(x => x.Rating.HasValue && x.Rating.Value >= 7)
            .Select(x => x.MovieId)
            .Concat(profileFavorites.Where(x => x.FavoriteType == "Movie" && x.TargetId.HasValue)
                .Select(x => x.TargetId!.Value))
            .ToHashSet();
        var favoriteGenres = profileFavorites.Where(x => x.FavoriteType == "Genre")
            .Select(x => x.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var favoritePeople = profileFavorites.Where(x => x.FavoriteType is "Actor" or "Director").ToList();

        var likedMovies = movies.Where(x => likedMovieIds.Contains(x.Id)).ToList();
        var genreWeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var movie in likedMovies)
        {
            foreach (var genre in ParseGenres(movie.GenresJson))
                genreWeights[genre] = genreWeights.GetValueOrDefault(genre) + 1.0;
        }

        var likedCredits = await db.MovieCredits.AsNoTracking()
            .Where(x => likedMovieIds.Contains(x.MovieId))
            .Select(x => new { x.MovieId, x.PersonId, x.CreditType, x.Job })
            .ToListAsync(ct);

        var peopleWeights = likedCredits
            .GroupBy(x => x.PersonId)
            .ToDictionary(g => g.Key, g => g.Count() * (g.Any(x =>
                x.CreditType.Equals("Director", StringComparison.OrdinalIgnoreCase) ||
                (x.Job?.Contains("director", StringComparison.OrdinalIgnoreCase) ?? false)) ? 2.0 : 1.0));

        var allCredits = await db.MovieCredits.AsNoTracking()
            .Where(x => x.CreditType == "Cast" || x.CreditType == "Director" || x.Job == "Director")
            .Select(x => new { x.MovieId, x.PersonId, x.CreditType, x.Job, PersonName = x.Person == null ? "" :
                (x.Person.NameLocalized ?? x.Person.Name) })
            .ToListAsync(ct);

        var result = new List<MovieRecommendationItem>();
        foreach (var candidate in movies)
        {
            if (watchedSet.Contains(candidate.Id)) continue;
            var feedbackType = feedbackByMovie.GetValueOrDefault(candidate.Id);
            if (string.Equals(feedbackType, "NotInterested", StringComparison.OrdinalIgnoreCase)) continue;

            var reasons = new List<string>();
            var score = 0.0;
            var manualMovieMatch = profileFavorites.Any(x => x.FavoriteType == "Movie" &&
                (x.TargetId == candidate.Id ||
                 string.Equals(x.Value, candidate.TitleOriginal, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(x.Value, candidate.TitleLocalized, StringComparison.OrdinalIgnoreCase)));
            if (manualMovieMatch)
            {
                score += 20;
                reasons.Add("فیلم منتخب شما");
            }

            var candidateGenres = ParseGenres(candidate.GenresJson);
            var avoidedGenres = candidateGenres.Where(x => avoidedGenreWeights.GetValueOrDefault(x) >= 2).ToList();
            if (avoidedGenres.Count > 0)
            {
                score -= Math.Min(24, avoidedGenres.Sum(x => avoidedGenreWeights[x] * 4));
                reasons.Add("ژانرهای کمتر پسندیده: " + string.Join(", ", avoidedGenres.Take(3)));
            }
            var matchedGenres = candidateGenres.Where(x => genreWeights.ContainsKey(x) || favoriteGenres.Contains(x)).ToList();
            if (matchedGenres.Count > 0)
            {
                var learnedScore = matchedGenres.Sum(x => genreWeights.GetValueOrDefault(x) * 12);
                var manualScore = matchedGenres.Count(x => favoriteGenres.Contains(x)) * 14;
                score += Math.Min(45, learnedScore + manualScore);
                reasons.Add("ژانرهای مورد علاقه: " + string.Join(", ", matchedGenres.Take(3)));
            }

            var candidatePeople = allCredits.Where(x => x.MovieId == candidate.Id).ToList();
            var manualPeople = candidatePeople.Where(person => favoritePeople.Any(favorite =>
                (favorite.TargetId.HasValue && favorite.TargetId.Value == person.PersonId) ||
                string.Equals(favorite.Value, person.PersonName, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (manualPeople.Count > 0)
            {
                score += Math.Min(35, manualPeople.Count * 18);
                reasons.Add("بازیگران و عوامل مورد علاقه: " + string.Join(", ", manualPeople.Select(x => x.PersonName)
                    .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().Take(2)));
            }
            var matchedPeople = candidatePeople
                .Where(x => peopleWeights.ContainsKey(x.PersonId))
                .OrderByDescending(x => peopleWeights[x.PersonId])
                .ToList();
            if (matchedPeople.Count > 0)
            {
                var directorMatch = matchedPeople.Any(x =>
                    x.CreditType.Equals("Director", StringComparison.OrdinalIgnoreCase) ||
                    (x.Job?.Contains("director", StringComparison.OrdinalIgnoreCase) ?? false));
                score += Math.Min(30, matchedPeople.Sum(x => peopleWeights[x.PersonId]) * 5);
                reasons.Add((directorMatch ? "کارگردان و عوامل آشنا: " : "بازیگران و عوامل آشنا: ") +
                    string.Join(", ", matchedPeople.Select(x => x.PersonName)
                        .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().Take(2)));
            }

            if (string.Equals(feedbackType, "Like", StringComparison.OrdinalIgnoreCase))
            {
                score += 18;
                reasons.Add("قبلاً این پیشنهاد را پسندیده‌اید");
            }
            else if (string.Equals(feedbackType, "Dislike", StringComparison.OrdinalIgnoreCase))
            {
                score -= 25;
                reasons.Add("امتیاز کمتر به دلیل بازخورد پیشین");
            }

            var providerRating = Math.Max(candidate.ImdbRating ?? 0, candidate.TmdbRating ?? 0);
            if (providerRating >= 8.0) { score += 15; reasons.Add("امتیاز بسیار خوب"); }
            else if (providerRating >= 7.0) { score += 10; reasons.Add("امتیاز خوب"); }
            else if (providerRating >= 6.0) score += 5;

            if (candidate.ReleaseYear >= DateTime.UtcNow.Year - 5) score += 5;
            if (usablePosters.ContainsKey(candidate.Id)) score += 3;

            score = Math.Clamp(score, 0, 99);
            if (reasons.Count == 0) reasons.Add("پیشنهاد بر اساس امتیاز و محبوبیت");
            result.Add(new MovieRecommendationItem
            {
                MovieId = candidate.Id,
                Title = !string.IsNullOrWhiteSpace(candidate.TitleLocalized)
                    ? candidate.TitleLocalized! : candidate.TitleOriginal,
                Year = candidate.ReleaseYear,
                PosterPath = usablePosters.GetValueOrDefault(candidate.Id),
                Score = Math.Round(score, 0),
                Reasons = string.Join(" • ", reasons),
                Genres = string.Join(", ", candidateGenres),
                Rating = candidate.ImdbRating ?? candidate.TmdbRating,
                FeedbackType = feedbackType
            });
        }

        return result.OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Rating ?? 0)
            .Take(Math.Clamp(take, 1, 100)).ToList();
    }

    private static string? GetExistingLocalImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            if (Uri.TryCreate(path, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)) return null;
            var candidate = path;
            if (!Path.IsPathRooted(candidate))
            {
                var dataPath = Path.Combine(DatabaseBootstrapper.DataDirectory, candidate.TrimStart('/', '\\'));
                if (File.Exists(dataPath)) return Path.GetFullPath(dataPath);
                var installPath = Path.Combine(AppContext.BaseDirectory, candidate.TrimStart('/', '\\'));
                if (File.Exists(installPath)) return Path.GetFullPath(installPath);
            }
            return File.Exists(candidate) ? Path.GetFullPath(candidate) : null;
        }
        catch { return null; }
    }

    private static string? ResolveRemotePoster(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var value = path.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            return uri.AbsoluteUri;
        // TMDB stores poster paths in the form /abc.jpg. That is not a Windows image path.
        if (value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal) &&
            !value.Contains('\\') &&
            (value.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
             value.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
             value.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)))
            return "https://image.tmdb.org/t/p/w500" + value;
        return null;
    }

    public async Task<IReadOnlyList<CinemaRecommendationCandidate>> GetSeriesRecommendationsAsync(
        int profileId, int take = 30, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var series = await db.TvSeries.AsNoTracking().ToListAsync(ct);
        if (series.Count == 0) return [];

        var ratings = await db.WatchHistory.AsNoTracking()
            .Where(x => x.ProfileId == profileId && x.Rating.HasValue)
            .Select(x => new { x.MovieId, Rating = x.Rating!.Value }).ToListAsync(ct);
        var likedIds = ratings.Where(x => x.Rating >= 7).Select(x => x.MovieId).Distinct().ToList();
        List<Movie> likedMovies = likedIds.Count == 0 ? [] : await db.Movies.AsNoTracking()
            .Where(x => likedIds.Contains(x.Id)).ToListAsync(ct);
        var genreWeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var movie in likedMovies)
            foreach (var genre in ParseGenres(movie.GenresJson))
                genreWeights[genre] = genreWeights.GetValueOrDefault(genre) + 1;
        var favorites = await db.ProfileFavorites.AsNoTracking().Where(x => x.ProfileId == profileId).ToListAsync(ct);
        var favoriteGenres = favorites.Where(x => x.FavoriteType == "Genre")
            .Select(x => x.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var feedback = await db.RecommendationFeedback.AsNoTracking()
            .Where(x => x.ProfileId == profileId && x.CatalogType == "Series").ToListAsync(ct);
        var feedbackBySeries = feedback.ToDictionary(x => x.CatalogItemId, x => x.FeedbackType);

        var episodes = await (from episode in db.Episodes.AsNoTracking()
            join season in db.Seasons.AsNoTracking() on episode.SeasonId equals season.Id
            select new { episode.Id, episode.EpisodeNumber, episode.Name, episode.AirDate,
                season.SeasonNumber, SeriesId = season.TvSeriesId })
            .OrderBy(x => x.SeriesId).ThenBy(x => x.SeasonNumber).ThenBy(x => x.EpisodeNumber)
            .ToListAsync(ct);
        var episodeIds = episodes.Select(x => x.Id).ToList();
        var watchedIds = await db.ProfileCatalogWatchStates.AsNoTracking()
            .Where(x => x.ProfileId == profileId && x.CatalogType == "Episode" &&
                x.IsWatched && episodeIds.Contains(x.CatalogItemId))
            .Select(x => x.CatalogItemId).ToListAsync(ct);
        var watched = watchedIds.ToHashSet();
        var result = new List<CinemaRecommendationCandidate>();
        foreach (var show in series)
        {
            var feedbackType = feedbackBySeries.GetValueOrDefault(show.Id);
            if (string.Equals(feedbackType, "NotInterested", StringComparison.OrdinalIgnoreCase)) continue;
            var nextEpisode = episodes.FirstOrDefault(x => x.SeriesId == show.Id && !watched.Contains(x.Id));
            if (nextEpisode is null) continue;
            var genres = ParseGenres(show.GenresJson);
            var matches = genres.Where(x => genreWeights.ContainsKey(x) || favoriteGenres.Contains(x)).ToList();
            var score = matches.Sum(x => genreWeights.GetValueOrDefault(x) * 13 +
                (favoriteGenres.Contains(x) ? 14 : 0));
            score = Math.Min(90, score);
            var reasons = new List<string>();
            if (matches.Count > 0) reasons.Add("ژانرهای مورد علاقه: " + string.Join(", ", matches.Take(3)));
            if (nextEpisode.AirDate.HasValue && nextEpisode.AirDate.Value.Date >= DateTime.Today)
                reasons.Add("Upcoming episode available");
            if (string.Equals(feedbackType, "Like", StringComparison.OrdinalIgnoreCase))
            { score += 12; reasons.Add("قبلاً این پیشنهاد را پسندیده‌اید"); }
            else if (string.Equals(feedbackType, "Dislike", StringComparison.OrdinalIgnoreCase))
            { score -= 20; reasons.Add("امتیاز کمتر به دلیل بازخورد پیشین"); }
            if (reasons.Count == 0) reasons.Add("Unwatched series from your local library");
            result.Add(new CinemaRecommendationCandidate
            {
                CatalogType = "Series", CatalogItemId = show.Id,
                QueueItemId = nextEpisode.Id, QueueIsEpisode = true,
                Title = $"{show.TitleLocalized ?? show.TitleOriginal} · S{nextEpisode.SeasonNumber:00}E{nextEpisode.EpisodeNumber:00}" +
                    (string.IsNullOrWhiteSpace(nextEpisode.Name) ? "" : $" · {nextEpisode.Name}"),
                Year = show.ReleaseYear, Score = Math.Clamp(Math.Round(score, 0), 0, 99),
                Reasons = string.Join(" • ", reasons), Genres = string.Join(", ", genres),
                FeedbackType = feedbackType
            });
        }
        return result.OrderByDescending(x => x.Score).ThenBy(x => x.Title)
            .Take(Math.Clamp(take, 1, 100)).ToList();
    }

    public async Task<MovieTasteProfile> GetTasteProfileAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var history = await db.WatchHistory.AsNoTracking()
            .Where(x => x.ProfileId == profileId && x.Rating.HasValue)
            .Select(x => new { x.MovieId, Rating = x.Rating!.Value })
            .ToListAsync(ct);
        var favorites = await db.ProfileFavorites.AsNoTracking()
            .Where(x => x.ProfileId == profileId).ToListAsync(ct);
        var likedIds = history.Where(x => x.Rating >= 7).Select(x => x.MovieId)
            .Concat(favorites.Where(x => x.FavoriteType == "Movie" && x.TargetId.HasValue)
                .Select(x => x.TargetId!.Value)).Distinct().ToList();
        var dislikedIds = history.Where(x => x.Rating <= 4).Select(x => x.MovieId).Distinct().ToList();
        var relevantIds = likedIds.Concat(dislikedIds).Distinct().ToList();
        var genreRows = relevantIds.Count == 0
            ? new List<MovieGenreRow>()
            : (await db.Movies.AsNoTracking().Where(x => relevantIds.Contains(x.Id))
                .ToListAsync(ct)).Select(x => new MovieGenreRow(x.Id, x.GenresJson)).ToList();

        var likedSet = likedIds.ToHashSet();
        var likedGenres = genreRows.Where(x => likedSet.Contains(x.Id))
            .SelectMany(x => ParseGenres(x.GenresJson))
            .GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { Name = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count).ThenBy(x => x.Name)
            .Take(5).Select(x => x.Name).ToList();
        var dislikedSet = dislikedIds.ToHashSet();
        var avoidedGenres = genreRows.Where(x => dislikedSet.Contains(x.Id))
            .SelectMany(x => ParseGenres(x.GenresJson))
            .GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { Name = g.Key, Count = g.Count() })
            .Where(x => x.Count >= 2)
            .OrderByDescending(x => x.Count).ThenBy(x => x.Name)
            .Take(3).Select(x => x.Name).ToList();
        var people = favorites.Where(x => x.FavoriteType is "Actor" or "Director")
            .Select(x => x.Value).Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();

        return new MovieTasteProfile
        {
            RatedMovieCount = history.Select(x => x.MovieId).Distinct().Count(),
            FavoriteMovieCount = favorites.Count(x => x.FavoriteType == "Movie"),
            TopGenres = likedGenres,
            FavoritePeople = people,
            AvoidedGenres = avoidedGenres
        };
    }

    public async Task SaveRecommendationFeedbackAsync(
        int profileId, string catalogType, int catalogItemId, string feedbackType,
        CancellationToken ct = default)
    {
        if (catalogType is not ("Movie" or "Series"))
            throw new ArgumentException("Unsupported recommendation catalog type.", nameof(catalogType));
        if (feedbackType is not ("Like" or "Dislike" or "NotInterested"))
            throw new ArgumentOutOfRangeException(nameof(feedbackType));

        await using var db = DatabaseBootstrapper.CreateContext();
        var profileExists = await db.UserProfiles.AnyAsync(x => x.Id == profileId, ct);
        var itemExists = catalogType == "Movie"
            ? await db.Movies.AnyAsync(x => x.Id == catalogItemId, ct)
            : await db.TvSeries.AnyAsync(x => x.Id == catalogItemId, ct);
        if (!profileExists || !itemExists)
            throw new InvalidOperationException("The selected profile or movie no longer exists.");

        var row = await db.RecommendationFeedback.SingleOrDefaultAsync(x =>
            x.ProfileId == profileId && x.CatalogType == catalogType &&
            x.CatalogItemId == catalogItemId, ct);
        var now = DateTime.UtcNow;
        if (row is null)
        {
            row = new RecommendationFeedback
            {
                ProfileId = profileId,
                CatalogType = catalogType,
                CatalogItemId = catalogItemId,
                FeedbackType = feedbackType,
                CreatedUtc = now,
                UpdatedUtc = now
            };
            db.RecommendationFeedback.Add(row);
        }
        else
        {
            row.FeedbackType = feedbackType;
            row.UpdatedUtc = now;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveRecommendationFeedbackAsync(
        int profileId, string catalogType, int catalogItemId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var row = await db.RecommendationFeedback.SingleOrDefaultAsync(x =>
            x.ProfileId == profileId && x.CatalogType == catalogType &&
            x.CatalogItemId == catalogItemId, ct);
        if (row is null) return;
        db.RecommendationFeedback.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<WatchlistEntry>> GetWatchlistAsync(
        int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();

        var states = await db.ProfileCatalogWatchStates.AsNoTracking()
            .Where(x => x.ProfileId == profileId && !x.IsWatched &&
                        (x.Status == "PlanToWatch" || x.Status == "Watching"))
            .OrderByDescending(x => x.Priority)
            .ThenByDescending(x => x.LastPlayedUtc)
            .ToListAsync(ct);

        if (states.Count == 0) return [];

        var movieIds = states.Where(x => x.CatalogType == "Movie")
            .Select(x => x.CatalogItemId).Distinct().ToList();
        var episodeIds = states.Where(x => x.CatalogType == "Episode")
            .Select(x => x.CatalogItemId).Distinct().ToList();

        var movies = await db.Movies.AsNoTracking().Where(x => movieIds.Contains(x.Id))
            .Select(x => new { x.Id, x.TitleOriginal, x.TitleLocalized, x.ReleaseYear, x.PosterPath })
            .ToDictionaryAsync(x => x.Id, ct);

        var episodes = await db.Episodes.AsNoTracking().Where(x => episodeIds.Contains(x.Id))
            .Select(x => new
            {
                x.Id, x.Name, x.EpisodeNumber, x.Season!.SeasonNumber,
                SeriesTitle = x.Season.TvSeries!.TitleLocalized ?? x.Season.TvSeries.TitleOriginal,
                Year = x.AirDate.HasValue ? x.AirDate.Value.Year : (int?)null,
                PosterPath = x.Season.TvSeries.PosterPath
            }).ToDictionaryAsync(x => x.Id, ct);

        var result = new List<WatchlistEntry>(states.Count);
        foreach (var state in states)
        {
            if (state.CatalogType == "Movie" && movies.TryGetValue(state.CatalogItemId, out var movie))
            {
                result.Add(new WatchlistEntry("Movie", movie.Id,
                    movie.TitleLocalized ?? movie.TitleOriginal, movie.ReleaseYear,
                    movie.PosterPath, state.Status, state.Priority, state.LastPlayedUtc));
            }
            else if (state.CatalogType == "Episode" && episodes.TryGetValue(state.CatalogItemId, out var episode))
            {
                var title = string.IsNullOrWhiteSpace(episode.Name)
                    ? $"{episode.SeriesTitle} · S{episode.SeasonNumber:00}E{episode.EpisodeNumber:00}"
                    : $"{episode.SeriesTitle} · S{episode.SeasonNumber:00}E{episode.EpisodeNumber:00} · {episode.Name}";
                result.Add(new WatchlistEntry("Episode", episode.Id, title, episode.Year,
                    episode.PosterPath, state.Status, state.Priority, state.LastPlayedUtc));
            }
        }

        return result;
    }

    public async Task SetWatchlistPriorityAsync(
        int profileId, string catalogType, int catalogItemId, int priority,
        CancellationToken ct = default)
    {
        if (priority is not (0 or 1 or 3 or 5))
            throw new ArgumentOutOfRangeException(nameof(priority), "Priority must be Normal (0), Low (1), Medium (3), or High (5).");

        await using var db = DatabaseBootstrapper.CreateContext();
        var state = await db.ProfileCatalogWatchStates.SingleOrDefaultAsync(x =>
            x.ProfileId == profileId && x.CatalogType == catalogType &&
            x.CatalogItemId == catalogItemId && !x.IsWatched, ct);

        if (state is null)
            throw new InvalidOperationException("The item is no longer in this profile's watchlist.");

        state.Priority = priority;
        state.LastPlayedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveFromWatchlistAsync(
        int profileId, string catalogType, int catalogItemId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var state = await db.ProfileCatalogWatchStates.SingleOrDefaultAsync(x =>
            x.ProfileId == profileId && x.CatalogType == catalogType &&
            x.CatalogItemId == catalogItemId && !x.IsWatched, ct);

        if (state is null) return;

        db.ProfileCatalogWatchStates.Remove(state);
        await db.SaveChangesAsync(ct);
    }

    private sealed record MovieGenreRow(int Id, string? GenresJson);

    private static IReadOnlyList<string> ParseGenres(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Array)
                return document.RootElement.EnumerateArray()
                    .Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() :
                        x.ValueKind == JsonValueKind.Object && x.TryGetProperty("name", out var name)
                            ? name.GetString() : null)
                    .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (JsonException) { }
        return [];
    }
}
