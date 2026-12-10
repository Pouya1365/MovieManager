using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Services;

public sealed class ExternalRatingHistoryService
{
    public async Task<IReadOnlyList<ExternalRatingHistoryRow>> GetMovieHistoryAsync(
        int movieId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.ExternalRatingSnapshots.AsNoTracking()
            .Where(x => x.MovieId == movieId)
            .OrderByDescending(x => x.CapturedUtc)
            .Select(x => new ExternalRatingHistoryRow
            {
                Provider = x.Provider,
                ScoreType = x.ScoreType,
                Score = x.Score,
                ScaleMaximum = x.ScaleMaximum,
                SourceUrl = x.SourceUrl,
                CapturedUtc = x.CapturedUtc
            })
            .ToListAsync(ct);
    }
}
