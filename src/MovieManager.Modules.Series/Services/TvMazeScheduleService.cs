using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Series.Services;

/// <summary>
/// TVmaze is the source of episode airing dates/times and channel information.
/// TMDB remains the source of bilingual titles, descriptions and artwork.
/// </summary>
public sealed class TvMazeScheduleService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly SemaphoreSlim RequestGate = new(1, 1);
    private static DateTime _lastRequestUtc = DateTime.MinValue;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { BaseAddress = new Uri("https://api.tvmaze.com/"), Timeout = TimeSpan.FromSeconds(35) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MovieManager/1.0 (series-airing-calendar)");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    public static string GetAutomaticCountryCode()
    {
        try { return RegionInfo.CurrentRegion.TwoLetterISORegionName.ToUpperInvariant(); }
        catch { return "US"; }
    }

    public async Task<int> RefreshLibraryAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var ids = await db.TvSeries.AsNoTracking().OrderBy(x => x.TitleOriginal)
            .Select(x => x.Id).ToListAsync(ct);
        var updated = 0;
        var country = GetAutomaticCountryCode();

        for (var index = 0; index < ids.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            await using var rowDb = DatabaseBootstrapper.CreateContext();
            var series = await rowDb.TvSeries.Include(x => x.Seasons).ThenInclude(x => x.Episodes)
                .FirstOrDefaultAsync(x => x.Id == ids[index], ct);
            if (series is null) continue;
            progress?.Report($"TVmaze: {series.TitleLocalized ?? series.TitleOriginal} ({index + 1}/{ids.Count}) · {country}");

            try
            {
                var show = await ResolveShowAsync(series.TvmazeId, series.ImdbId, series.TitleOriginal,
                    series.ReleaseYear, ct);
                if (show is null)
                {
                    progress?.Report($"TVmaze match not found: {series.TitleOriginal}. Existing TMDB dates were kept.");
                    continue;
                }

                var duplicateMapping = await rowDb.TvSeries.AsNoTracking()
                    .AnyAsync(x => x.Id != series.Id && x.TvmazeId == show.Id, ct);
                if (duplicateMapping)
                {
                    progress?.Report($"TVmaze show {show.Id} is already linked to another library series; skipped {series.TitleOriginal}.");
                    continue;
                }

                series.TvmazeId = show.Id;
                series.TvmazeUrl = show.Url;
                series.TvmazeNetworkName = show.NetworkName;
                series.TvmazeWebChannelName = show.WebChannelName;
                series.TvmazeCountryCode = country;
                series.TvmazeTimeZone = show.TimeZone;
                series.TvmazeScheduleUpdatedUtc = DateTime.UtcNow;

                var episodeRows = series.Seasons.SelectMany(season => season.Episodes
                    .Select(episode => new { season.SeasonNumber, Episode = episode })).ToList();
                var lookup = episodeRows.ToDictionary(x => (x.SeasonNumber, x.Episode.EpisodeNumber), x => x.Episode);
                var changed = 0;
                foreach (var remote in show.Episodes)
                {
                    if (!remote.Season.HasValue || !remote.Number.HasValue || remote.Number.Value <= 0) continue;
                    if (!lookup.TryGetValue((remote.Season.Value, remote.Number.Value), out var episode)) continue;

                    episode.TvmazeEpisodeId = remote.Id;
                    episode.TvmazeEpisodeUrl = remote.Url;
                    episode.AirTime = remote.AirTime;
                    episode.AirStampUtc = remote.AirStamp?.UtcDateTime;
                    episode.AirTimeZone = show.TimeZone;
                    episode.AiringCountryCode = First(show.NetworkCountryCode, show.WebChannelCountryCode);
                    episode.AiringNetworkName = show.NetworkName;
                    episode.AiringWebChannelName = show.WebChannelName;
                    if (DateTime.TryParse(remote.AirDate, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date))
                        episode.AirDate = date.Date;
                    else if (remote.AirStamp.HasValue)
                        episode.AirDate = remote.AirStamp.Value.ToLocalTime().Date;
                    if (remote.Runtime is > 0) episode.RuntimeMinutes = remote.Runtime;
                    changed++;
                }

                await rowDb.SaveChangesAsync(ct);
                updated++;
                progress?.Report($"Updated {changed} matched episode(s): {series.TitleLocalized ?? series.TitleOriginal}.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                progress?.Report($"TVmaze could not update {series.TitleLocalized ?? series.TitleOriginal}: {ex.Message}. TMDB metadata was preserved.");
            }
        }
        return updated;
    }

    private static async Task<TvMazeShow?> ResolveShowAsync(
        int? knownTvMazeId, string? imdbId, string title, int? releaseYear, CancellationToken ct)
    {
        if (knownTvMazeId is > 0)
        {
            var known = await GetShowAsync($"shows/{knownTvMazeId.Value}", ct);
            if (known is not null) return known;
        }

        if (!string.IsNullOrWhiteSpace(imdbId))
        {
            var exact = await GetShowAsync($"lookup/shows?imdb={Uri.EscapeDataString(imdbId)}", ct);
            if (exact is not null) return exact;
        }

        if (string.IsNullOrWhiteSpace(title)) return null;
        using var response = await SendAsync($"search/shows?q={Uri.EscapeDataString(title)}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

        var normalized = Normalize(title);
        var candidates = doc.RootElement.EnumerateArray()
            .Select(x => Get(x, "show"))
            .Where(x => x.ValueKind == JsonValueKind.Object)
            .Select(ParseShowHeader)
            .Where(x => Normalize(x.Name) == normalized)
            .Where(x => !releaseYear.HasValue || !x.PremieredYear.HasValue || x.PremieredYear == releaseYear)
            .OrderByDescending(x => releaseYear.HasValue && x.PremieredYear == releaseYear)
            .ToList();
        var selected = candidates.FirstOrDefault();
        if (selected is null || candidates.Count != 1)
            return null; // Ambiguous title match: do not attach the wrong show's schedule.

        return await GetShowAsync($"shows/{selected.Id}", ct);
    }

    private static async Task<TvMazeShow?> GetShowAsync(string path, CancellationToken ct)
    {
        using var response = await SendAsync(path, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = doc.RootElement;
        var id = Int(root, "id");
        if (id <= 0) return null;

        var network = Get(root, "network");
        var web = Get(root, "webChannel");
        var networkCountry = String(Get(network, "country"), "code");
        var webCountry = String(Get(web, "country"), "code");
        var schedule = Get(root, "schedule");
        var timeZone = String(schedule, "timezone") ??
                       String(Get(network, "country"), "timezone") ??
                       TimeZoneInfo.Local.Id;

        using var episodesResponse = await SendAsync($"shows/{id}/episodes?specials=1", ct);
        episodesResponse.EnsureSuccessStatusCode();
        await using var episodesStream = await episodesResponse.Content.ReadAsStreamAsync(ct);
        using var episodesDoc = await JsonDocument.ParseAsync(episodesStream, cancellationToken: ct);
        List<TvMazeEpisode> episodes = episodesDoc.RootElement.ValueKind == JsonValueKind.Array
            ? episodesDoc.RootElement.EnumerateArray().Select(ParseEpisode).Where(x => x.Id > 0).ToList()
            : new List<TvMazeEpisode>();

        return new TvMazeShow(id, String(root, "url"), String(root, "name") ?? "",
            String(network, "name"), String(web, "name"), networkCountry, webCountry,
            timeZone, episodes);
    }

    private static async Task<HttpResponseMessage> SendAsync(string path, CancellationToken ct)
    {
        await RequestGate.WaitAsync(ct);
        try
        {
            var wait = TimeSpan.FromMilliseconds(550) - (DateTime.UtcNow - _lastRequestUtc);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            for (var attempt = 0; ; attempt++)
            {
                var response = await Http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, ct);
                _lastRequestUtc = DateTime.UtcNow;
                if (response.StatusCode != (HttpStatusCode)429 || attempt >= 2) return response;
                var retry = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5);
                response.Dispose();
                await Task.Delay(retry < TimeSpan.FromSeconds(2) ? TimeSpan.FromSeconds(2) : retry, ct);
            }
        }
        finally { RequestGate.Release(); }
    }

    private static TvMazeHeader ParseShowHeader(JsonElement root)
    {
        var premiered = String(root, "premiered");
        return new TvMazeHeader(Int(root, "id"), String(root, "name") ?? "",
            DateTime.TryParse(premiered, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date.Year : null);
    }

    private static TvMazeEpisode ParseEpisode(JsonElement root)
    {
        DateTimeOffset? stamp = null;
        var stampText = String(root, "airstamp");
        if (DateTimeOffset.TryParse(stampText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            stamp = parsed;
        return new TvMazeEpisode(Int(root, "id"), IntNullable(root, "season"), IntNullable(root, "number"),
            String(root, "url"), String(root, "airdate"), String(root, "airtime"), stamp, IntNullable(root, "runtime"));
    }

    private static string Normalize(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    private static JsonElement Get(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;
    private static string? String(JsonElement e, string name) => Get(e, name).ValueKind == JsonValueKind.String ? Get(e, name).GetString() : null;
    private static int Int(JsonElement e, string name) => IntNullable(e, name) ?? 0;
    private static int? IntNullable(JsonElement e, string name) => Get(e, name).ValueKind == JsonValueKind.Number && Get(e, name).TryGetInt32(out var n) ? n : null;
    private static string? First(params string?[] values) => values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));

    private sealed record TvMazeHeader(int Id, string Name, int? PremieredYear);
    private sealed record TvMazeEpisode(int Id, int? Season, int? Number, string? Url, string? AirDate,
        string? AirTime, DateTimeOffset? AirStamp, int? Runtime);
    private sealed record TvMazeShow(int Id, string? Url, string Name, string? NetworkName,
        string? WebChannelName, string? NetworkCountryCode, string? WebChannelCountryCode,
        string TimeZone, List<TvMazeEpisode> Episodes);
}
