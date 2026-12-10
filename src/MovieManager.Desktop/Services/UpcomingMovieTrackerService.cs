using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Settings.Services;

namespace MovieManager.Desktop.Services;

public sealed record UpcomingMovieRow(int TmdbId, string Title, DateTime? ReleaseDate,
    string RegionCode, string Status, string? Overview, string? PosterPath);

public sealed class UpcomingMovieTrackerService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };

    public async Task<int> RefreshFromTmdbAsync(string regionCode = "US", CancellationToken ct = default)
    {
        var settings = await new SettingsService().LoadAsync(ct);
        if (string.IsNullOrWhiteSpace(settings.TmdbApiKey))
            throw new InvalidOperationException("Configure the TMDB API key in Settings first.");
        var region = string.IsNullOrWhiteSpace(regionCode) ? "US" : regionCode.Trim().ToUpperInvariant();
        var url = "https://api.themoviedb.org/3/movie/upcoming?api_key=" +
            Uri.EscapeDataString(settings.TmdbApiKey) + "&region=" + Uri.EscapeDataString(region) + "&page=1";
        using var response = await Http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!document.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("TMDB upcoming response did not contain a results array.");

        await using var db = DatabaseBootstrapper.CreateContext();
        var count = 0;
        foreach (var item in results.EnumerateArray())
        {
            var tmdbId = item.TryGetProperty("id", out var id) && id.TryGetInt32(out var parsedId) ? parsedId : 0;
            if (tmdbId <= 0) continue;
            var title = Read(item, "title");
            if (string.IsNullOrWhiteSpace(title)) continue;
            var releaseText = Read(item, "release_date");
            DateTime? release = DateTime.TryParseExact(releaseText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date) ? date : null;
            var row = await db.UpcomingMovieRecords.FirstOrDefaultAsync(x => x.TmdbId == tmdbId && x.RegionCode == region, ct);
            if (row is null)
            {
                row = new UpcomingMovieRecord { TmdbId = tmdbId, RegionCode = region };
                db.UpcomingMovieRecords.Add(row);
            }
            row.Title = title;
            row.OriginalTitle = Read(item, "original_title") ?? title;
            row.Overview = Read(item, "overview");
            row.ReleaseDate = release;
            row.PosterPath = Read(item, "poster_path");
            row.Status = release.HasValue && release.Value.Date < DateTime.UtcNow.Date ? "Released" : "Upcoming";
            row.LastSyncedUtc = DateTime.UtcNow;
            count++;
        }
        await db.SaveChangesAsync(ct);
        return count;
    }

    public async Task<IReadOnlyList<UpcomingMovieRow>> GetUpcomingAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.UpcomingMovieRecords.AsNoTracking()
            .OrderBy(x => x.ReleaseDate == null).ThenBy(x => x.ReleaseDate).ThenBy(x => x.Title)
            .Select(x => new UpcomingMovieRow(x.TmdbId, x.Title, x.ReleaseDate, x.RegionCode, x.Status, x.Overview, x.PosterPath))
            .Take(1000).ToListAsync(ct);
    }

    private static string? Read(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
}
