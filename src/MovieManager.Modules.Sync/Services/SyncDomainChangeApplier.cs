using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Sync;

namespace MovieManager.Modules.Sync.Services;

/// <summary>
/// Applies portable catalog changes transactionally. Replaying a batch is safe because upserts
/// resolve by stable external identity and deletes are idempotent.
/// </summary>
public sealed class SyncDomainChangeApplier
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task ApplyAndCommitAsync(SyncTransportClient transport, SyncPullResult batch,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.ProtocolVersion != 1)
            throw new NotSupportedException($"Sync protocol version {batch.ProtocolVersion} is not supported.");
        if (!string.Equals(batch.DeviceId, transport.DeviceId, StringComparison.Ordinal))
            throw new InvalidDataException("Pull batch belongs to a different device.");
        await using (var db = DatabaseBootstrapper.CreateContext())
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            foreach (var change in batch.Changes.OrderBy(x => x.Sequence))
            {
                ct.ThrowIfCancellationRequested();
                switch (change.EntityType)
                {
                    case "Movie":
                        await ApplyMovieAsync(db, change, ct);
                        break;
                    case "TvSeries":
                        await ApplySeriesAsync(db, change, ct);
                        break;
                    case "WatchHistory":
                        await ApplyWatchHistoryAsync(db, change, ct);
                        break;
                    case "ProfileFavorite":
                        await ApplyFavoriteAsync(db, change, ct);
                        break;
                    case "ProfileCatalogWatchState":
                        await ApplyWatchStateAsync(db, change, ct);
                        break;
                    case "WatchSchedule":
                        await ApplyScheduleAsync(db, change, ct);
                        break;
                    default:
                        throw new NotSupportedException($"No domain applier is registered for {change.EntityType}.");
                }
                // Persist each sequence inside the same transaction so a later profile-state
                // envelope in this batch can resolve a catalog item introduced earlier in it.
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
        }

        // Cursor is committed only after the local database transaction succeeds.
        await transport.CommitPulledBatchAsync(batch, ct);
    }

    public async Task ApplyConflictServerPayloadAsync(SyncConflictRecord conflict, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        var hasCurrentPayload = !string.IsNullOrWhiteSpace(conflict.CurrentPayloadJson) &&
            conflict.CurrentPayloadJson != "{}";
        var synthetic = new SyncServerChangeResult(0, "server", conflict.ClientChangeId,
            conflict.EntityType, conflict.EntityKey,
            hasCurrentPayload ? conflict.CurrentOperation : "Delete",
            hasCurrentPayload ? conflict.CurrentPayloadJson : conflict.IncomingPayloadJson,
            conflict.ActualVersion, conflict.DetectedUtc);
        await using var db = DatabaseBootstrapper.CreateContext();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        switch (synthetic.EntityType)
        {
            case "Movie": await ApplyMovieAsync(db, synthetic, ct); break;
            case "TvSeries": await ApplySeriesAsync(db, synthetic, ct); break;
            case "WatchHistory": await ApplyWatchHistoryAsync(db, synthetic, ct); break;
            case "ProfileFavorite": await ApplyFavoriteAsync(db, synthetic, ct); break;
            case "ProfileCatalogWatchState": await ApplyWatchStateAsync(db, synthetic, ct); break;
            case "WatchSchedule": await ApplyScheduleAsync(db, synthetic, ct); break;
            default: throw new NotSupportedException($"No conflict applier is registered for {synthetic.EntityType}.");
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static async Task<UserProfile> ResolveProfileAsync(MovieManagerDbContext db,
        string syncKey, CancellationToken ct) =>
        await db.UserProfiles.FirstOrDefaultAsync(x => x.SyncKey == syncKey, ct)
        ?? throw new InvalidOperationException("The matching profile SyncKey is not configured on this device.");

    private static async Task<int?> ResolveCatalogIdAsync(MovieManagerDbContext db,
        string catalogType, string? key, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        if (catalogType == "Movie")
        {
            if (key.StartsWith("title:"))
            {
                var split = key.LastIndexOf(':');
                var title = split > 6 ? key[6..split] : "";
                var yearText = split > 0 ? key[(split + 1)..] : "";
                int? year = int.TryParse(yearText, out var parsedYear) ? parsedYear : null;
                var candidates = await db.Movies.ToListAsync(ct);
                return candidates.FirstOrDefault(x => SyncDomainJournal.Normalize(x.TitleOriginal) == title &&
                    x.ReleaseYear == year)?.Id;
            }
            if (key.StartsWith("tmdb:") && int.TryParse(key[5..], out var tmdb))
                return await db.Movies.Where(x => x.TmdbId == tmdb).Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
            if (key.StartsWith("imdb:"))
            {
                var imdbId = key.Substring(5);
                return await db.Movies.Where(x => x.ImdbId == imdbId).Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
            }
        }
        if (catalogType == "Series")
        {
            if (key.StartsWith("title:"))
            {
                var split = key.LastIndexOf(':');
                var title = split > 6 ? key[6..split] : "";
                var yearText = split > 0 ? key[(split + 1)..] : "";
                int? year = int.TryParse(yearText, out var parsedYear) ? parsedYear : null;
                var candidates = await db.TvSeries.ToListAsync(ct);
                return candidates.FirstOrDefault(x => SyncDomainJournal.Normalize(x.TitleOriginal) == title &&
                    x.ReleaseYear == year)?.Id;
            }
            if (key.StartsWith("tmdb:") && int.TryParse(key[5..], out var tmdb))
                return await db.TvSeries.Where(x => x.TmdbId == tmdb).Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
            if (key.StartsWith("imdb:"))
            {
                var imdbId = key.Substring(5);
                return await db.TvSeries.Where(x => x.ImdbId == imdbId).Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
            }
        }
        if (catalogType == "Episode")
        {
            var parts = key.Split('|');
            if (parts.Length == 2 && parts[1].StartsWith("S") &&
                int.TryParse(parts[1].Split('E')[0][1..], out var seasonNumber) &&
                int.TryParse(parts[1].Split('E').Last()[1..], out var episodeNumber))
            {
                var seriesKey = parts[0];
                int? seriesId;
                if (seriesKey.StartsWith("tmdb:") && int.TryParse(seriesKey[5..], out var seriesTmdbId))
                    seriesId = await db.TvSeries.Where(x => x.TmdbId == seriesTmdbId)
                        .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
                else if (seriesKey.StartsWith("imdb:"))
                {
                    var imdbId = seriesKey.Substring(5);
                    seriesId = await db.TvSeries.Where(x => x.ImdbId == imdbId)
                        .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
                }
                else if (seriesKey.StartsWith("title:"))
                {
                    var split = seriesKey.LastIndexOf(':');
                    var title = split > 6 ? seriesKey[6..split] : "";
                    var yearText = split > 0 ? seriesKey[(split + 1)..] : "";
                    int? year = int.TryParse(yearText, out var parsedYear) ? parsedYear : null;
                    var candidates = await db.TvSeries.ToListAsync(ct);
                    seriesId = candidates.FirstOrDefault(x => SyncDomainJournal.Normalize(x.TitleOriginal) == title &&
                        x.ReleaseYear == year)?.Id;
                }
                else seriesId = null;
                if (seriesId.HasValue)
                    return await db.Episodes.Where(x => x.Season!.TvSeriesId == seriesId &&
                        x.Season.SeasonNumber == seasonNumber && x.EpisodeNumber == episodeNumber)
                        .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
            }
        }
        return null;
    }

    private static async Task ApplyWatchHistoryAsync(MovieManagerDbContext db,
        SyncServerChangeResult change, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<WatchHistorySyncPayload>(change.PayloadJson, JsonOptions)
            ?? throw new InvalidDataException("Watch-history sync payload is empty.");
        var profile = await ResolveProfileAsync(db, payload.ProfileSyncKey, ct);
        var movieId = await ResolveCatalogIdAsync(db, "Movie", payload.MovieKey, ct)
            ?? throw new InvalidOperationException($"Watch-history movie '{payload.MovieKey}' is not present locally.");
        var item = await db.WatchHistory.FirstOrDefaultAsync(x => x.ProfileId == profile.Id &&
            x.MovieId == movieId && x.WatchedAtUtc == payload.WatchedAtUtc, ct);
        if (change.Operation == "Delete")
        {
            if (item is not null) db.WatchHistory.Remove(item);
            return;
        }
        if (change.Operation != "Upsert") throw new InvalidDataException("Unsupported watch-history operation.");
        if (item is null)
            db.WatchHistory.Add(new WatchHistory
            {
                ProfileId = profile.Id, MovieId = movieId, WatchedAtUtc = payload.WatchedAtUtc,
                Rating = payload.Rating, Notes = payload.Notes
            });
        else { item.Rating = payload.Rating; item.Notes = payload.Notes; }
    }

    private static async Task ApplyFavoriteAsync(MovieManagerDbContext db,
        SyncServerChangeResult change, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<ProfileFavoriteSyncPayload>(change.PayloadJson, JsonOptions)
            ?? throw new InvalidDataException("Favorite sync payload is empty.");
        var profile = await ResolveProfileAsync(db, payload.ProfileSyncKey, ct);
        var item = await db.ProfileFavorites.FirstOrDefaultAsync(x => x.ProfileId == profile.Id &&
            x.FavoriteType == payload.FavoriteType && x.Value == payload.Value, ct);
        if (change.Operation == "Delete")
        {
            if (item is not null) db.ProfileFavorites.Remove(item);
            return;
        }
        if (change.Operation != "Upsert") throw new InvalidDataException("Unsupported favorite operation.");
        if (item is null)
            db.ProfileFavorites.Add(new ProfileFavorite
            {
                ProfileId = profile.Id, FavoriteType = payload.FavoriteType,
                Value = payload.Value, CreatedUtc = payload.CreatedUtc
            });
    }

    private static async Task ApplyWatchStateAsync(MovieManagerDbContext db,
        SyncServerChangeResult change, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<ProfileWatchStateSyncPayload>(change.PayloadJson, JsonOptions)
            ?? throw new InvalidDataException("Watch-state sync payload is empty.");
        var profile = await ResolveProfileAsync(db, payload.ProfileSyncKey, ct);
        var catalogId = await ResolveCatalogIdAsync(db, payload.CatalogType, payload.CatalogKey, ct);
        if (!catalogId.HasValue)
            throw new InvalidOperationException($"Catalog item '{payload.CatalogKey}' is not present locally. Sync catalog metadata before profile state.");
        var item = await db.ProfileCatalogWatchStates.FirstOrDefaultAsync(x =>
            x.ProfileId == profile.Id && x.CatalogType == payload.CatalogType && x.CatalogItemId == catalogId.Value, ct);
        if (change.Operation == "Delete")
        {
            if (item is not null) db.ProfileCatalogWatchStates.Remove(item);
            return;
        }
        if (change.Operation != "Upsert") throw new InvalidDataException("Unsupported watch-state operation.");
        item ??= new ProfileCatalogWatchState
        {
            ProfileId = profile.Id, CatalogType = payload.CatalogType, CatalogItemId = catalogId.Value
        };
        item.Status = payload.Status;
        item.Priority = payload.Priority;
        item.IsWatched = payload.IsWatched;
        item.PositionSeconds = payload.PositionSeconds;
        item.DurationSeconds = payload.DurationSeconds;
        item.TotalWatchedSeconds = payload.TotalWatchedSeconds;
        item.LastPlayedUtc = payload.LastPlayedUtc;
        item.WatchedAtUtc = payload.WatchedAtUtc;
        if (item.Id == 0) db.ProfileCatalogWatchStates.Add(item);
    }

    private static async Task ApplyScheduleAsync(MovieManagerDbContext db,
        SyncServerChangeResult change, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<WatchScheduleSyncPayload>(change.PayloadJson, JsonOptions)
            ?? throw new InvalidDataException("Schedule sync payload is empty.");
        var profile = await ResolveProfileAsync(db, payload.ProfileSyncKey, ct);
        var item = await db.WatchSchedules.FirstOrDefaultAsync(x => x.ProfileId == profile.Id &&
            x.PlannedStartUtc == payload.PlannedStartUtc && x.Title == payload.Title, ct);
        if (change.Operation == "Delete")
        {
            if (item is not null) db.WatchSchedules.Remove(item);
            return;
        }
        if (change.Operation != "Upsert") throw new InvalidDataException("Unsupported schedule operation.");
        var catalogId = await ResolveCatalogIdAsync(db, payload.CatalogType, payload.CatalogKey, ct);
        if (payload.CatalogKey is not null && !catalogId.HasValue)
            throw new InvalidOperationException($"Scheduled catalog item '{payload.CatalogKey}' is not present locally.");
        item ??= new WatchSchedule { ProfileId = profile.Id };
        item.Title = payload.Title;
        item.CatalogType = payload.CatalogType;
        item.CatalogItemId = catalogId;
        item.PlannedStartUtc = payload.PlannedStartUtc;
        item.DurationMinutes = payload.DurationMinutes;
        item.Status = payload.Status;
        item.Notes = payload.Notes;
        item.CreatedUtc = payload.CreatedUtc;
        item.UpdatedUtc = payload.UpdatedUtc;
        if (item.Id == 0) db.WatchSchedules.Add(item);
    }

    private static async Task ApplyMovieAsync(MovieManagerDbContext db,
        SyncServerChangeResult change, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<MovieSyncPayload>(change.PayloadJson, JsonOptions)
            ?? throw new InvalidDataException("Movie sync payload is empty.");
        var entity = await FindMovieAsync(db, change.EntityKey, payload, ct);
        if (change.Operation == "Delete")
        {
            if (entity is not null) db.Movies.Remove(entity);
            return;
        }
        if (change.Operation != "Upsert") throw new InvalidDataException("Unsupported movie operation.");
        entity ??= new Movie();
        entity.TmdbId = payload.TmdbId;
        entity.ImdbId = payload.ImdbId;
        entity.TitleOriginal = payload.TitleOriginal;
        entity.TitleLocalized = payload.TitleLocalized;
        entity.OverviewOriginal = payload.OverviewOriginal;
        entity.OverviewLocalized = payload.OverviewLocalized;
        entity.ReleaseYear = payload.ReleaseYear;
        entity.OriginalLanguage = payload.OriginalLanguage;
        entity.CountryCodes = payload.CountryCodes;
        entity.GenresJson = payload.GenresJson;
        entity.AgeRating = payload.AgeRating;
        // Artwork paths are machine-local and are deliberately not copied between devices.
        entity.RuntimeMinutes = payload.RuntimeMinutes;
        entity.WatchStatus = payload.WatchStatus;
        entity.PersonalRating = payload.PersonalRating;
        entity.PersonalNotes = payload.PersonalNotes;
        entity.UpdatedUtc = payload.UpdatedUtc;
        if (entity.Id == 0) db.Movies.Add(entity);
    }

    private static async Task<Movie?> FindMovieAsync(MovieManagerDbContext db, string key,
        MovieSyncPayload payload, CancellationToken ct)
    {
        if (payload.TmdbId is > 0)
            return await db.Movies.FirstOrDefaultAsync(x => x.TmdbId == payload.TmdbId, ct);
        if (!string.IsNullOrWhiteSpace(payload.ImdbId))
            return await db.Movies.FirstOrDefaultAsync(x => x.ImdbId == payload.ImdbId, ct);
        return await db.Movies.FirstOrDefaultAsync(x =>
            x.TitleOriginal == payload.TitleOriginal && x.ReleaseYear == payload.ReleaseYear, ct);
    }

    private static async Task ApplySeriesAsync(MovieManagerDbContext db,
        SyncServerChangeResult change, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<SeriesSyncPayload>(change.PayloadJson, JsonOptions)
            ?? throw new InvalidDataException("Series sync payload is empty.");
        var entity = await FindSeriesAsync(db, change.EntityKey, payload, ct);
        if (change.Operation == "Delete")
        {
            if (entity is not null) db.TvSeries.Remove(entity);
            return;
        }
        if (change.Operation != "Upsert") throw new InvalidDataException("Unsupported series operation.");
        entity ??= new TvSeries();
        entity.TmdbId = payload.TmdbId;
        entity.ImdbId = payload.ImdbId;
        entity.TvmazeId = payload.TvmazeId;
        entity.TitleOriginal = payload.TitleOriginal;
        entity.TitleLocalized = payload.TitleLocalized;
        entity.OverviewOriginal = payload.OverviewOriginal;
        entity.OverviewLocalized = payload.OverviewLocalized;
        entity.ReleaseYear = payload.ReleaseYear;
        entity.OriginalLanguage = payload.OriginalLanguage;
        entity.CountryCodes = payload.CountryCodes;
        entity.GenresJson = payload.GenresJson;
        entity.AgeRating = payload.AgeRating;
        entity.WatchStatus = payload.WatchStatus;
        entity.UpdatedUtc = payload.UpdatedUtc;
        if (entity.Id == 0) db.TvSeries.Add(entity);
    }

    private static async Task<TvSeries?> FindSeriesAsync(MovieManagerDbContext db, string key,
        SeriesSyncPayload payload, CancellationToken ct)
    {
        if (payload.TmdbId is > 0)
            return await db.TvSeries.FirstOrDefaultAsync(x => x.TmdbId == payload.TmdbId, ct);
        if (!string.IsNullOrWhiteSpace(payload.ImdbId))
            return await db.TvSeries.FirstOrDefaultAsync(x => x.ImdbId == payload.ImdbId, ct);
        return await db.TvSeries.FirstOrDefaultAsync(x =>
            x.TitleOriginal == payload.TitleOriginal && x.ReleaseYear == payload.ReleaseYear, ct);
    }
}
