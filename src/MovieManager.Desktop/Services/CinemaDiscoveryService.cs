using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Movies.Models;
using MovieManager.Modules.Movies.Services;

namespace MovieManager.Desktop.Services;

public sealed class CinemaDiscoveryService
{
    public async Task<IReadOnlyList<CinemaDiscoveryCard>> EnrichAsync(
        IEnumerable<CinemaSemanticResult> matches, CancellationToken ct = default)
    {
        var ids = matches.Select(x => x.MovieId).Distinct().ToArray();
        if (ids.Length == 0) return [];
        await using var db = DatabaseBootstrapper.CreateContext();
        var movies = await db.Movies.AsNoTracking().Where(x => ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        return matches.Where(x => movies.ContainsKey(x.MovieId)).Select(x =>
        {
            var movie = movies[x.MovieId];
            return new CinemaDiscoveryCard
            {
                MovieId = x.MovieId,
                Title = !string.IsNullOrWhiteSpace(movie.TitleLocalized) ? movie.TitleLocalized! : movie.TitleOriginal,
                Year = movie.ReleaseYear,
                RuntimeMinutes = movie.RuntimeMinutes,
                Genres = x.Genres,
                PosterPath = movie.PosterPath,
                Overview = movie.OverviewLocalized ?? movie.OverviewOriginal,
                Rating = movie.ImdbRating ?? movie.TmdbRating,
                MatchScore = x.MatchScore,
                MatchReason = x.MatchReason
            };
        }).ToList();
    }

    public async Task<IReadOnlyList<CinemaDiscoveryCard>> GetPersonalizedAsync(
        int profileId, int take = 40, CancellationToken ct = default)
    {
        var ranked = await new MovieRecommendationService().GetRecommendationsAsync(profileId, take, ct);
        var ids = ranked.Select(x => x.MovieId).ToArray();
        if (ids.Length == 0) return [];
        await using var db = DatabaseBootstrapper.CreateContext();
        var movies = await db.Movies.AsNoTracking().Where(x => ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        return ranked.Where(x => movies.ContainsKey(x.MovieId)).Select(x =>
        {
            var movie = movies[x.MovieId];
            return new CinemaDiscoveryCard
            {
                MovieId = x.MovieId,
                Title = x.Title,
                Year = x.Year,
                RuntimeMinutes = movie.RuntimeMinutes,
                Genres = x.Genres,
                PosterPath = x.PosterPath,
                Overview = movie.OverviewLocalized ?? movie.OverviewOriginal,
                Rating = x.Rating,
                MatchScore = x.Score,
                MatchReason = x.Reasons
            };
        }).ToList();
    }
}
