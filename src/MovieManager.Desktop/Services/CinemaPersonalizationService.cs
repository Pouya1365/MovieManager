using System.IO;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Profiles.Services;

namespace MovieManager.Desktop.Services;

public sealed class DashboardWidgetPreferences
{
    public bool ShowOverview { get; set; } = true;
    public bool ShowStorageHealth { get; set; } = true;
    public bool ShowLibraryAttention { get; set; } = true;
    public bool ShowUpcoming { get; set; } = true;
    public bool ShowShortcuts { get; set; } = true;
    public bool ShowPersonalSummary { get; set; } = true;
    public bool ShowRecommendations { get; set; } = true;
    public List<string> SectionOrder { get; set; } = ["Overview", "Storage", "Upcoming", "Recommendations"];
    public string CardSize { get; set; } = "Normal";
    public List<string> OverviewCardOrder { get; set; } = ["Collection", "Series", "WatchTime", "Storage"];
    public Dictionary<string, double> CardWidths { get; set; } = new();
}

public sealed class CinemaPlaylist
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "My playlist";
    public List<CinemaPlaylistEntry> Entries { get; set; } = [];
    public int ResumeIndex { get; set; }
    public bool HasResumePoint { get; set; }
    public List<int> QueueOrderMovieIds { get; set; } = [];
    public DateTime? LastPlaybackUtc { get; set; }
}

public sealed class CinemaPlaylistEntry
{
    public int MovieId { get; set; }
    public string Title { get; set; } = "";
    public int? Year { get; set; }
    public int SortOrder { get; set; }
    public string? PosterPath { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public System.Windows.Media.ImageSource? PosterImage { get; set; }
}

public sealed class CinemaPersonalizationService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static string RootPath => Path.Combine(DatabaseBootstrapper.DataDirectory, "Personalization");
    private static string DashboardPath(int profileId) => Path.Combine(RootPath, $"dashboard-{profileId}.json");
    private static string PlaylistPath(int profileId) => Path.Combine(RootPath, $"playlists-{profileId}.json");
    private static string DashboardPresetsPath(int profileId) => Path.Combine(RootPath, $"dashboard-presets-{profileId}.json");

    public async Task<DashboardWidgetPreferences> LoadDashboardAsync(int profileId, CancellationToken ct = default)
    {
        Directory.CreateDirectory(RootPath);
        var path = DashboardPath(profileId);
        if (!File.Exists(path)) return new DashboardWidgetPreferences();
        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<DashboardWidgetPreferences>(stream, JsonOptions, ct)
                ?? new DashboardWidgetPreferences();
        }
        catch (JsonException) { return new DashboardWidgetPreferences(); }
    }

    public async Task SaveDashboardAsync(int profileId, DashboardWidgetPreferences preferences, CancellationToken ct = default)
    {
        Directory.CreateDirectory(RootPath);
        var path = DashboardPath(profileId);
        var temp = path + ".tmp";
        await using (var stream = File.Create(temp))
            await JsonSerializer.SerializeAsync(stream, preferences, JsonOptions, ct);
        File.Move(temp, path, true);
    }

    public async Task<Dictionary<string, DashboardWidgetPreferences>> LoadDashboardPresetsAsync(
        int profileId, CancellationToken ct = default)
    {
        Directory.CreateDirectory(RootPath);
        var path = DashboardPresetsPath(profileId);
        if (!File.Exists(path)) return [];
        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<Dictionary<string, DashboardWidgetPreferences>>(
                stream, JsonOptions, ct) ?? [];
        }
        catch (JsonException) { return []; }
    }

    public async Task SaveDashboardPresetAsync(int profileId, string name,
        DashboardWidgetPreferences preferences, CancellationToken ct = default)
    {
        var safeName = (name ?? "").Trim();
        if (safeName.Length is < 2 or > 40 || safeName.Any(char.IsControl))
            throw new ArgumentException("Preset name must contain 2–40 visible characters.", nameof(name));
        var presets = await LoadDashboardPresetsAsync(profileId, ct);
        presets[safeName] = JsonSerializer.Deserialize<DashboardWidgetPreferences>(
            JsonSerializer.Serialize(preferences, JsonOptions), JsonOptions) ?? new DashboardWidgetPreferences();
        var path = DashboardPresetsPath(profileId);
        var temp = path + ".tmp";
        await using (var stream = File.Create(temp))
            await JsonSerializer.SerializeAsync(stream, presets, JsonOptions, ct);
        File.Move(temp, path, true);
    }

    public async Task<List<CinemaPlaylist>> LoadPlaylistsAsync(int profileId, CancellationToken ct = default)
    {
        Directory.CreateDirectory(RootPath);
        var path = PlaylistPath(profileId);
        if (!File.Exists(path)) return [];
        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<List<CinemaPlaylist>>(stream, JsonOptions, ct) ?? [];
        }
        catch (JsonException) { return []; }
    }

    public async Task SavePlaylistsAsync(int profileId, List<CinemaPlaylist> playlists, CancellationToken ct = default)
    {
        Directory.CreateDirectory(RootPath);
        var path = PlaylistPath(profileId);
        var temp = path + ".tmp";
        await using (var stream = File.Create(temp))
            await JsonSerializer.SerializeAsync(stream, playlists, JsonOptions, ct);
        File.Move(temp, path, true);
    }

    public async Task<List<CinemaPlaylistEntry>> SearchMoviesAsync(string query, CancellationToken ct = default)
    {
        var term = query.Trim();
        if (term.Length < 2) return [];
        await using var db = DatabaseBootstrapper.CreateContext();
        var movies = db.Movies.AsNoTracking()
            .Where(x => (x.TitleLocalized != null && x.TitleLocalized.Contains(term)) ||
                        x.TitleOriginal.Contains(term));
        if (int.TryParse(term, out var year))
            movies = db.Movies.AsNoTracking().Where(x =>
                ((x.TitleLocalized != null && x.TitleLocalized.Contains(term)) || x.TitleOriginal.Contains(term)) ||
                x.ReleaseYear == year);
        return await movies
            .OrderBy(x => x.TitleLocalized ?? x.TitleOriginal)
            .Take(40)
            .Select(x => new CinemaPlaylistEntry
            {
                MovieId = x.Id, Title = x.TitleLocalized ?? x.TitleOriginal,
                Year = x.ReleaseYear, PosterPath = x.PosterPath
            })
            .ToListAsync(ct);
    }

    public async Task<List<CinemaPlaylistEntry>> BuildSmartQueueAsync(string? genre, double? minimumRating,
        int? maximumRuntime, int limit = 25, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var query = db.Movies.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(genre))
            query = query.Where(x => x.GenreLinks.Any(link => link.Genre!.NameEnglish.Contains(genre.Trim())));
        if (minimumRating.HasValue)
            query = query.Where(x => (x.ImdbRating ?? x.TmdbRating ?? 0) >= minimumRating.Value);
        if (maximumRuntime.HasValue && maximumRuntime.Value > 0)
            query = query.Where(x => x.RuntimeMinutes.HasValue && x.RuntimeMinutes.Value <= maximumRuntime.Value);
        return await query.OrderByDescending(x => x.PersonalRating ?? x.ImdbRating ?? x.TmdbRating ?? 0)
            .ThenBy(x => x.TitleLocalized ?? x.TitleOriginal).Take(Math.Clamp(limit, 1, 100))
            .Select(x => new CinemaPlaylistEntry
            {
                MovieId = x.Id, Title = x.TitleLocalized ?? x.TitleOriginal, Year = x.ReleaseYear,
                PosterPath = x.PosterPath
            }).ToListAsync(ct);
    }

    private sealed class MovieLookup { public string Title { get; set; } = ""; public int? Year { get; set; } public string? PosterPath { get; set; } }

    public async Task<(string Title, int? Year, string? PosterPath)?> FindMovieAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var result = await db.Movies.AsNoTracking()
            .Where(x => x.Id == movieId)
            .Select(x => new MovieLookup { Title = x.TitleLocalized ?? x.TitleOriginal, Year = x.ReleaseYear, PosterPath = x.PosterPath })
            .FirstOrDefaultAsync(ct);
        return result is null ? null : (result.Title, result.Year, result.PosterPath);
    }
}
