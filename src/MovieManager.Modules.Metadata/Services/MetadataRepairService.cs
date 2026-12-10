using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Services;

public sealed class MetadataRepairService
{
    private static readonly (string Field, string Label, string[] Aliases)[] RepairableFields =
    [
        ("TitleOriginal", "Original title", ["originalTitle", "original_title", "title", "name"]),
        ("TitleLocalized", "عنوان فارسی", ["title", "name"]),
        ("OverviewOriginal", "Original overview", ["overview", "description"]),
        ("OverviewLocalized", "خلاصه فارسی", ["overview", "description"]),
        ("ReleaseYear", "Release year", ["releaseDate", "release_date", "datePublished"]),
        ("RuntimeMinutes", "Runtime", ["runtimeMinutes", "runtime", "duration"]),
        ("GenresJson", "Genres", ["genres"]),
        ("AgeRating", "Age rating", ["ageRating"]),
        ("ImdbRating", "IMDb rating", ["rating", "ratingValue"]),
        ("TmdbRating", "TMDB rating", ["rating", "vote_average"]),
        ("RottenTomatoesCriticScore", "Rotten Tomatoes critics", ["tomatometerScore"]),
        ("RottenTomatoesAudienceScore", "Rotten Tomatoes audience", ["audienceScore"])
    ];

    public async Task<IReadOnlyList<MetadataRepairProposal>> BuildPlanAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movies = await db.Movies.AsNoTracking().ToListAsync(ct);
        var records = await db.MetadataRecords.AsNoTracking()
            .Where(x => x.CatalogType == "Movie")
            .OrderByDescending(x => x.RetrievedUtc).ToListAsync(ct);
        var locks = await db.MetadataFieldOverrides.AsNoTracking()
            .Where(x => x.CatalogType == "Movie")
            .Select(x => new { x.CatalogItemId, x.FieldName })
            .ToListAsync(ct);
        var locked = locks.Select(x => $"{x.CatalogItemId}:{x.FieldName}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var proposals = new List<MetadataRepairProposal>();
        foreach (var movie in movies)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var field in RepairableFields)
            {
                if (locked.Contains($"{movie.Id}:{field.Field}")) continue;
                var current = CurrentValue(movie, field.Field);
                if (!string.IsNullOrWhiteSpace(current)) continue;

                var providerRecords = records.Where(x => x.CatalogItemId == movie.Id);
                if (field.Field is "TitleLocalized" or "OverviewLocalized")
                    providerRecords = providerRecords.Where(x =>
                        !x.ProviderItemId.EndsWith(":en-US", StringComparison.OrdinalIgnoreCase));
                if (field.Field is "TitleOriginal" or "OverviewOriginal")
                    providerRecords = providerRecords.Where(x =>
                        !x.ProviderItemId.EndsWith(":fa-IR", StringComparison.OrdinalIgnoreCase));

                var match = providerRecords.FirstOrDefault(x =>
                    field.Aliases.Contains(x.FieldName, StringComparer.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(x.FieldValue) &&
                    IsValid(field.Field, x.FieldValue!));
                if (match is null) continue;

                proposals.Add(new MetadataRepairProposal
                {
                    MovieId = movie.Id,
                    MovieTitle = movie.TitleLocalized ?? movie.TitleOriginal,
                    FieldName = field.Field,
                    DisplayName = field.Label,
                    CurrentValue = current,
                    ProposedValue = NormalizeValue(field.Field, match.FieldValue!),
                    SourceProvider = match.Provider,
                    Confidence = match.Provider.Equals("TMDB", StringComparison.OrdinalIgnoreCase) ? 90 :
                        match.Provider.Equals("IMDb", StringComparison.OrdinalIgnoreCase) ? 75 : 65
                });
            }
        }

        return proposals.OrderByDescending(x => x.Confidence)
            .ThenBy(x => x.MovieTitle).ThenBy(x => x.DisplayName).ToList();
    }

    public async Task<(int Applied, int Skipped)> ApplySelectedAsync(
        IReadOnlyCollection<MetadataRepairProposal> selected, CancellationToken ct = default)
    {
        if (selected.Count == 0) return (0, 0);
        await using var db = DatabaseBootstrapper.CreateContext();
        var applied = 0;
        var skipped = 0;

        foreach (var proposal in selected)
        {
            ct.ThrowIfCancellationRequested();
            var movie = await db.Movies.FirstOrDefaultAsync(x => x.Id == proposal.MovieId, ct);
            if (movie is null) { skipped++; continue; }

            var protection = await db.MetadataFieldOverrides.FirstOrDefaultAsync(x =>
                x.CatalogType == "Movie" && x.CatalogItemId == proposal.MovieId &&
                x.FieldName == proposal.FieldName, ct);
            if (protection is not null) { skipped++; continue; }

            var oldValue = CurrentValue(movie, proposal.FieldName);
            // Never overwrite a value that has appeared since the preview was generated.
            if (!string.IsNullOrWhiteSpace(oldValue) ||
                !IsValid(proposal.FieldName, proposal.ProposedValue))
            {
                skipped++;
                continue;
            }

            ApplyValue(movie, proposal.FieldName, proposal.ProposedValue);
            movie.UpdatedUtc = DateTime.UtcNow;
            db.MetadataFieldOverrides.Add(new MetadataFieldOverride
            {
                CatalogType = "Movie", CatalogItemId = movie.Id,
                FieldName = proposal.FieldName, Value = proposal.ProposedValue,
                SourceProvider = proposal.SourceProvider, IsManual = false,
                UpdatedUtc = DateTime.UtcNow
            });
            db.MetadataChangeLogs.Add(new MetadataChangeLog
            {
                CatalogType = "Movie", CatalogItemId = movie.Id,
                FieldName = proposal.FieldName, OldValue = oldValue,
                NewValue = proposal.ProposedValue, SourceProvider = proposal.SourceProvider,
                ChangeType = "QualityCenterRepair", ActorProfileId = AuditActorContext.ProfileId, ChangedUtc = DateTime.UtcNow
            });
            applied++;
        }

        if (applied > 0) await db.SaveChangesAsync(ct);
        return (applied, skipped);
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

    private static bool IsValid(string field, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (field == "ReleaseYear")
            return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
                   (int.TryParse(value, out var year) && year is >= 1888 and <= 2200);
        if (field == "RuntimeMinutes")
            return int.TryParse(value, out var runtime) && runtime is > 0 and <= 1000;
        if (field is "ImdbRating" or "TmdbRating")
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var rating) &&
                   rating is >= 0 and <= 10;
        if (field is "RottenTomatoesCriticScore" or "RottenTomatoesAudienceScore")
            return double.TryParse(value.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var score) &&
                   score is >= 0 and <= 100;
        if (field == "GenresJson")
        {
            try
            {
                using var json = JsonDocument.Parse(value);
                return json.RootElement.ValueKind == JsonValueKind.Array;
            }
            catch (JsonException) { return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length > 0; }
        }
        return value.Trim().Length >= 2;
    }

    private static string NormalizeValue(string field, string value)
    {
        if (field == "ReleaseYear" &&
            DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return date.Year.ToString(CultureInfo.InvariantCulture);
        if (field is "ImdbRating" or "TmdbRating" or "RottenTomatoesCriticScore" or "RottenTomatoesAudienceScore")
        {
            var clean = value.Trim().TrimEnd('%');
            if (double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var score))
                return score.ToString(CultureInfo.InvariantCulture);
        }
        if (field == "GenresJson" && !value.TrimStart().StartsWith("[", StringComparison.Ordinal))
            return JsonSerializer.Serialize(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return value.Trim();
    }

    private static void ApplyValue(Movie movie, string field, string value)
    {
        switch (field)
        {
            case "TitleOriginal": movie.TitleOriginal = value; break;
            case "TitleLocalized": movie.TitleLocalized = value; break;
            case "OverviewOriginal": movie.OverviewOriginal = value; break;
            case "OverviewLocalized": movie.OverviewLocalized = value; break;
            case "ReleaseYear": movie.ReleaseYear = int.Parse(value, CultureInfo.InvariantCulture); break;
            case "RuntimeMinutes": movie.RuntimeMinutes = int.Parse(value, CultureInfo.InvariantCulture); break;
            case "GenresJson": movie.GenresJson = value; break;
            case "AgeRating": movie.AgeRating = value; break;
            case "ImdbRating": movie.ImdbRating = double.Parse(value, CultureInfo.InvariantCulture); break;
            case "TmdbRating": movie.TmdbRating = double.Parse(value, CultureInfo.InvariantCulture); break;
            case "RottenTomatoesCriticScore": movie.RottenTomatoesCriticScore = double.Parse(value, CultureInfo.InvariantCulture); break;
            case "RottenTomatoesAudienceScore": movie.RottenTomatoesAudienceScore = double.Parse(value, CultureInfo.InvariantCulture); break;
            default: throw new InvalidOperationException($"Unsupported repair field: {field}");
        }
    }
}
