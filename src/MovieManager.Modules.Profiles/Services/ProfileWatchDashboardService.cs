using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Sync;
using MovieManager.Modules.Profiles.Models;

namespace MovieManager.Modules.Profiles.Services;

public sealed class ProfileWatchDashboardService
{
    public async Task<(WatchDashboardSummary Summary, IReadOnlyList<WatchDashboardRow> ContinueWatching,
        IReadOnlyList<WatchDashboardRow> History, IReadOnlyList<SeriesProgressRow> SeriesProgress)> GetDashboardAsync(int profileId,
        CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var states = await db.ProfileCatalogWatchStates.AsNoTracking()
            .Where(x => x.ProfileId == profileId)
            .OrderByDescending(x => x.LastPlayedUtc)
            .ToListAsync(ct);

        var movies = await db.Movies.AsNoTracking()
            .Select(x => new { x.Id, Title = x.TitleLocalized ?? x.TitleOriginal })
            .ToDictionaryAsync(x => x.Id, x => x.Title, ct);
        var episodes = await db.Episodes.AsNoTracking()
            .Select(x => new
            {
                x.Id, x.EpisodeNumber, x.Name,
                SeriesId = x.Season!.TvSeriesId,
                SeasonNumber = x.Season!.SeasonNumber,
                SeriesTitle = x.Season!.TvSeries!.TitleLocalized ?? x.Season!.TvSeries!.TitleOriginal
            })
            .ToDictionaryAsync(x => x.Id, ct);

        var rows = new List<WatchDashboardRow>();
        foreach (var state in states)
        {
            string title;
            string detail;
            if (state.CatalogType == "Movie")
            {
                if (!movies.TryGetValue(state.CatalogItemId, out var movieTitle)) continue;
                title = movieTitle;
                detail = "Movie";
            }
            else if (state.CatalogType == "Episode")
            {
                if (!episodes.TryGetValue(state.CatalogItemId, out var ep)) continue;
                title = ep.Name ?? $"Episode {ep.EpisodeNumber}";
                detail = $"{ep.SeriesTitle} · S{ep.SeasonNumber:00}E{ep.EpisodeNumber:00}";
            }
            else continue;

            rows.Add(new WatchDashboardRow(state.CatalogType, state.CatalogItemId,
                title, detail, state.IsWatched, state.PositionSeconds, state.DurationSeconds,
                state.LastPlayedUtc, state.WatchedAtUtc));
        }

        var continueRows = rows.Where(x => !x.IsWatched && x.PositionSeconds > 30 &&
                (x.DurationSeconds <= 0 || x.PositionSeconds < x.DurationSeconds - 30))
            .OrderByDescending(x => x.LastPlayedUtc).ToList();

        var historyCount = await db.ProfileWatchHistory.AsNoTracking()
            .CountAsync(x => x.ProfileId == profileId, ct);
        var historyEvents = await db.ProfileWatchHistory.AsNoTracking()
            .Where(x => x.ProfileId == profileId)
            .OrderByDescending(x => x.WatchedAtUtc)
            .Take(500)
            .ToListAsync(ct);
        var historyRows = new List<WatchDashboardRow>();
        foreach (var item in historyEvents)
        {
            var state = rows.FirstOrDefault(x =>
                x.CatalogType == item.CatalogType && x.CatalogItemId == item.CatalogItemId);
            if (state is not null)
                historyRows.Add(state with
                {
                    IsWatched = true,
                    PositionSeconds = item.DurationSeconds ?? state.DurationSeconds,
                    WatchedAtUtc = item.WatchedAtUtc,
                    LastPlayedUtc = item.WatchedAtUtc
                });
        }

        var series = await db.TvSeries.AsNoTracking()
            .Select(x => new { x.Id, Title = x.TitleLocalized ?? x.TitleOriginal })
            .OrderBy(x => x.Title).ToListAsync(ct);
        var watchedEpisodeIds = states.Where(x => x.CatalogType == "Episode" && x.IsWatched)
            .Select(x => x.CatalogItemId).ToHashSet();
        var seriesProgress = series.Select(x =>
        {
            var seriesEpisodes = episodes.Values.Where(e => e.SeriesId == x.Id).ToList();
            return new SeriesProgressRow(x.Id, x.Title,
                seriesEpisodes.Count(e => watchedEpisodeIds.Contains(e.Id)),
                seriesEpisodes.Count);
        }).Where(x => x.TotalEpisodes > 0).ToList();

        var movieCount = states.Count(x => x.CatalogType == "Movie" && x.IsWatched);
        var episodeCount = states.Count(x => x.CatalogType == "Episode" && x.IsWatched);
        var hours = states.Sum(x => Math.Max(0, x.TotalWatchedSeconds)) / 3600d;
        var seriesInProgress = seriesProgress.Count(x => x.WatchedEpisodes > 0 &&
            x.WatchedEpisodes < x.TotalEpisodes);
        var summary = new WatchDashboardSummary(movieCount, episodeCount,
            continueRows.Count, seriesInProgress, historyCount, hours);
        return (summary, continueRows, historyRows, seriesProgress);
    }

    public async Task SetWatchedAsync(int profileId, string catalogType, int itemId,
        bool watched, CancellationToken ct = default)
    {
        if (catalogType is not ("Movie" or "Episode"))
            throw new ArgumentOutOfRangeException(nameof(catalogType));
        await using var db = DatabaseBootstrapper.CreateContext();
        var exists = catalogType == "Movie"
            ? await db.Movies.AnyAsync(x => x.Id == itemId, ct)
            : await db.Episodes.AnyAsync(x => x.Id == itemId, ct);
        if (!exists) throw new KeyNotFoundException("Catalog item was not found.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var state = await db.ProfileCatalogWatchStates.FirstOrDefaultAsync(x =>
            x.ProfileId == profileId && x.CatalogType == catalogType && x.CatalogItemId == itemId, ct);
        if (state is null)
        {
            state = new MovieManager.Core.Entities.ProfileCatalogWatchState
            {
                ProfileId = profileId, CatalogType = catalogType, CatalogItemId = itemId
            };
            db.ProfileCatalogWatchStates.Add(state);
        }
        var wasWatched = state.IsWatched;
        state.IsWatched = watched;
        state.Status = watched ? "Watched" : "PlanToWatch";
        state.WatchedAtUtc = watched ? DateTime.UtcNow : null;
        if (!watched) state.PositionSeconds = 0;
        if (watched && !wasWatched)
            db.ProfileWatchHistory.Add(new MovieManager.Core.Entities.ProfileWatchHistory
            {
                ProfileId = profileId, CatalogType = catalogType,
                CatalogItemId = itemId, WatchedAtUtc = DateTime.UtcNow,
                DurationSeconds = state.DurationSeconds > 0 ? state.DurationSeconds : null
            });
        await db.SaveChangesAsync(ct);
        var payload = await SyncDomainJournal.SnapshotAsync(db, state, ct);
        await SyncDomainJournal.RecordAsync(db, "ProfileCatalogWatchState",
            SyncDomainJournal.WatchStateKey(payload), "Upsert", payload, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task SetStatusAsync(int profileId, string catalogType, int itemId,
        string status, CancellationToken ct = default)
    {
        string[] allowed = catalogType switch
        {
            "Movie" => ["PlanToWatch", "Watching", "Watched","ForDownloading"],
            "Series" => ["PlanToWatch", "Watching", "Completed", "OnHold", "Dropped"],
            _ => Array.Empty<string>()
        };
        if (!allowed.Contains(status, StringComparer.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(status));

        await using var db = DatabaseBootstrapper.CreateContext();
        var exists = catalogType == "Movie"
            ? await db.Movies.AnyAsync(x => x.Id == itemId, ct)
            : await db.TvSeries.AnyAsync(x => x.Id == itemId, ct);
        if (!exists) throw new KeyNotFoundException("Catalog item was not found.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var state = await db.ProfileCatalogWatchStates.FirstOrDefaultAsync(x =>
            x.ProfileId == profileId && x.CatalogType == catalogType && x.CatalogItemId == itemId, ct);
        if (state is null)
        {
            state = new MovieManager.Core.Entities.ProfileCatalogWatchState
            {
                ProfileId = profileId, CatalogType = catalogType, CatalogItemId = itemId
            };
            db.ProfileCatalogWatchStates.Add(state);
        }
        var wasWatched = state.IsWatched;
        state.Status = status;
        state.IsWatched = catalogType == "Movie" ? status == "Watched" : status == "Completed";
        state.WatchedAtUtc = state.IsWatched ? DateTime.UtcNow : null;
        if (state.IsWatched && !wasWatched)
            db.ProfileWatchHistory.Add(new MovieManager.Core.Entities.ProfileWatchHistory
            {
                ProfileId = profileId, CatalogType = catalogType,
                CatalogItemId = itemId, WatchedAtUtc = DateTime.UtcNow
            });
        await db.SaveChangesAsync(ct);
        var payload = await SyncDomainJournal.SnapshotAsync(db, state, ct);
        await SyncDomainJournal.RecordAsync(db, "ProfileCatalogWatchState",
            SyncDomainJournal.WatchStateKey(payload), "Upsert", payload, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task ClearHistoryAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.ProfileWatchHistory.RemoveRange(db.ProfileWatchHistory.Where(x => x.ProfileId == profileId));
        var history = await db.WatchHistory.Where(x => x.ProfileId == profileId).ToListAsync(ct);
        foreach (var item in history)
        {
            var payload = await SyncDomainJournal.SnapshotAsync(db, item, ct);
            await SyncDomainJournal.RecordAsync(db, "WatchHistory",
                SyncDomainJournal.WatchHistoryKey(payload), "Delete", payload, ct);
        }
        db.WatchHistory.RemoveRange(history);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
