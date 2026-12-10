using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Services;

public sealed class MetadataReviewService
{
    private static readonly (string Key, string Label)[] Fields =
    [
        ("TitleOriginal", "Original title"),
        ("TitleLocalized", "عنوان فارسی"),
        ("OverviewOriginal", "Original overview"),
        ("OverviewLocalized", "خلاصه فارسی"),
        ("ReleaseYear", "Release year"),
        ("RuntimeMinutes", "Runtime (minutes)"),
        ("GenresJson", "Genres"),
        ("AgeRating", "Age rating"),
        ("ImdbRating", "IMDb rating"),
        ("TmdbRating", "TMDB rating"),
        ("RottenTomatoesCriticScore", "Rotten Tomatoes — Critics"),
        ("RottenTomatoesAudienceScore", "Rotten Tomatoes — Audience")
    ];

    public async Task<IReadOnlyList<MetadataMovieChoice>> GetMoviesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.Movies.AsNoTracking()
            .OrderBy(x => x.TitleOriginal)
            .Select(x => new MetadataMovieChoice(x.Id,
                x.TitleLocalized == null || x.TitleLocalized == "" ? x.TitleOriginal : x.TitleLocalized))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<MetadataReviewRow>> GetComparisonAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movie = await db.Movies.AsNoTracking().FirstOrDefaultAsync(x => x.Id == movieId, ct)
            ?? throw new KeyNotFoundException("Movie not found.");

        var records = await db.MetadataRecords.AsNoTracking()
            .Where(x => x.CatalogType == "Movie" && x.CatalogItemId == movieId)
            .ToListAsync(ct);
        var locks = await db.MetadataFieldOverrides.AsNoTracking()
            .Where(x => x.CatalogType == "Movie" && x.CatalogItemId == movieId)
            .ToDictionaryAsync(x => x.FieldName, ct);

        var result = new List<MetadataReviewRow>();
        foreach (var (key, label) in Fields)
        {
            var tmdb = ProviderValue(records, "TMDB", key);
            var imdb = ProviderValue(records, "IMDb", key);
            var rt = ProviderValue(records, "RottenTomatoes", key);
            var current = CurrentValue(movie, key);
            locks.TryGetValue(key, out var locked);
            result.Add(new MetadataReviewRow
            {
                FieldName = key,
                DisplayName = label,
                CurrentValue = current,
                TmdbValue = tmdb,
                ImdbValue = imdb,
                RottenTomatoesValue = rt,
                ManualValue = current,
                SelectedSource = locked?.SourceProvider ?? "Keep current",
                IsLocked = locked is not null
            });
        }

        return result;
    }

    public async Task ApplyAsync(int movieId, MetadataReviewRow row, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movie = await db.Movies.FirstOrDefaultAsync(x => x.Id == movieId, ct)
            ?? throw new KeyNotFoundException("Movie not found.");

        var source = row.SelectedSource;
        if (source == "Keep current") return;
        if (source is not ("TMDB" or "IMDb" or "Rotten Tomatoes" or "Manual"))
            throw new InvalidOperationException("Unknown metadata source.");

        var newValue = row.ValueFor(source);
        if (source == "Manual" && string.IsNullOrWhiteSpace(newValue))
            throw new InvalidOperationException("Enter a value before applying a manual edit.");
        if (source != "Manual" && string.IsNullOrWhiteSpace(newValue))
            throw new InvalidOperationException($"No value is available from {source} for this field.");

        var oldValue = CurrentValue(movie, row.FieldName);
        ApplyMovieValue(movie, row.FieldName, newValue!);
        movie.UpdatedUtc = DateTime.UtcNow;

        var existing = await db.MetadataFieldOverrides.FirstOrDefaultAsync(x =>
            x.CatalogType == "Movie" && x.CatalogItemId == movieId && x.FieldName == row.FieldName, ct);
        if (existing is null)
        {
            existing = new MetadataFieldOverride
            {
                CatalogType = "Movie", CatalogItemId = movieId, FieldName = row.FieldName
            };
            db.MetadataFieldOverrides.Add(existing);
        }

        existing.Value = newValue!;
        existing.SourceProvider = source;
        existing.IsManual = source == "Manual";
        existing.UpdatedUtc = DateTime.UtcNow;

        db.MetadataChangeLogs.Add(new MetadataChangeLog
        {
            CatalogType = "Movie",
            CatalogItemId = movieId,
            FieldName = row.FieldName,
            OldValue = oldValue,
            NewValue = newValue,
            SourceProvider = source,
            ChangeType = source == "Manual" ? "ManualEdit" : "SourceSelection",
            ActorProfileId = AuditActorContext.ProfileId,
            ChangedUtc = DateTime.UtcNow
        });

        await db.SaveChangesAsync(ct);
    }

    public async Task ReleaseLockAsync(int movieId, string fieldName, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var existing = await db.MetadataFieldOverrides.FirstOrDefaultAsync(x =>
            x.CatalogType == "Movie" && x.CatalogItemId == movieId && x.FieldName == fieldName, ct);
        if (existing is null) return;

        db.MetadataFieldOverrides.Remove(existing);
        db.MetadataChangeLogs.Add(new MetadataChangeLog
        {
            CatalogType = "Movie", CatalogItemId = movieId, FieldName = fieldName,
            OldValue = existing.Value, NewValue = existing.Value,
            SourceProvider = existing.SourceProvider, ChangeType = "OverrideReleased",
            ActorProfileId = AuditActorContext.ProfileId,
            ChangedUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<MetadataHistoryRow>> GetHistoryAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.MetadataChangeLogs.AsNoTracking()
            .Where(x => x.CatalogType == "Movie" && x.CatalogItemId == movieId)
            .OrderByDescending(x => x.ChangedUtc)
            .Take(300)
            .Select(x => new MetadataHistoryRow(x.Id, x.FieldName, x.OldValue, x.NewValue,
                x.SourceProvider, x.ChangeType, x.ChangedUtc))
            .ToListAsync(ct);
    }

    public async Task RestoreHistoryEntryAsync(
        int movieId, MetadataHistoryRow history, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movie = await db.Movies.FirstOrDefaultAsync(x => x.Id == movieId, ct)
            ?? throw new KeyNotFoundException("Movie not found.");

        var oldCurrentValue = CurrentValue(movie, history.FieldName);
        if (history.OldValue is null)
            ApplyNullValue(movie, history.FieldName);
        else
            ApplyMovieValue(movie, history.FieldName, history.OldValue);
        movie.UpdatedUtc = DateTime.UtcNow;

        var protection = await db.MetadataFieldOverrides.FirstOrDefaultAsync(x =>
            x.CatalogType == "Movie" && x.CatalogItemId == movieId &&
            x.FieldName == history.FieldName, ct);
        if (protection is not null)
        {
            protection.Value = history.OldValue ?? "";
            protection.SourceProvider = "Restore";
            protection.IsManual = true;
            protection.UpdatedUtc = DateTime.UtcNow;
        }

        db.MetadataChangeLogs.Add(new MetadataChangeLog
        {
            CatalogType = "Movie",
            CatalogItemId = movieId,
            FieldName = history.FieldName,
            OldValue = oldCurrentValue,
            NewValue = history.OldValue,
            SourceProvider = "History restore",
            ChangeType = $"RestoreFromLog:{history.Id}",
            ActorProfileId = AuditActorContext.ProfileId,
            ChangedUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }

    private static string? ProviderValue(List<MetadataRecord> records, string provider, string field)
    {
        var aliases = field switch
        {
            "TitleOriginal" => new[] { "originalTitle", "original_title", "title", "name" },
            "TitleLocalized" => new[] { "title", "name" },
            "OverviewOriginal" => new[] { "overview", "description" },
            "OverviewLocalized" => new[] { "overview", "description" },
            "ReleaseYear" => new[] { "releaseDate", "release_date", "datePublished" },
            "RuntimeMinutes" => new[] { "runtimeMinutes", "runtime", "duration" },
            "GenresJson" => new[] { "genres" },
            "AgeRating" => new[] { "ageRating" },
            "ImdbRating" => new[] { "rating", "ratingValue" },
            "TmdbRating" => new[] { "rating", "vote_average" },
            "RottenTomatoesCriticScore" => new[] { "tomatometerScore" },
            "RottenTomatoesAudienceScore" => new[] { "audienceScore" },
            _ => Array.Empty<string>()
        };

        var providerRecords = records.Where(x =>
            x.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase));

        // TMDB is queried in both Persian and English. Keep localized and original
        // fields aligned with the matching language response when available.
        if (provider.Equals("TMDB", StringComparison.OrdinalIgnoreCase))
        {
            if (field is "TitleLocalized" or "OverviewLocalized")
                providerRecords = providerRecords.Where(x => x.ProviderItemId.EndsWith(":fa-IR", StringComparison.OrdinalIgnoreCase));
            else if (field is "TitleOriginal" or "OverviewOriginal")
                providerRecords = providerRecords.Where(x => x.ProviderItemId.EndsWith(":en-US", StringComparison.OrdinalIgnoreCase));
        }

        var match = providerRecords.Where(x =>
                aliases.Contains(x.FieldName, StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(x => x.RetrievedUtc)
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.FieldValue));
        if (match is null) return null;

        if (field == "ReleaseYear" && DateTime.TryParse(match.FieldValue, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date))
            return date.Year.ToString(CultureInfo.InvariantCulture);
        if (field == "RuntimeMinutes" && int.TryParse(match.FieldValue, out var runtime))
            return runtime.ToString(CultureInfo.InvariantCulture);
        if (field == "GenresJson")
            return match.FieldValue;
        return match.FieldValue;
    }

    private static string? CurrentValue(Movie movie, string field) => field switch
    {
        "TitleOriginal" => movie.TitleOriginal,
        "TitleLocalized" => movie.TitleLocalized,
        "OverviewOriginal" => movie.OverviewOriginal,
        "OverviewLocalized" => movie.OverviewLocalized,
        "ReleaseYear" => movie.ReleaseYear?.ToString(CultureInfo.InvariantCulture),
        "RuntimeMinutes" => movie.RuntimeMinutes?.ToString(CultureInfo.InvariantCulture),
        "GenresJson" => movie.GenresJson,
        "AgeRating" => movie.AgeRating,
        "ImdbRating" => movie.ImdbRating?.ToString(CultureInfo.InvariantCulture),
        "TmdbRating" => movie.TmdbRating?.ToString(CultureInfo.InvariantCulture),
        "RottenTomatoesCriticScore" => movie.RottenTomatoesCriticScore?.ToString(CultureInfo.InvariantCulture),
        "RottenTomatoesAudienceScore" => movie.RottenTomatoesAudienceScore?.ToString(CultureInfo.InvariantCulture),
        _ => null
    };

    private static void ApplyNullValue(Movie movie, string field)
    {
        switch (field)
        {
            case "TitleLocalized": movie.TitleLocalized = null; break;
            case "OverviewOriginal": movie.OverviewOriginal = null; break;
            case "OverviewLocalized": movie.OverviewLocalized = null; break;
            case "ReleaseYear": movie.ReleaseYear = null; break;
            case "RuntimeMinutes": movie.RuntimeMinutes = null; break;
            case "GenresJson": movie.GenresJson = null; break;
            case "AgeRating": movie.AgeRating = null; break;
            case "ImdbRating": movie.ImdbRating = null; break;
            case "TmdbRating": movie.TmdbRating = null; break;
            case "RottenTomatoesCriticScore": movie.RottenTomatoesCriticScore = null; break;
            case "RottenTomatoesAudienceScore": movie.RottenTomatoesAudienceScore = null; break;
            default: throw new InvalidOperationException("This field cannot be restored to an empty value.");
        }
    }

    private static void ApplyMovieValue(Movie movie, string field, string value)
    {
        switch (field)
        {
            case "TitleOriginal": movie.TitleOriginal = value; break;
            case "TitleLocalized": movie.TitleLocalized = value; break;
            case "OverviewOriginal": movie.OverviewOriginal = value; break;
            case "OverviewLocalized": movie.OverviewLocalized = value; break;
            case "ReleaseYear": movie.ReleaseYear = int.Parse(value, CultureInfo.InvariantCulture); break;
            case "RuntimeMinutes": movie.RuntimeMinutes = int.Parse(value, CultureInfo.InvariantCulture); break;
            case "GenresJson":
                if (value.TrimStart().StartsWith("[", StringComparison.Ordinal))
                    movie.GenresJson = value;
                else
                    movie.GenresJson = System.Text.Json.JsonSerializer.Serialize(
                        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                break;
            case "AgeRating": movie.AgeRating = value; break;
            case "ImdbRating": movie.ImdbRating = double.Parse(value, CultureInfo.InvariantCulture); break;
            case "TmdbRating": movie.TmdbRating = double.Parse(value, CultureInfo.InvariantCulture); break;
            case "RottenTomatoesCriticScore":
                movie.RottenTomatoesCriticScore = ParseScore(value); break;
            case "RottenTomatoesAudienceScore":
                movie.RottenTomatoesAudienceScore = ParseScore(value); break;
            default: throw new InvalidOperationException("Unsupported metadata field.");
        }
    }

    private static double ParseScore(string value)
    {
        var score = double.Parse(value, CultureInfo.InvariantCulture);
        if (score is < 0 or > 100) throw new FormatException("Score must be between 0 and 100.");
        return score;
    }
}
