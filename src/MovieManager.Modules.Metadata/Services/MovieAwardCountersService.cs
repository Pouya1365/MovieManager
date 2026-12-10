using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Metadata.Providers;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>
/// IMDb's four summary counters, separate from individually reviewed MovieAwardRecords.
/// Only values explicitly present in IMDb's title payload are counted; unknown is not zero.
/// Cached in existing MetadataRecords, with no schema change or extra requests on later opens.
/// </summary>
public sealed record MovieAwardCounters(
    int? OscarWins, int? OscarNominations, int? TotalWins, int? TotalNominations)
{
    public bool HasAny => OscarWins.HasValue || OscarNominations.HasValue ||
                          TotalWins.HasValue || TotalNominations.HasValue;
    internal bool IsComplete => OscarWins.HasValue && OscarNominations.HasValue &&
                                TotalWins.HasValue && TotalNominations.HasValue;
}

public sealed class MovieAwardCountersService
{
    private const string KeyPrefix = "imdb.awards.verifiedSummary.";
    private static readonly string[] Names =
        ["oscarWins", "oscarNominations", "totalWins", "totalNominations"];

    public async Task<MovieAwardCounters?> LoadCachedAsync(int movieId, string imdbId, CancellationToken ct = default)
    {
        if (!IsValidId(imdbId)) return null;
        await using var db = DatabaseBootstrapper.CreateContext();
        var records = await db.MetadataRecords.AsNoTracking()
            .Where(x => x.CatalogType == "Movie" && x.CatalogItemId == movieId &&
                        x.Provider == "IMDb" && x.ProviderItemId == imdbId &&
                        (x.FieldName.StartsWith(KeyPrefix) ||
                         x.FieldName == "imdb.page.awards.nextData" ||
                         x.FieldName == "imdb.page.main.nextData"))
            .ToListAsync(ct);

        int? ReadSaved(string suffix)
        {
            var text = records.Where(x => x.FieldName == KeyPrefix + suffix)
                .OrderByDescending(x => x.RetrievedUtc).Select(x => x.FieldValue).FirstOrDefault();
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                && count >= 0 ? count : null;
        }

        var cached = new MovieAwardCounters(ReadSaved(Names[0]), ReadSaved(Names[1]),
            ReadSaved(Names[2]), ReadSaved(Names[3]));
        if (cached.IsComplete) return cached;

        var original = cached;
        // Metadata import already saved the entire IMDb page. Extract from it instead
        // of visiting IMDb again when the data is available in the library.
        foreach (var key in new[] { "imdb.page.awards.nextData", "imdb.page.main.nextData" })
        {
            var json = records.Where(x => x.FieldName == key)
                .OrderByDescending(x => x.RetrievedUtc).Select(x => x.FieldValue).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(json)) continue;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var parsed = Parse(doc.RootElement);
                if (!parsed.HasAny) continue;
                cached = Merge(cached, parsed);
            }
            catch (JsonException) { /* Incomplete historical snapshot: retry from IMDb. */ }
        }
        if (cached.HasAny)
        {
            if (cached != original) await SaveAsync(movieId, imdbId, cached, ct);
            return cached;
        }
        return null;
    }

    public async Task<MovieAwardCounters> RefreshAsync(int movieId, string imdbId, CancellationToken ct = default)
    {
        if (!IsValidId(imdbId))
            throw new ArgumentException("شناسه IMDb فیلم معتبر نیست.", nameof(imdbId));

        await using var browser = new ImdbNextDataBrowser();
        // Normally all four counters are in the main title page: one network visit.
        using var mainPage = await browser.LoadAsync(ImdbUrlBuilder.BuildTitleUrl(imdbId), "main", ct);
        var counters = Parse(mainPage.Document.RootElement);
        // The title page may expose totals without the Oscar summary, or vice versa.
        if (!counters.IsComplete)
        {
            try
            {
                using var awardsPage = await browser.LoadAsync(ImdbUrlBuilder.BuildTitleUrl(imdbId, "awards"), "awards", ct);
                counters = Merge(counters, Parse(awardsPage.Document.RootElement));
            }
            catch (Exception ex) when (counters.HasAny && ex is not OperationCanceledException && !ct.IsCancellationRequested)
            {
                System.Diagnostics.Trace.TraceWarning("IMDb awards summary fallback: " + ex.Message);
            }
        }
        if (!counters.HasAny)
            throw new InvalidOperationException("IMDb آمار قابل‌اعتماد جوایز را در داده‌های این صفحه ارائه نکرد؛ عدد صفر حدس زده نشد.");

        if (!counters.IsComplete && await LoadCachedAsync(movieId, imdbId, ct) is { } cached)
            counters = Merge(counters, cached);

        await SaveAsync(movieId, imdbId, counters, ct);
        return counters;
    }

    private static async Task SaveAsync(int movieId, string imdbId, MovieAwardCounters counters, CancellationToken ct)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var existing = await db.MetadataRecords
            .Where(x => x.CatalogType == "Movie" && x.CatalogItemId == movieId &&
                        x.Provider == "IMDb" && x.ProviderItemId == imdbId &&
                        x.FieldName.StartsWith(KeyPrefix))
            .ToListAsync(ct);
        var counts = new[] { counters.OscarWins, counters.OscarNominations,
            counters.TotalWins, counters.TotalNominations };
        var now = DateTime.UtcNow;
        for (var i = 0; i < Names.Length; i++)
        {
            if (!counts[i].HasValue) continue; // Do not erase previously confirmed counts.
            var fieldName = KeyPrefix + Names[i];
            var value = counts[i]!.Value.ToString(CultureInfo.InvariantCulture);
            var record = existing.OrderByDescending(x => x.RetrievedUtc)
                .FirstOrDefault(x => x.FieldName == fieldName);
            if (record is null)
                db.MetadataRecords.Add(new MetadataRecord
                {
                    CatalogType = "Movie", CatalogItemId = movieId,
                    Provider = "IMDb", ProviderItemId = imdbId,
                    FieldName = fieldName, FieldValue = value, RetrievedUtc = now
                });
            else
            {
                record.FieldValue = value;
                record.RetrievedUtc = now;
            }
        }
        await db.SaveChangesAsync(ct);
    }

    public static MovieAwardCounters Parse(JsonElement root)
    {
        var candidates = new[]
        {
            Find(root, "props", "pageProps", "mainColumnData"),
            Find(root, "props", "pageProps", "contentData", "data", "title"),
            Find(root, "props", "pageProps", "aboveTheFoldData"),
            Find(root, "props", "pageProps", "aboveTheFold"),
            Find(root, "data", "title"),
            (JsonElement?)root
        };
        var combined = new MovieAwardCounters(null, null, null, null);
        foreach (var data in candidates)
        {
            if (data is not { ValueKind: JsonValueKind.Object }) continue;
            var totalWins = Number(Find(data.Value, "wins", "total")) ??
                            Number(Find(data.Value, "totalWins", "total")) ?? Number(Find(data.Value, "totalWins"));
            var totalNominations = Number(Find(data.Value, "nominationsExcludeWins", "total")) ??
                                   Number(Find(data.Value, "totalNominations", "total")) ?? Number(Find(data.Value, "totalNominations"));
            var prestigious = Find(data.Value, "prestigiousAwardSummary");
            int? oscarWins = null;
            int? oscarNominations = null;
            if (prestigious is { ValueKind: JsonValueKind.Object } && IsOscar(prestigious.Value))
            {
                oscarWins = Number(Find(prestigious.Value, "wins"));
                oscarNominations = Number(Find(prestigious.Value, "nominations"));
            }
            var result = new MovieAwardCounters(oscarWins, oscarNominations,
                totalWins, totalNominations);
            combined = Merge(combined, result);
        }
        return combined;
    }

    public static MovieAwardCounters Merge(MovieAwardCounters preferred, MovieAwardCounters fallback) =>
        new(preferred.OscarWins ?? fallback.OscarWins, preferred.OscarNominations ?? fallback.OscarNominations,
            preferred.TotalWins ?? fallback.TotalWins, preferred.TotalNominations ?? fallback.TotalNominations);

    private static bool IsOscar(JsonElement summary)
    {
        // Title-page payloads use award.event, while other payloads nest the award
        // under awardNomination and may identify it through eventEdition.
        var award = Find(summary, "award");
        var nominatedAward = Find(summary, "awardNomination", "award");
        var eventId = String(Find(award, "event", "id")) ??
                      String(Find(award, "eventEdition", "event", "id")) ??
                      String(Find(nominatedAward, "event", "id")) ??
                      String(Find(nominatedAward, "eventEdition", "event", "id"));
        if (!string.IsNullOrWhiteSpace(eventId))
            return string.Equals(eventId, "ev0000003", StringComparison.OrdinalIgnoreCase);

        var awardName = String(Find(award, "text")) ?? String(Find(award, "name")) ??
                        String(Find(nominatedAward, "text")) ?? String(Find(nominatedAward, "name"));
        return awardName is not null && Regex.IsMatch(awardName,
            @"\b(oscars?|academy awards?)\b", RegexOptions.IgnoreCase);
    }

    private static JsonElement? Find(JsonElement? value, params string[] path)
    {
        foreach (var part in path)
        {
            if (value is not { ValueKind: JsonValueKind.Object } ||
                !value.Value.TryGetProperty(part, out var child)) return null;
            value = child;
        }
        return value;
    }

    private static int? Number(JsonElement? element)
    {
        if (element is { ValueKind: JsonValueKind.Number } && element.Value.TryGetInt32(out var number) && number >= 0)
            return number;
        return null;
    }

    private static string? String(JsonElement? element) =>
        element is { ValueKind: JsonValueKind.String } ? element.Value.GetString() : null;

    private static bool IsValidId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && Regex.IsMatch(id, @"^tt\d{5,12}$", RegexOptions.IgnoreCase);
}
