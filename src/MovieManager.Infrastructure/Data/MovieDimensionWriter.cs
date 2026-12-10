using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;

namespace MovieManager.Infrastructure.Data;

/// <summary>
/// Saves lookup FKs for both Movie and TvSeries. Compatibility properties are [NotMapped],
/// so EVERY caller (metadata, editing, sync, import) uses the same transactional link writer.
/// Only explicitly touched fields are changed: importing a title cannot erase genres.
/// </summary>
internal static class MovieDimensionWriter
{
    internal sealed record Change(CatalogItem Item, bool Genres, bool Language, bool Countries,
        bool AgeRating, bool WatchStatus);

    internal static IReadOnlyList<Change> Capture(MovieManagerDbContext db)
    {
        db.ChangeTracker.DetectChanges();
        return db.ChangeTracker.Entries<CatalogItem>()
            .Where(e => e.State != EntityState.Deleted && e.State != EntityState.Detached)
            .Select(e => e.Entity)
            .Where(item => item.HasAttributeEdits || db.Entry(item).State == EntityState.Added || item is Movie { WatchStatusTouched: true } ||
                item is TvSeries { WatchStatusTouched: true })
            .Select(item => new Change(item, item.AttributeTouched(nameof(CatalogItem.GenresJson)),
                item.AttributeTouched(nameof(CatalogItem.OriginalLanguage)),
                item.AttributeTouched(nameof(CatalogItem.CountryCodes)),
                item.AttributeTouched(nameof(CatalogItem.AgeRating)),
                db.Entry(item).State == EntityState.Added || item is Movie { WatchStatusTouched: true } || item is TvSeries { WatchStatusTouched: true }))
            .ToArray();
    }

    private static string[] Genres(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];
            return document.RootElement.EnumerateArray()
                .Select(element => element.ValueKind == JsonValueKind.String ? element.GetString() :
                    element.ValueKind == JsonValueKind.Object && element.TryGetProperty("name", out var name) ? name.GetString() : null)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (JsonException) { return []; }
    }

    private static IEnumerable<(string Sql, object[] Args)> Commands(Change x)
    {
        var id = x.Item.Id;
        var series = x.Item is TvSeries;
        var genreLink = series ? "SeriesGenreLinks" : "MovieGenreLinks";
        var countryLink = series ? "SeriesCountryLinks" : "MovieCountryLinks";
        var languageLink = series ? "SeriesLanguageLinks" : "MovieLanguageLinks";
        var ageLink = series ? "SeriesAgeRatingLinks" : "MovieAgeRatingLinks";
        var statusLink = series ? "SeriesWatchStatusLinks" : "MovieWatchStatusLinks";
        var idCol = series ? "TvSeriesId" : "MovieId";
        // Only table/column names from hard-coded constants are interpolated in these statements.
        // Values are always passed via ExecuteSqlInterpolated's parameterized SQL.
        if (x.Genres)
        {
            yield return ($"DELETE FROM [{genreLink}] WHERE [{idCol}]=@p0;", [id]);
            foreach (var genre in Genres(x.Item.GenresJson))
            {
                yield return ("INSERT INTO MovieGenres(NameEnglish) SELECT @p0 WHERE NOT EXISTS (SELECT 1 FROM MovieGenres WHERE NameEnglish=@p0 COLLATE NOCASE);", [genre]);
                yield return ($"INSERT OR IGNORE INTO [{genreLink}]([{idCol}],MovieGenreId) SELECT @p0,Id FROM MovieGenres WHERE NameEnglish=@p1 COLLATE NOCASE LIMIT 1;", [id, genre]);
            }
        }
        if (x.Countries)
        {
            yield return ($"DELETE FROM [{countryLink}] WHERE [{idCol}]=@p0;", [id]);
            var codes = (x.Item.CountryCodes ?? "").Split([',', ';', '|', ' ', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(v => v.ToUpperInvariant()).Where(v => System.Text.RegularExpressions.Regex.IsMatch(v, "^[A-Z]{2}$"))
                .Distinct(StringComparer.Ordinal);
            foreach (var code in codes)
            {
                yield return ("INSERT OR IGNORE INTO ProductionCountries(IsoCode,NameEnglish) VALUES(@p0,@p0);", [code]);
                yield return ($"INSERT OR IGNORE INTO [{countryLink}]([{idCol}],CountryCode) VALUES(@p0,@p1);", [id,code]);
            }
        }
        if (x.Language)
        {
            // Spoken languages may include secondary tracks; only the ORIGINAL language flag changes.
            yield return ($"UPDATE [{languageLink}] SET IsOriginal=0 WHERE [{idCol}]=@p0;", [id]);
            var code = x.Item.OriginalLanguage?.Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(code) && System.Text.RegularExpressions.Regex.IsMatch(code, "^[a-z]{2,3}$"))
            {
                yield return ("INSERT OR IGNORE INTO SpokenLanguages(IsoCode,NameEnglish) VALUES(@p0,@p0);", [code]);
                yield return ($"INSERT OR IGNORE INTO [{languageLink}]([{idCol}],LanguageCode,IsOriginal) VALUES(@p0,@p1,1);", [id,code]);
                yield return ($"UPDATE [{languageLink}] SET IsOriginal=1 WHERE [{idCol}]=@p0 AND LanguageCode=@p1;", [id,code]);
            }
        }
        if (x.AgeRating)
        {
            yield return ($"DELETE FROM [{ageLink}] WHERE [{idCol}]=@p0;", [id]);
            var code = x.Item.AgeRating?.Trim();
            if (!string.IsNullOrWhiteSpace(code))
            {
                yield return ("INSERT OR IGNORE INTO MovieAgeRatingDefinitions(Code) VALUES(@p0);", [code]);
                yield return ($"INSERT INTO [{ageLink}]([{idCol}],MovieAgeRatingDefinitionId) SELECT @p0,Id FROM MovieAgeRatingDefinitions WHERE Code=@p1 LIMIT 1;", [id,code]);
            }
        }
        if (x.WatchStatus)
        {
            yield return ($"DELETE FROM [{statusLink}] WHERE [{idCol}]=@p0;", [id]);
            var code = (x.Item is Movie m ? m.WatchStatus : ((TvSeries)x.Item).WatchStatus).Trim();
            if (!string.IsNullOrEmpty(code))
            {
                yield return ("INSERT OR IGNORE INTO MovieWatchStatusDefinitions(Code) VALUES(@p0);", [code]);
                yield return ($"INSERT INTO [{statusLink}]([{idCol}],MovieWatchStatusDefinitionId) SELECT @p0,Id FROM MovieWatchStatusDefinitions WHERE Code=@p1 LIMIT 1;", [id,code]);
            }
        }
    }

    private static void Confirm(Change change)
    {
        change.Item.ClearAttributeEdits();
        if (change.Item is Movie movie) movie.ClearWatchStatusEdit();
        if (change.Item is TvSeries series) series.ClearWatchStatusEdit();
    }

    internal static void Write(MovieManagerDbContext db, IReadOnlyList<Change> changes)
    {
        foreach (var item in changes)
        {
            foreach (var command in Commands(item)) db.Database.ExecuteSqlRaw(command.Sql, command.Args);
            Confirm(item);
        }
    }
    internal static async Task WriteAsync(MovieManagerDbContext db, IReadOnlyList<Change> changes, CancellationToken ct)
    {
        foreach (var item in changes)
        {
            foreach (var command in Commands(item))
                await db.Database.ExecuteSqlRawAsync(command.Sql, command.Args, ct).ConfigureAwait(false);
            Confirm(item);
        }
    }
}
