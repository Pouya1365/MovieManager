using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Settings.Services;

namespace MovieManager.Modules.Movies.Services;

/// <summary>
/// Official TMDB sagas are global metadata, distinct from profile-based playlists.
/// Local membership can be browsed offline. TMDB parts are an optional online extension.
/// </summary>
public sealed class MovieSagaCollectionBrowserService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };

    public sealed record SagaCard(int Id, int TmdbId, string Name, string EnglishName,
        string? PosterUri, int LocalMovieCount);

    public sealed record SagaMovieCard(int? LocalMovieId, int? TmdbId, string Title,
        string? Year, string? PosterUri, string Availability, int Position)
    {
        public bool IsInLibrary => LocalMovieId.HasValue;
    }

    public sealed record SagaDetails(string Name, string EnglishName, string Description,
        string? PosterUri, string? BackdropUri, int TmdbId,
        IReadOnlyList<SagaMovieCard> Movies, bool HasOfficialParts);

    public static string? DisplayImage(string? source, string size = "w500")
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        source = source.Trim();
        if (File.Exists(source)) return Path.GetFullPath(source);
        if (source.StartsWith("/", StringComparison.Ordinal) &&
            System.Text.RegularExpressions.Regex.IsMatch(source, @"^/[\w-]+\.(jpg|jpeg|png|webp)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return $"https://image.tmdb.org/t/p/{size}{source}";
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
            uri.Host.Equals("image.tmdb.org", StringComparison.OrdinalIgnoreCase))
            return source;
        return null;
    }

    public async Task<IReadOnlyList<SagaCard>> GetCollectionsAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var collections = await db.MovieSagaCollections.AsNoTracking()
            .OrderBy(x => x.NameEnglish)
            .Select(x => new { x.Id, x.TmdbId, x.NameEnglish, x.NamePersian, x.PosterPath })
            .ToListAsync(ct);
        var counts = await db.MovieSagaCollectionItems.AsNoTracking()
            .GroupBy(x => x.MovieSagaCollectionId)
            .Select(x => new { Id = x.Key, Count = x.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        return collections.Select(x => new SagaCard(x.Id, x.TmdbId,
            string.IsNullOrWhiteSpace(x.NamePersian) ? x.NameEnglish : x.NamePersian,
            x.NameEnglish, DisplayImage(x.PosterPath), counts.GetValueOrDefault(x.Id))).ToArray();
    }

    public async Task<SagaDetails> GetDetailsAsync(int collectionId, bool fetchTmdb,
        CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var collection = await db.MovieSagaCollections.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == collectionId, ct)
            ?? throw new InvalidOperationException("کالکشن در دیتابیس پیدا نشد.");
        var links = await (from link in db.MovieSagaCollectionItems.AsNoTracking()
                           join movie in db.Movies.AsNoTracking() on link.MovieId equals movie.Id
                           where link.MovieSagaCollectionId == collectionId
                           orderby link.SortOrder
                           select new { movie.Id, movie.TmdbId, movie.TitleOriginal,
                               movie.TitleLocalized, movie.ReleaseYear, movie.PosterPath,
                               link.SortOrder }).ToListAsync(ct);

        var items = links.Select(x => new SagaMovieCard(x.Id, x.TmdbId,
            string.IsNullOrWhiteSpace(x.TitleLocalized) ? x.TitleOriginal : x.TitleLocalized,
            x.ReleaseYear?.ToString(CultureInfo.InvariantCulture), DisplayImage(x.PosterPath),
            "در کتابخانه", x.SortOrder)).ToList();
        var hasOfficialParts = false;

        if (fetchTmdb)
        {
            var apiKey = (await new SettingsService().LoadAsync(ct)).TmdbApiKey?.Trim();
            if (string.IsNullOrWhiteSpace(apiKey))
                apiKey = Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY")?.Trim();
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("برای نمایش تمام فیلم‌های کالکشن، کلید TMDB را در Settings > Providers تنظیم کنید. فیلم‌های ذخیره‌شده بدون اینترنت قابل مشاهده‌اند.");

            using var response = await Http.GetAsync(
                $"https://api.themoviedb.org/3/collection/{collection.TmdbId}?api_key={Uri.EscapeDataString(apiKey)}&language=en-US",
                ct);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(input, cancellationToken: ct);
            if (doc.RootElement.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
            {
                hasOfficialParts = true;
                var entries = parts.EnumerateArray()
                    .Select((part, index) => new
                    {
                        TmdbId = TryInt(part, "id"),
                        Title = TryString(part, "title") ?? TryString(part, "original_title") ?? "بدون عنوان",
                        Year = TryString(part, "release_date"),
                        Poster = DisplayImage(TryString(part, "poster_path")),
                        Position = index
                    })
                    .Where(x => x.TmdbId is > 0).ToArray();
                var ids = entries.Select(x => x.TmdbId!.Value).Distinct().ToArray();
                var registered = await db.Movies.AsNoTracking()
                    .Where(x => x.TmdbId.HasValue && ids.Contains(x.TmdbId.Value))
                    .Select(x => new { x.Id, x.TmdbId, x.TitleOriginal, x.TitleLocalized,
                        x.PosterPath, x.ReleaseYear }).ToListAsync(ct);
                var localByTmdbId = registered.GroupBy(x => x.TmdbId!.Value)
                    .ToDictionary(x => x.Key, x => x.First());

                // An already-imported movie belonging to the official set should also
                // be linked for offline browsing. Do not create stub Movie records.
                var linkedIds = links.Select(x => x.Id).ToHashSet();
                foreach (var entry in entries)
                {
                    if (!localByTmdbId.TryGetValue(entry.TmdbId!.Value, out var movie) ||
                        !linkedIds.Add(movie.Id)) continue;
                    db.MovieSagaCollectionItems.Add(new MovieManager.Core.Entities.MovieSagaCollectionItem
                    {
                        MovieSagaCollectionId = collection.Id,
                        MovieId = movie.Id,
                        SortOrder = entry.Position
                    });
                }
                await db.SaveChangesAsync(ct);
                items = entries.Select(entry =>
                {
                    if (localByTmdbId.TryGetValue(entry.TmdbId!.Value, out var movie))
                        return new SagaMovieCard(movie.Id, entry.TmdbId,
                            string.IsNullOrWhiteSpace(movie.TitleLocalized) ? movie.TitleOriginal : movie.TitleLocalized,
                            movie.ReleaseYear?.ToString(CultureInfo.InvariantCulture),
                            DisplayImage(movie.PosterPath) ?? entry.Poster, "در کتابخانه", entry.Position);
                    var year = entry.Year?.Length >= 4 ? entry.Year[..4] : null;
                    return new SagaMovieCard(null, entry.TmdbId, entry.Title, year,
                        entry.Poster, "در کتابخانه نیست", entry.Position);
                }).ToList();

                // Preserve entries linked locally even if TMDB removes a part.
                var foundLocalIds = items.Where(x => x.LocalMovieId.HasValue)
                    .Select(x => x.LocalMovieId!.Value).ToHashSet();
                items.AddRange(links.Where(x => !foundLocalIds.Contains(x.Id))
                    .Select(x => new SagaMovieCard(x.Id, x.TmdbId,
                        string.IsNullOrWhiteSpace(x.TitleLocalized) ? x.TitleOriginal : x.TitleLocalized,
                        x.ReleaseYear?.ToString(CultureInfo.InvariantCulture), DisplayImage(x.PosterPath),
                        "در کتابخانه (ارتباط قدیمی)", 10000 + x.SortOrder)));
            }
        }

        return new SagaDetails(
            string.IsNullOrWhiteSpace(collection.NamePersian) ? collection.NameEnglish : collection.NamePersian,
            collection.NameEnglish,
            !string.IsNullOrWhiteSpace(collection.OverviewPersian) ? collection.OverviewPersian :
                collection.OverviewEnglish ?? "",
            DisplayImage(collection.PosterPath), DisplayImage(collection.BackdropPath, "w1280"),
            collection.TmdbId, items.OrderBy(x => x.Position).ToArray(), hasOfficialParts);
    }

    public async Task<IReadOnlyList<int>> FindMoviesNeedingSyncAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movieIds = await db.Movies.AsNoTracking()
            .Where(x => x.TmdbId.HasValue && x.TmdbId > 0)
            .Select(x => x.Id).ToListAsync(ct);
        var linkedIds = await db.MovieSagaCollectionItems.AsNoTracking()
            .Select(x => x.MovieId).Distinct().ToListAsync(ct);
        var linked = linkedIds.ToHashSet();
        var repair = movieIds.Where(x => !linked.Contains(x)).ToHashSet();
        // Also recover the artwork of previously imported collections whose paths
        // still contain TMDB relative URLs or whose local files were removed.
        var collectionLinks = await db.MovieSagaCollectionItems.AsNoTracking()
            .Select(x => new { x.MovieId, x.MovieSagaCollectionId }).ToListAsync(ct);
        var collections = await db.MovieSagaCollections.AsNoTracking()
            .Select(x => new { x.Id, x.PosterPath, x.BackdropPath }).ToListAsync(ct);
        foreach (var collection in collections)
        {
            if (File.Exists(collection.PosterPath) && File.Exists(collection.BackdropPath)) continue;
            var representative = collectionLinks.FirstOrDefault(x => x.MovieSagaCollectionId == collection.Id);
            if (representative is not null) repair.Add(representative.MovieId);
        }
        return repair.OrderBy(x => x).ToArray();
    }

    private static string? TryString(JsonElement obj, string field) =>
        obj.TryGetProperty(field, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString() : null;

    private static int? TryInt(JsonElement obj, string field) =>
        obj.TryGetProperty(field, out var element) && element.TryGetInt32(out var value) ? value : null;
}
