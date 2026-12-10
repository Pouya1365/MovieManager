using System.Text.Json;
using MovieManager.Core.Entities;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Infrastructure.Sync;

public sealed record MovieSyncPayload(int? TmdbId, string? ImdbId, string TitleOriginal,
    string? TitleLocalized, string? OverviewOriginal, string? OverviewLocalized, int? ReleaseYear,
    string? OriginalLanguage, string? CountryCodes, string? GenresJson, string? AgeRating,
    string? PosterPath, string? BackdropPath, int? RuntimeMinutes, string WatchStatus,
    double? PersonalRating, string? PersonalNotes, DateTime UpdatedUtc);

public sealed record SeriesSyncPayload(int? TmdbId, string? ImdbId, int? TvmazeId,
    string TitleOriginal, string? TitleLocalized, string? OverviewOriginal, string? OverviewLocalized,
    int? ReleaseYear, string? OriginalLanguage, string? CountryCodes, string? GenresJson,
    string? AgeRating, string? PosterPath, string? BackdropPath, string WatchStatus, DateTime UpdatedUtc);

public sealed record WatchHistorySyncPayload(string ProfileSyncKey, string MovieKey,
    DateTime WatchedAtUtc, double? Rating, string? Notes);
public sealed record ProfileFavoriteSyncPayload(string ProfileSyncKey, string FavoriteType,
    string Value, DateTime CreatedUtc);
public sealed record ProfileWatchStateSyncPayload(string ProfileSyncKey, string CatalogType,
    string CatalogKey, string Status, int Priority, bool IsWatched, double PositionSeconds,
    double DurationSeconds, double TotalWatchedSeconds, DateTime LastPlayedUtc, DateTime? WatchedAtUtc);
public sealed record WatchScheduleSyncPayload(string ProfileSyncKey, string Title, string CatalogType,
    string? CatalogKey, DateTime PlannedStartUtc, int DurationMinutes, string Status, string? Notes,
    DateTime CreatedUtc, DateTime UpdatedUtc);

public static class SyncDomainJournal
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static string MovieKey(Movie movie) =>
        movie.TmdbId is > 0 ? $"tmdb:{movie.TmdbId}" :
        !string.IsNullOrWhiteSpace(movie.ImdbId) ? $"imdb:{movie.ImdbId.Trim().ToLowerInvariant()}" :
        $"title:{Normalize(movie.TitleOriginal)}:{movie.ReleaseYear?.ToString() ?? "unknown"}";

    public static string SeriesKey(TvSeries series) =>
        series.TmdbId is > 0 ? $"tmdb:{series.TmdbId}" :
        !string.IsNullOrWhiteSpace(series.ImdbId) ? $"imdb:{series.ImdbId.Trim().ToLowerInvariant()}" :
        $"title:{Normalize(series.TitleOriginal)}:{series.ReleaseYear?.ToString() ?? "unknown"}";

    public static MovieSyncPayload Snapshot(Movie x) => new(x.TmdbId, x.ImdbId, x.TitleOriginal,
        x.TitleLocalized, x.OverviewOriginal, x.OverviewLocalized, x.ReleaseYear, x.OriginalLanguage,
        x.CountryCodes, x.GenresJson, x.AgeRating, null, null, x.RuntimeMinutes,
        x.WatchStatus, x.PersonalRating, x.PersonalNotes, x.UpdatedUtc);

    public static SeriesSyncPayload Snapshot(TvSeries x) => new(x.TmdbId, x.ImdbId, x.TvmazeId,
        x.TitleOriginal, x.TitleLocalized, x.OverviewOriginal, x.OverviewLocalized, x.ReleaseYear,
        x.OriginalLanguage, x.CountryCodes, x.GenresJson, x.AgeRating, null, null,
        x.WatchStatus, x.UpdatedUtc);

    public static async Task<WatchHistorySyncPayload> SnapshotAsync(MovieManagerDbContext db,
        WatchHistory item, CancellationToken ct = default)
    {
        var profileKey = await db.UserProfiles.Where(x => x.Id == item.ProfileId)
            .Select(x => x.SyncKey).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Profile sync identity was not found.");
        var movie = await db.Movies.FirstOrDefaultAsync(x => x.Id == item.MovieId, ct)
            ?? throw new KeyNotFoundException("Movie for watch history was not found.");
        return new WatchHistorySyncPayload(profileKey, MovieKey(movie), item.WatchedAtUtc,
            item.Rating, item.Notes);
    }

    public static string WatchHistoryKey(WatchHistorySyncPayload item) =>
        $"{item.ProfileSyncKey}|{item.MovieKey}|{item.WatchedAtUtc.ToUniversalTime():O}";

    public static string FavoriteKey(string profileSyncKey, string type, string value) =>
        $"{profileSyncKey}|{type.ToLowerInvariant()}|{Normalize(value)}";

    public static async Task<ProfileWatchStateSyncPayload> SnapshotAsync(MovieManagerDbContext db,
        ProfileCatalogWatchState state, CancellationToken ct = default)
    {
        var profileKey = await db.UserProfiles.Where(x => x.Id == state.ProfileId)
            .Select(x => x.SyncKey).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Profile sync identity was not found.");
        var catalogKey = await GetCatalogKeyAsync(db, state.CatalogType, state.CatalogItemId, ct);
        return new ProfileWatchStateSyncPayload(profileKey, state.CatalogType, catalogKey,
            state.Status, state.Priority, state.IsWatched, state.PositionSeconds, state.DurationSeconds,
            state.TotalWatchedSeconds, state.LastPlayedUtc, state.WatchedAtUtc);
    }

    public static async Task<WatchScheduleSyncPayload> SnapshotAsync(MovieManagerDbContext db,
        WatchSchedule item, CancellationToken ct = default)
    {
        var profileKey = await db.UserProfiles.Where(x => x.Id == item.ProfileId)
            .Select(x => x.SyncKey).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Profile sync identity was not found.");
        string? catalogKey = null;
        if (item.CatalogItemId.HasValue && (item.CatalogType is "Movie" or "Series" or "Episode"))
            catalogKey = await GetCatalogKeyAsync(db, item.CatalogType, item.CatalogItemId.Value, ct);
        return new WatchScheduleSyncPayload(profileKey, item.Title, item.CatalogType, catalogKey,
            item.PlannedStartUtc, item.DurationMinutes, item.Status, item.Notes, item.CreatedUtc, item.UpdatedUtc);
    }

    public static string ScheduleKey(WatchScheduleSyncPayload item) =>
        $"{item.ProfileSyncKey}|{item.PlannedStartUtc.ToUniversalTime():O}|{Normalize(item.Title)}";

    public static string WatchStateKey(ProfileWatchStateSyncPayload item) =>
        $"{item.ProfileSyncKey}|{item.CatalogType}|{item.CatalogKey}";

    private static async Task<string> GetCatalogKeyAsync(MovieManagerDbContext db, string type,
        int itemId, CancellationToken ct)
    {
        if (type == "Movie")
        {
            var movie = await db.Movies.FirstOrDefaultAsync(x => x.Id == itemId, ct)
                ?? throw new KeyNotFoundException("Movie for sync state was not found.");
            return MovieKey(movie);
        }
        if (type == "Series")
        {
            var series = await db.TvSeries.FirstOrDefaultAsync(x => x.Id == itemId, ct)
                ?? throw new KeyNotFoundException("Series for sync state was not found.");
            return SeriesKey(series);
        }
        if (type == "Episode")
        {
            var episode = await db.Episodes.Include(x => x.Season).ThenInclude(x => x!.TvSeries)
                .FirstOrDefaultAsync(x => x.Id == itemId, ct)
                ?? throw new KeyNotFoundException("Episode for sync state was not found.");
            var series = episode.Season?.TvSeries ?? throw new InvalidOperationException("Episode series is missing.");
            return $"{SeriesKey(series)}|S{episode.Season!.SeasonNumber}E{episode.EpisodeNumber}";
        }
        return $"local:{itemId}";
    }

    public static async Task RecordAsync(MovieManagerDbContext db, string entityType,
        string entityKey, string operation, object payload, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var json = JsonSerializer.Serialize(payload, JsonOptions);
        if (json.Length > 1_000_000) throw new InvalidOperationException("Sync payload exceeds 1 MB.");
        using (JsonDocument.Parse(json)) { }
        db.DeviceSyncChanges.Add(new DeviceSyncChange
        {
            DeviceId = DeviceIdentityProvider.GetOrCreateDeviceId(),
            EntityType = entityType, EntityKey = entityKey, Operation = operation,
            PayloadJson = json, State = "Pending", ChangedUtc = DateTime.UtcNow
        });
        await Task.CompletedTask;
    }

    public static string Normalize(string? value) =>
        string.Join('-', (value ?? "").Trim().ToLowerInvariant().Split((char[]?)null,
            StringSplitOptions.RemoveEmptyEntries));
}
