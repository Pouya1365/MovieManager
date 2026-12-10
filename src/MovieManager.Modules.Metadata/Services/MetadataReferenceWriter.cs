using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Metadata.Models;
using System.Text.RegularExpressions;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>Called inside the import transaction. Shared entities are resolved by source identity;
/// only missing movie links are inserted. Existing entity names are never overwritten.</summary>
internal sealed class MetadataReferenceWriter(MovieManagerDbContext db)
{
    internal async Task PersistAsync(int movieId, IEnumerable<MetadataReferencePreview> references,
        string? originalLanguage, CancellationToken ct)
    {
        foreach (var row in references.Where(x => x.IsSelected))
        {
            var id = row.ExternalId?.Trim();
            if (string.IsNullOrWhiteSpace(id) || id.Length > 512 || string.IsNullOrWhiteSpace(row.Name))
                throw new InvalidOperationException("شناسه یا نام معتبر برای ذخیرهٔ موجودیت وجود ندارد.");
            if (row.Provider is not ("IMDb" or "TMDB"))
                throw new InvalidOperationException("منبع شناسهٔ موجودیت پشتیبانی نمی‌شود.");
            switch (row.Kind)
            {
                case "Country":
                    if (!Regex.IsMatch(id, "^[a-zA-Z]{2}$")) throw new InvalidOperationException("کد کشور نامعتبر است.");
                    id = id.ToUpperInvariant();
                    var country = await db.ProductionCountries.FirstOrDefaultAsync(x => x.IsoCode.ToUpper() == id, ct);
                    if (country is null)
                    {
                        country = new ProductionCountry { IsoCode = id, NameEnglish = row.Name };
                        db.ProductionCountries.Add(country);
                        await db.SaveChangesAsync(ct);
                    }
                    var countryCode = country.IsoCode;
                    if (!await db.MovieCountryLinks.AnyAsync(x => x.MovieId == movieId && x.CountryCode == countryCode, ct))
                        db.MovieCountryLinks.Add(new MovieCountryLink { MovieId = movieId, CountryCode = countryCode });
                    break;
                case "Language":
                    if (!Regex.IsMatch(id, "^[a-zA-Z]{2,3}$")) throw new InvalidOperationException("کد زبان نامعتبر است.");
                    id = id.ToLowerInvariant();
                    var language = await db.SpokenLanguages.FirstOrDefaultAsync(x => x.IsoCode.ToLower() == id, ct);
                    if (language is null)
                    {
                        language = new SpokenLanguage { IsoCode = id, NameEnglish = row.Name };
                        db.SpokenLanguages.Add(language);
                        await db.SaveChangesAsync(ct);
                    }
                    var languageCode = language.IsoCode;
                    var languageLink = await db.MovieLanguageLinks.FirstOrDefaultAsync(x => x.MovieId == movieId && x.LanguageCode == languageCode, ct);
                    var isOriginal = string.Equals(id, originalLanguage, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(row.Name, originalLanguage, StringComparison.OrdinalIgnoreCase);
                    if (languageLink is null)
                        db.MovieLanguageLinks.Add(new MovieLanguageLink { MovieId = movieId, LanguageCode = languageCode, IsOriginal = isOriginal });
                    else if (isOriginal) languageLink.IsOriginal = true;
                    break;
                case "Keyword":
                    var keywordIdentity = await db.KeywordExternalIdentities
                        .FirstOrDefaultAsync(x => x.Provider == row.Provider && x.ExternalId == id, ct);
                    int keywordId;
                    if (keywordIdentity is not null) keywordId = keywordIdentity.MetadataKeywordId;
                    else
                    {
                        MetadataKeyword? keyword = null;
                        if (row.Provider == "TMDB" && int.TryParse(id, out var tmdbId))
                            keyword = await db.MetadataKeywords.FirstOrDefaultAsync(x => x.TmdbId == tmdbId, ct);
                        if (keyword is null)
                        {
                            var legacy = await db.MetadataKeywords.Where(x => x.NameEnglish == row.Name
                                && (row.Provider != "TMDB" || x.TmdbId == null)
                                && !db.KeywordExternalIdentities.Any(i => i.MetadataKeywordId == x.Id && i.Provider == row.Provider))
                                .Take(2).ToListAsync(ct);
                            if (legacy.Count > 1) throw Ambiguous(row);
                            keyword = legacy.SingleOrDefault();
                        }
                        if (keyword is null)
                        {
                            keyword = new MetadataKeyword { NameEnglish = row.Name,
                                TmdbId = row.Provider == "TMDB" && int.TryParse(id, out var number) ? number : null };
                            db.MetadataKeywords.Add(keyword);
                            await db.SaveChangesAsync(ct);
                        }
                        keywordId = keyword.Id;
                        db.KeywordExternalIdentities.Add(new KeywordExternalIdentity
                            { Provider = row.Provider, ExternalId = id, MetadataKeywordId = keywordId });
                    }
                    if (!await db.MovieKeywordLinks.AnyAsync(x => x.MovieId == movieId && x.MetadataKeywordId == keywordId, ct))
                        db.MovieKeywordLinks.Add(new MovieKeywordLink { MovieId = movieId, MetadataKeywordId = keywordId });
                    break;
                case "Location":
                    var locationIdentity = await db.LocationExternalIdentities
                        .FirstOrDefaultAsync(x => x.Provider == row.Provider && x.ExternalId == id, ct);
                    int locationId;
                    if (locationIdentity is not null) locationId = locationIdentity.FilmingLocationId;
                    else
                    {
                        // Reuse a legacy place ID only when it has no conflicting provider
                        // mapping. Multiple matches require review instead of arbitrary merging.
                        var byId = await db.FilmingLocations.Where(x => x.ExternalPlaceId == id
                            && !db.LocationExternalIdentities.Any(i => i.FilmingLocationId == x.Id))
                            .Take(2).ToListAsync(ct);
                        if (byId.Count > 1) throw Ambiguous(row);
                        var location = byId.SingleOrDefault();
                        if (location is null)
                        {
                            var legacy = await db.FilmingLocations.Where(x => x.NameEnglish == row.Name && x.ExternalPlaceId == null
                                && !db.LocationExternalIdentities.Any(i => i.FilmingLocationId == x.Id && i.Provider == row.Provider))
                                .Take(2).ToListAsync(ct);
                            if (legacy.Count > 1) throw Ambiguous(row);
                            location = legacy.SingleOrDefault();
                        }
                        if (location is null)
                        {
                            location = new FilmingLocation { NameEnglish = row.Name };
                            db.FilmingLocations.Add(location);
                            await db.SaveChangesAsync(ct);
                        }
                        locationId = location.Id;
                        db.LocationExternalIdentities.Add(new LocationExternalIdentity
                            { Provider = row.Provider, ExternalId = id, FilmingLocationId = locationId });
                    }
                    if (!await db.MovieFilmingLocationLinks.AnyAsync(x => x.MovieId == movieId && x.FilmingLocationId == locationId, ct))
                        db.MovieFilmingLocationLinks.Add(new MovieFilmingLocationLink
                            { MovieId = movieId, FilmingLocationId = locationId, SceneDescription = row.SceneDescription });
                    break;
                default: throw new InvalidOperationException("نوع موجودیت پشتیبانی نمی‌شود.");
            }
            // Flush inside the outer transaction so repeated rows reuse the same entities/links.
            await db.SaveChangesAsync(ct);
        }
    }

    private static InvalidOperationException Ambiguous(MetadataReferencePreview row) =>
        new($"چند رکورد قدیمی بدون شناسه برای «{row.Name}» وجود دارد؛ برای جلوگیری از ارتباط اشتباه، ابتدا آن‌ها را بررسی کنید.");
}
