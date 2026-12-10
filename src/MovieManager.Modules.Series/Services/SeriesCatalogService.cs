using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Sync;
using MovieManager.Modules.Profiles.Services;
using MovieManager.Modules.Series.Models;

namespace MovieManager.Modules.Series.Services;

public sealed class SeriesCatalogService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static string ApiKey => Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY")
        ?? throw new InvalidOperationException("Set MOVIEMANAGER_TMDB_API_KEY in your Windows user environment.");

    public async Task<IReadOnlyList<SeriesSearchResult>> SearchAsync(
        string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        var url = $"https://api.themoviedb.org/3/search/tv?api_key={Uri.EscapeDataString(ApiKey)}" +
                  $"&query={Uri.EscapeDataString(query.Trim())}&language=en-US&page=1";
        using var response = await Http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (!json.RootElement.TryGetProperty("results", out var results) ||
            results.ValueKind != JsonValueKind.Array) return [];

        return results.EnumerateArray().Select(x =>
        {
            var id = Int(x, "id");
            var poster = String(x, "poster_path");
            return new SeriesSearchResult(id, String(x, "name") ?? "Unknown",
                String(x, "original_name"), String(x, "overview"), String(x, "first_air_date"),
                poster is null ? null : $"https://image.tmdb.org/t/p/w500{poster}",
                Double(x, "vote_average"));
        }).Where(x => x.TmdbId > 0).ToList();
    }

    public async Task<int> ImportOrRefreshAsync(int tmdbId, CancellationToken ct = default)
    {
        if (tmdbId <= 0) throw new ArgumentOutOfRangeException(nameof(tmdbId));
        var key = ApiKey;
        var en = await GetSeriesDetailsAsync(tmdbId, key, "en-US", ct);
        var fa = await GetSeriesDetailsAsync(tmdbId, key, "fa-IR", ct);

        await using var db = DatabaseBootstrapper.CreateContext();
        var series = await db.TvSeries.Include(x => x.Seasons).ThenInclude(x => x.Episodes)
            .FirstOrDefaultAsync(x => x.TmdbId == tmdbId, ct);
        if (series is null)
        {
            series = new TvSeries { TmdbId = tmdbId, WatchStatus = "PlanToWatch" };
            db.TvSeries.Add(series);
        }

        series.TitleOriginal = First(en.Name, en.OriginalName, fa.Name) ?? "Unknown";
        series.TitleLocalized = First(fa.Name, series.TitleLocalized);
        series.OverviewOriginal = First(en.Overview, series.OverviewOriginal);
        series.OverviewLocalized = First(fa.Overview, series.OverviewLocalized);
        series.ReleaseYear = ParseYear(en.FirstAirDate) ?? series.ReleaseYear;
        series.OriginalLanguage = First(en.OriginalLanguage, series.OriginalLanguage);
        series.PosterPath = First(series.PosterPath, en.PosterUrl);
        series.BackdropPath = First(series.BackdropPath, en.BackdropUrl);
        series.TmdbId = tmdbId;
        series.ImdbId = First(en.ImdbId, series.ImdbId);
        series.GenresJson = en.Genres.Count > 0
            ? JsonSerializer.Serialize(en.Genres) : series.GenresJson;
        series.CountryCodes = en.Countries.Count > 0
            ? string.Join(",", en.Countries) : series.CountryCodes;
        series.UpdatedUtc = DateTime.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        await SyncDomainJournal.RecordAsync(db, "TvSeries", SyncDomainJournal.SeriesKey(series),
            "Upsert", SyncDomainJournal.Snapshot(series), ct);

        // Sync season and episode metadata while preserving watched flags.
        foreach (var seasonInfo in en.Seasons.Where(x => x.SeasonNumber >= 0))
            await SyncSeasonAsync(db, series.Id, tmdbId, seasonInfo.SeasonNumber, key, ct);

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return series.Id;
    }

    public async Task<IReadOnlyList<SeriesAiringRow>> GetUpcomingAiringsAsync(
        int daysAhead = 30, bool includeWatched = false, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var today = DateTime.Today;
        var endDate = daysAhead <= 0 ? DateTime.MaxValue.Date : today.AddDays(daysAhead);
        var queryEndDate = daysAhead <= 0 ? DateTime.MaxValue.Date : endDate.AddDays(1);

        var raw = await (
            from episode in db.Episodes.AsNoTracking()
            join season in db.Seasons.AsNoTracking() on episode.SeasonId equals season.Id
            join series in db.TvSeries.AsNoTracking() on season.TvSeriesId equals series.Id
            // Include a one-day margin because a broadcaster's local air date can differ
            // from the viewer's local calendar date after timezone conversion.
            where episode.AirDate != null && episode.AirDate >= today.AddDays(-1) && episode.AirDate <= queryEndDate
            orderby episode.AirDate, series.TitleLocalized, season.SeasonNumber, episode.EpisodeNumber
            select new
            {
                EpisodeId = episode.Id,
                SeriesId = series.Id,
                SeriesTitle = series.TitleLocalized ?? series.TitleOriginal,
                SeriesTitleOriginal = series.TitleOriginal,
                series.PosterPath,
                season.SeasonNumber,
                episode.EpisodeNumber,
                EpisodeTitle = episode.Name,
                episode.AirDate,
                episode.RuntimeMinutes,
                episode.AirTime,
                episode.AirStampUtc,
                episode.AirTimeZone,
                episode.AiringNetworkName,
                episode.AiringWebChannelName,
                episode.AiringCountryCode,
                episode.TvmazeEpisodeUrl
            }).ToListAsync(ct);

        var profileId = ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue)
            profileId = await db.UserProfiles.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);

        var episodeIds = raw.Select(x => x.EpisodeId).ToList();
        var watchedIds = profileId.HasValue && episodeIds.Count > 0
            ? (await db.ProfileCatalogWatchStates.AsNoTracking()
                .Where(x => x.ProfileId == profileId.Value && x.CatalogType == "Episode" &&
                    x.IsWatched && episodeIds.Contains(x.CatalogItemId))
                .Select(x => x.CatalogItemId).ToListAsync(ct)).ToHashSet()
            : new HashSet<int>();

        return raw
            .Where(x => includeWatched || !watchedIds.Contains(x.EpisodeId))
            .Where(x =>
            {
                var localDate = x.AirStampUtc.HasValue
                    ? DateTime.SpecifyKind(x.AirStampUtc.Value, DateTimeKind.Utc).ToLocalTime().Date
                    : x.AirDate!.Value.Date;
                var notYetAired = !x.AirStampUtc.HasValue ||
                    DateTime.SpecifyKind(x.AirStampUtc.Value, DateTimeKind.Utc) > DateTime.UtcNow;
                return notYetAired && localDate >= today && localDate <= endDate;
            })
            .Select(x => new SeriesAiringRow(
                x.EpisodeId, x.SeriesId, x.SeriesTitle, x.SeriesTitleOriginal, x.PosterPath,
                x.SeasonNumber, x.EpisodeNumber,
                string.IsNullOrWhiteSpace(x.EpisodeTitle) ? $"Episode {x.EpisodeNumber}" : x.EpisodeTitle!,
                (x.AirStampUtc.HasValue ? DateTime.SpecifyKind(x.AirStampUtc.Value, DateTimeKind.Utc).ToLocalTime().Date : x.AirDate!.Value.Date), x.RuntimeMinutes,
                (((x.AirStampUtc.HasValue ? DateTime.SpecifyKind(x.AirStampUtc.Value, DateTimeKind.Utc).ToLocalTime().Date : x.AirDate!.Value.Date)) - today).Days,
                x.AirTime, x.AirStampUtc, x.AirTimeZone, x.AiringNetworkName,
                x.AiringWebChannelName, x.AiringCountryCode, x.TvmazeEpisodeUrl))
            .OrderBy(x => (x.AirStampUtc.HasValue ? DateTime.SpecifyKind(x.AirStampUtc.Value, DateTimeKind.Utc) : DateTime.SpecifyKind(x.AirDate, DateTimeKind.Local).ToUniversalTime()))
            .ToList();
    }

    public async Task<int> RefreshAllSeriesAiringDataAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var series = await db.TvSeries.AsNoTracking()
            .Where(x => x.TmdbId.HasValue && x.TmdbId.Value > 0)
            .Select(x => new { x.Id, TmdbId = x.TmdbId!.Value, Title = x.TitleLocalized ?? x.TitleOriginal })
            .OrderBy(x => x.Title).ToListAsync(ct);

        var refreshed = 0;
        for (var i = 0; i < series.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Refreshing {series[i].Title} ({i + 1}/{series.Count})...");
            try
            {
                await ImportOrRefreshAsync(series[i].TmdbId, ct);
                refreshed++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                progress?.Report($"Could not refresh {series[i].Title}: {ex.Message}");
            }
        }
        return refreshed;
    }

    public async Task<IReadOnlyList<SeriesRow>> GetSeriesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();

        // Keep the base projection SQL-translatable. Nested collection Count/SelectMany
        // inside a DTO projection can fail translation on SQLite/EF Core.
        var series = await db.TvSeries.AsNoTracking()
            .OrderBy(x => x.TitleLocalized ?? x.TitleOriginal)
            .ToListAsync(ct);
        var displaySeries = series.Select(x => new
            {
                x.Id,
                x.TmdbId,
                Title = x.TitleLocalized ?? x.TitleOriginal,
                x.TitleOriginal,
                x.ReleaseYear,
                x.PosterPath,
                x.WatchStatus
            }).ToList();

        if (series.Count == 0) return [];

        var seriesIds = displaySeries.Select(x => x.Id).ToList();

        var seasonCounts = await db.Seasons.AsNoTracking()
            .Where(x => seriesIds.Contains(x.TvSeriesId))
            .GroupBy(x => x.TvSeriesId)
            .Select(g => new { SeriesId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.SeriesId, x => x.Count, ct);

        var episodeCounts = await (
                from season in db.Seasons.AsNoTracking()
                join episode in db.Episodes.AsNoTracking()
                    on season.Id equals episode.SeasonId
                where seriesIds.Contains(season.TvSeriesId)
                group episode by season.TvSeriesId into grouped
                select new { SeriesId = grouped.Key, Count = grouped.Count() })
            .ToDictionaryAsync(x => x.SeriesId, x => x.Count, ct);

        var rows = displaySeries.Select(x => new SeriesRow(
            x.Id,
            x.TmdbId,
            x.Title,
            x.TitleOriginal,
            x.ReleaseYear,
            x.PosterPath,
            x.WatchStatus,
            seasonCounts.GetValueOrDefault(x.Id),
            episodeCounts.GetValueOrDefault(x.Id)))
            .ToList();

        var profileId = ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue)
            profileId = await db.UserProfiles.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
        if (!profileId.HasValue) return rows;

        var statuses = await db.ProfileCatalogWatchStates.AsNoTracking()
            .Where(x => x.ProfileId == profileId.Value && x.CatalogType == "Series")
            .ToDictionaryAsync(x => x.CatalogItemId, x => x.Status, ct);

        return rows.Select(x => x with
        {
            WatchStatus = statuses.TryGetValue(x.Id, out var status) ? status : "PlanToWatch"
        }).ToList();
    }

    public async Task<IReadOnlyList<SeasonRow>> GetSeasonsAsync(int seriesId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.Seasons.AsNoTracking().Where(x => x.TvSeriesId == seriesId)
            .OrderBy(x => x.SeasonNumber)
            .Select(x => new SeasonRow(x.Id, x.SeasonNumber, x.Name ?? $"Season {x.SeasonNumber}",
                x.Episodes.Count)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<EpisodeRow>> GetEpisodesAsync(int seasonId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var rows = await db.Episodes.AsNoTracking().Where(x => x.SeasonId == seasonId)
            .OrderBy(x => x.EpisodeNumber)
            .Select(x => new
            {
                x.Id, x.SeasonId, x.EpisodeNumber, x.Name, x.Overview,
                x.RuntimeMinutes, x.AirDate, x.WatchedAtUtc
            }).ToListAsync(ct);
        var profileId = ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue)
            profileId = await db.UserProfiles.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
        var ids = rows.Select(x => x.Id).ToList();
        var watchStates = profileId.HasValue
            ? await db.ProfileCatalogWatchStates.AsNoTracking()
                .Where(x => x.ProfileId == profileId.Value && x.CatalogType == "Episode" &&
                    ids.Contains(x.CatalogItemId))
                .ToDictionaryAsync(x => x.CatalogItemId, ct)
            : new Dictionary<int, MovieManager.Core.Entities.ProfileCatalogWatchState>();
        return rows.Select(x =>
        {
            watchStates.TryGetValue(x.Id, out var state);
            return new EpisodeRow(x.Id, x.SeasonId, x.EpisodeNumber,
                x.Name ?? $"Episode {x.EpisodeNumber}", x.Overview, x.RuntimeMinutes,
                x.AirDate, state?.IsWatched ?? false, state?.WatchedAtUtc);
        }).ToList();
    }

    public async Task SetEpisodeWatchedAsync(int episodeId, bool watched, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var episodeExists = await db.Episodes.AnyAsync(x => x.Id == episodeId, ct);
        if (!episodeExists) throw new KeyNotFoundException("Episode not found.");

        var profileId = ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue)
            profileId = await db.UserProfiles.OrderBy(x => x.Id)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
        if (!profileId.HasValue) throw new InvalidOperationException("No profile is available.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var state = await db.ProfileCatalogWatchStates.FirstOrDefaultAsync(x =>
            x.ProfileId == profileId.Value && x.CatalogType == "Episode" &&
            x.CatalogItemId == episodeId, ct);
        if (state is null)
        {
            state = new MovieManager.Core.Entities.ProfileCatalogWatchState
            {
                ProfileId = profileId.Value, CatalogType = "Episode", CatalogItemId = episodeId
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
                ProfileId = profileId.Value, CatalogType = "Episode",
                CatalogItemId = episodeId, WatchedAtUtc = DateTime.UtcNow
            });
        await db.SaveChangesAsync(ct);
        var payload = await SyncDomainJournal.SnapshotAsync(db, state, ct);
        await SyncDomainJournal.RecordAsync(db, "ProfileCatalogWatchState",
            SyncDomainJournal.WatchStateKey(payload), "Upsert", payload, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task SetSeriesStatusAsync(int seriesId, string status, CancellationToken ct = default)
    {
        if (status is not ("PlanToWatch" or "Watching" or "Completed" or "OnHold" or "Dropped"))
            throw new ArgumentOutOfRangeException(nameof(status));
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.TvSeries.AnyAsync(x => x.Id == seriesId, ct))
            throw new KeyNotFoundException("Series not found.");
        var profileId = ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue)
            profileId = await db.UserProfiles.OrderBy(x => x.Id)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
        if (!profileId.HasValue) throw new InvalidOperationException("No profile is available.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var state = await db.ProfileCatalogWatchStates.FirstOrDefaultAsync(x =>
            x.ProfileId == profileId.Value && x.CatalogType == "Series" &&
            x.CatalogItemId == seriesId, ct);
        if (state is null)
        {
            state = new MovieManager.Core.Entities.ProfileCatalogWatchState
            {
                ProfileId = profileId.Value, CatalogType = "Series", CatalogItemId = seriesId
            };
            db.ProfileCatalogWatchStates.Add(state);
        }
        state.Status = status;
        state.IsWatched = status == "Completed";
        state.WatchedAtUtc = state.IsWatched ? DateTime.UtcNow : null;
        await db.SaveChangesAsync(ct);
        var payload = await SyncDomainJournal.SnapshotAsync(db, state, ct);
        await SyncDomainJournal.RecordAsync(db, "ProfileCatalogWatchState",
            SyncDomainJournal.WatchStateKey(payload), "Upsert", payload, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task<SeriesDetails> GetSeriesDetailsAsync(
        int tmdbId, string key, string language, CancellationToken ct)
    {
        var url = $"https://api.themoviedb.org/3/tv/{tmdbId}?api_key={Uri.EscapeDataString(key)}" +
                  $"&language={Uri.EscapeDataString(language)}&append_to_response=external_ids";
        using var response = await Http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = json.RootElement;
        var external = Get(root, "external_ids");
        var seasons = Get(root, "seasons");
        return new SeriesDetails(
            String(root, "name"), String(root, "original_name"), String(root, "overview"),
            String(root, "first_air_date"), String(root, "original_language"),
            String(root, "poster_path") is { } p ? $"https://image.tmdb.org/t/p/original{p}" : null,
            String(root, "backdrop_path") is { } b ? $"https://image.tmdb.org/t/p/original{b}" : null,
            String(external, "imdb_id"),
            ArrayStrings(Get(root, "genres"), "name"),
            ArrayStrings(Get(root, "origin_country"), null),
            seasons.ValueKind == JsonValueKind.Array
                ? seasons.EnumerateArray().Select(x => new SeasonInfo(Int(x, "season_number"),
                    String(x, "name"), Int(x, "episode_count"))).ToList() : []);
    }

    private static async Task SyncSeasonAsync(
        MovieManager.Infrastructure.Data.MovieManagerDbContext db, int seriesId,
        int tmdbId, int seasonNumber, string key, CancellationToken ct)
    {
        var url = $"https://api.themoviedb.org/3/tv/{tmdbId}/season/{seasonNumber}" +
                  $"?api_key={Uri.EscapeDataString(key)}&language=en-US";
        using var response = await Http.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode) return; // Keep previously imported season data.
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = json.RootElement;

        var season = await db.Seasons.FirstOrDefaultAsync(
            x => x.TvSeriesId == seriesId && x.SeasonNumber == seasonNumber, ct);
        if (season is null)
        {
            season = new Season { TvSeriesId = seriesId, SeasonNumber = seasonNumber };
            db.Seasons.Add(season);
            await db.SaveChangesAsync(ct);
        }
        season.Name = String(root, "name") ?? season.Name;

        var episodes = Get(root, "episodes");
        if (episodes.ValueKind != JsonValueKind.Array) return;
        foreach (var item in episodes.EnumerateArray())
        {
            var number = Int(item, "episode_number");
            if (number <= 0) continue;
            var episode = await db.Episodes.FirstOrDefaultAsync(
                x => x.SeasonId == season.Id && x.EpisodeNumber == number, ct);
            if (episode is null)
            {
                episode = new Episode { SeasonId = season.Id, EpisodeNumber = number };
                db.Episodes.Add(episode);
            }
            episode.Name = String(item, "name") ?? episode.Name;
            episode.Overview = String(item, "overview") ?? episode.Overview;
            var runtimeMinutes = Int(item, "runtime");
            if (runtimeMinutes > 0)
                episode.RuntimeMinutes = runtimeMinutes;
            // Once TVmaze has supplied a matched airing record, its schedule remains
            // authoritative; TMDB continues to refresh the episode catalog and text.
            if (episode.TvmazeEpisodeId is null &&
                DateTime.TryParse(String(item, "air_date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var airDate))
                episode.AirDate = airDate.Date;
        }
        await db.SaveChangesAsync(ct);
    }

    private static JsonElement Get(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;
    private static string? String(JsonElement e, string name) =>
        Get(e, name).ValueKind == JsonValueKind.String ? Get(e, name).GetString() : null;
    private static int Int(JsonElement e, string name) =>
        Get(e, name).ValueKind == JsonValueKind.Number && Get(e, name).TryGetInt32(out var n) ? n : 0;
    private static double? Double(JsonElement e, string name) =>
        Get(e, name).ValueKind == JsonValueKind.Number && Get(e, name).TryGetDouble(out var n) ? n : null;
    private static List<string> ArrayStrings(JsonElement e, string? key) =>
        e.ValueKind != JsonValueKind.Array ? [] :
        e.EnumerateArray().Select(x => key is null ? x.GetString() : String(x, key))
            .Where(x => !string.IsNullOrWhiteSpace(x)).Cast<string>().ToList();
    private static int? ParseYear(string? date) =>
        DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.Year : null;
    private static string? First(params string?[] values) =>
        values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));

    private sealed record SeasonInfo(int SeasonNumber, string? Name, int? EpisodeCount);
    private sealed record SeriesDetails(string? Name, string? OriginalName, string? Overview,
        string? FirstAirDate, string? OriginalLanguage, string? PosterUrl, string? BackdropUrl,
        string? ImdbId, List<string> Genres, List<string> Countries, List<SeasonInfo> Seasons);
}
