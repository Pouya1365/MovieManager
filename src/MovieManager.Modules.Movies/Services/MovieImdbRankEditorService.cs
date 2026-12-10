using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Movies.Services;

/// <summary>Reads the approved IMDb Top 250 position from metadata history; does not confuse it with rating or popularity.</summary>
public static class MovieImdbRankEditorService
{
    public static async Task<int?> GetAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var latest = await db.MetadataRecords.AsNoTracking()
            .Where(x => x.CatalogType == "Movie" && x.CatalogItemId == movieId && x.FieldName == "ImdbTopRank")
            .OrderByDescending(x => x.RetrievedUtc).ThenByDescending(x => x.Id)
            .Select(x => x.FieldValue)
            .FirstOrDefaultAsync(ct);
        return int.TryParse(latest, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rank)
            && rank is >= 1 and <= 250 ? rank : null;
    }

    public static async Task SaveManualAsync(int movieId, int? value, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var imdbId = await db.Movies.AsNoTracking().Where(x => x.Id == movieId)
            .Select(x => x.ImdbId).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(imdbId))
            throw new InvalidOperationException("برای ثبت رتبه IMDb، شناسه IMDb فیلم باید ذخیره شده باشد.");
        if (value is < 1 or > 250)
            throw new ArgumentOutOfRangeException(nameof(value), "رتبه IMDb Top 250 باید بین ۱ تا ۲۵۰ باشد.");
        var source = await db.MetadataFieldSources.FirstOrDefaultAsync(x =>
            x.EntityType == "Movie" && x.EntityId == movieId && x.FieldName == "ImdbTopRank", ct);
        if (source is null)
        {
            source = new MetadataFieldSource { EntityType = "Movie", EntityId = movieId, FieldName = "ImdbTopRank" };
            db.MetadataFieldSources.Add(source);
        }
        source.Provider = "Manual";
        source.ProviderItemId = imdbId;
        source.IsUserLocked = true;
        source.UpdatedUtc = DateTime.UtcNow;
        db.MetadataRecords.Add(new MetadataRecord
        {
            CatalogType = "Movie", CatalogItemId = movieId, Provider = "Manual", ProviderItemId = imdbId,
            FieldName = "ImdbTopRank", FieldValue = value?.ToString(CultureInfo.InvariantCulture) ?? "",
            RetrievedUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }
}
