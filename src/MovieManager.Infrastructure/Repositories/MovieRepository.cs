using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Sync;

namespace MovieManager.Infrastructure.Repositories;

public sealed record MovieBudgetEdit(decimal? Amount, string CurrencyCode);

public sealed class MovieRepository
{
    public async Task<IReadOnlyList<Movie>> SearchAsync(string? query, CancellationToken cancellationToken = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        IQueryable<Movie> source = db.Movies.AsNoTracking().Include(x => x.GenreLinks).ThenInclude(x => x.Genre).Include(x => x.CountryLinks).AsSplitQuery();
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            source = source.Where(x => x.TitleOriginal.Contains(term)
                || (x.TitleLocalized != null && x.TitleLocalized.Contains(term))
                || (x.ImdbId != null && x.ImdbId.Contains(term)));
        }
        return await source.OrderBy(x => x.TitleOriginal).ToListAsync(cancellationToken);
    }


    public async Task<Movie?> GetDetailsAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movie = await db.Movies
            .AsNoTracking()
            .Include(x => x.Versions)
            .Include(x => x.Files)
            .Include(x => x.MovieCredits)
                .ThenInclude(x => x.Person)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (movie is null) return null;

        // Normalized relations are preferred on read. Legacy columns remain as fallbacks
        // until the metadata, analytics and sync modules no longer query them directly.
        var genreNames = await db.MovieGenreLinks.AsNoTracking().Where(x => x.MovieId == id)
            .OrderBy(x => x.MovieGenreId).Select(x => x.Genre!.NameEnglish)
            .ToListAsync(cancellationToken);
        if (genreNames.Count > 0)
            movie.GenresJson = System.Text.Json.JsonSerializer.Serialize(genreNames);

        var countryCodes = await db.MovieCountryLinks.AsNoTracking().Where(x => x.MovieId == id)
            .Select(x => x.CountryCode).ToListAsync(cancellationToken);
        if (countryCodes.Count > 0) movie.CountryCodes = string.Join(",", countryCodes);

        var originalLanguage = await db.MovieLanguageLinks.AsNoTracking()
            .Where(x => x.MovieId == id && x.IsOriginal)
            .Select(x => x.LanguageCode).FirstOrDefaultAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(originalLanguage)) movie.OriginalLanguage = originalLanguage;

        var ageRating = await db.MovieAgeRatingLinks.AsNoTracking()
            .Where(x => x.MovieId == id)
            .Select(x => x.Rating!.Code).FirstOrDefaultAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(ageRating)) movie.AgeRating = ageRating;

        var watchStatus = await db.MovieWatchStatusLinks.AsNoTracking()
            .Where(x => x.MovieId == id)
            .Select(x => x.Status!.Code).FirstOrDefaultAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(watchStatus)) movie.WatchStatus = watchStatus;
        return movie;
    }

    public async Task AddAsync(Movie movie, CancellationToken cancellationToken = default,
        MovieBudgetEdit? budget = null, MovieBudgetEdit? worldwideGross = null)
    {
        if (string.IsNullOrWhiteSpace(movie.TitleOriginal))
            throw new ArgumentException("Original title is required.", nameof(movie));
        await using var db = DatabaseBootstrapper.CreateContext();
        if (movie.ImdbId is not null && await db.Movies.AnyAsync(x => x.ImdbId == movie.ImdbId, cancellationToken))
            throw new InvalidOperationException("This IMDb ID is already in the library.");
        if (movie.TmdbId.HasValue && await db.Movies.AnyAsync(x => x.TmdbId == movie.TmdbId, cancellationToken))
            throw new InvalidOperationException("This TMDB ID is already in the library.");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        movie.TitleOriginal = movie.TitleOriginal.Trim();
        db.Movies.Add(movie);
        await db.SaveChangesAsync(cancellationToken);
        await SyncCountryLinksAsync(db, movie.Id, movie.CountryCodes, cancellationToken);
        await ApplyFinancialAsync(db, movie.Id, "Budget", budget, cancellationToken);
        await ApplyFinancialAsync(db, movie.Id, "WorldwideGross", worldwideGross, cancellationToken);
        db.SyncStates.Add(new SyncState { EntityName = nameof(Movie), LocalEntityId = movie.Id.ToString(), ChangeType = "Upsert" });
        await SyncDomainJournal.RecordAsync(db, "Movie", SyncDomainJournal.MovieKey(movie), "Upsert",
            SyncDomainJournal.Snapshot(movie), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }


    public async Task UpdateAsync(Movie movie, CancellationToken cancellationToken = default,
        MovieBudgetEdit? budget = null, MovieBudgetEdit? worldwideGross = null)
    {
        if (string.IsNullOrWhiteSpace(movie.TitleOriginal))
            throw new ArgumentException("Original title is required.", nameof(movie));

        await using var db = DatabaseBootstrapper.CreateContext();
        var current = await db.Movies.FirstOrDefaultAsync(x => x.Id == movie.Id, cancellationToken)
            ?? throw new KeyNotFoundException("Movie not found.");

        if (movie.ImdbId is not null &&
            await db.Movies.AnyAsync(x => x.Id != movie.Id && x.ImdbId == movie.ImdbId, cancellationToken))
            throw new InvalidOperationException("This IMDb ID is already assigned to another movie.");

        if (movie.TmdbId.HasValue &&
            await db.Movies.AnyAsync(x => x.Id != movie.Id && x.TmdbId == movie.TmdbId, cancellationToken))
            throw new InvalidOperationException("This TMDB ID is already assigned to another movie.");

        current.TitleOriginal = movie.TitleOriginal.Trim();
        current.TitleLocalized = movie.TitleLocalized;
        current.OverviewOriginal = movie.OverviewOriginal;
        current.OverviewLocalized = movie.OverviewLocalized;
        current.ReleaseYear = movie.ReleaseYear;
        current.RuntimeMinutes = movie.RuntimeMinutes;
        current.ImdbId = movie.ImdbId;
        current.TmdbId = movie.TmdbId;
        current.OriginalLanguage = movie.OriginalLanguage;
        current.CountryCodes = movie.CountryCodes;
        current.GenresJson = movie.GenresJson;
        current.AgeRating = movie.AgeRating;
        current.PosterPath = movie.PosterPath;
        current.BackdropPath = movie.BackdropPath;
        current.ImdbRating = movie.ImdbRating;
        current.TmdbRating = movie.TmdbRating;
        current.RottenTomatoesCriticScore = movie.RottenTomatoesCriticScore;
        current.RottenTomatoesAudienceScore = movie.RottenTomatoesAudienceScore;
        current.WatchStatus = movie.WatchStatus;
        current.PersonalRating = movie.PersonalRating;
        current.PersonalNotes = movie.PersonalNotes;
        current.UpdatedUtc = DateTime.UtcNow;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await SyncCountryLinksAsync(db, current.Id, current.CountryCodes, cancellationToken);
        await ApplyFinancialAsync(db, current.Id, "Budget", budget, cancellationToken);
        await ApplyFinancialAsync(db, current.Id, "WorldwideGross", worldwideGross, cancellationToken);
        db.SyncStates.Add(new SyncState
        {
            EntityName = nameof(Movie),
            LocalEntityId = current.Id.ToString(),
            ChangeType = "Upsert"
        });
        await SyncDomainJournal.RecordAsync(db, "Movie", SyncDomainJournal.MovieKey(current), "Upsert",
            SyncDomainJournal.Snapshot(current), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }


    private static async Task SyncCountryLinksAsync(MovieManagerDbContext db, int movieId,
        string? countryCodes, CancellationToken ct)
    {
        var codes = (countryCodes ?? string.Empty)
            .Split(new[] { ',', ';', '|', ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.ToUpperInvariant())
            .Where(x => System.Text.RegularExpressions.Regex.IsMatch(x, "^[A-Z]{2}$"))
            .Distinct(StringComparer.Ordinal).ToArray();
        var existing = await db.MovieCountryLinks.Where(x => x.MovieId == movieId).ToListAsync(ct);
        var keep = new HashSet<string>(codes, StringComparer.OrdinalIgnoreCase);
        db.MovieCountryLinks.RemoveRange(existing.Where(x => !keep.Contains(x.CountryCode)));

        foreach (var code in codes)
        {
            var country = await db.ProductionCountries.FirstOrDefaultAsync(x => x.IsoCode == code, ct);
            if (country is null)
            {
                country = new ProductionCountry { IsoCode = code, NameEnglish = code };
                db.ProductionCountries.Add(country);
                await db.SaveChangesAsync(ct);
            }
            if (existing.All(x => !string.Equals(x.CountryCode, country.IsoCode, StringComparison.OrdinalIgnoreCase)))
                db.MovieCountryLinks.Add(new MovieCountryLink { MovieId = movieId, CountryCode = country.IsoCode });
        }
    }

    public Task<MovieBudgetEdit?> GetBudgetAsync(int movieId, CancellationToken cancellationToken = default) =>
        GetFinancialAsync(movieId, "Budget", cancellationToken);

    public Task<MovieBudgetEdit?> GetWorldwideGrossAsync(int movieId, CancellationToken cancellationToken = default) =>
        GetFinancialAsync(movieId, "WorldwideGross", cancellationToken);

    private static async Task<MovieBudgetEdit?> GetFinancialAsync(int movieId, string financialType, CancellationToken ct)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var rows = await db.MovieFinancials.AsNoTracking()
            .Where(x => x.MovieId == movieId && x.FinancialType == financialType).ToListAsync(ct);
        var row = rows.OrderByDescending(x => x.CapturedUtc)
            .ThenByDescending(x => x.SourceProvider == "Manual").ThenByDescending(x => x.Id).FirstOrDefault();
        return row is null ? null : new MovieBudgetEdit(row.Amount, row.CurrencyCode);
    }

    private static async Task ApplyFinancialAsync(MovieManagerDbContext db, int movieId,
        string financialType, MovieBudgetEdit? edit, CancellationToken ct)
    {
        if (edit is null) return; // Unchanged financial fields must not erase existing source records.
        if (edit.Amount is < 0 || !System.Text.RegularExpressions.Regex.IsMatch(edit.CurrencyCode, "^[A-Z]{3}$"))
            throw new ArgumentException($"{financialType} must be non-negative and currency must be a three-letter code.");
        var rows = await db.MovieFinancials
            .Where(x => x.MovieId == movieId && x.FinancialType == financialType).ToListAsync(ct);
        var manual = rows.Where(x => x.SourceProvider == "Manual").ToArray();
        if (edit.Amount is null)
        {
            db.MovieFinancials.RemoveRange(manual);
            return;
        }
        var row = manual.FirstOrDefault(x => x.CurrencyCode == edit.CurrencyCode) ?? manual.FirstOrDefault();
        if (row is null)
        {
            row = new MovieFinancial { MovieId = movieId, FinancialType = financialType, SourceProvider = "Manual" };
            db.MovieFinancials.Add(row);
        }
        // Keep provider snapshots and maintain one manual override per financial type.
        db.MovieFinancials.RemoveRange(manual.Where(x => x != row));
        row.Amount = edit.Amount.Value;
        row.CurrencyCode = edit.CurrencyCode;
        row.CapturedUtc = DateTime.UtcNow;
    }

    public async Task DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movie = await db.Movies.FindAsync([id], cancellationToken);
        if (movie is null) return;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.SyncStates.Add(new SyncState { EntityName = nameof(Movie), LocalEntityId = id.ToString(), ChangeType = "Delete" });
        await SyncDomainJournal.RecordAsync(db, "Movie", SyncDomainJournal.MovieKey(movie), "Delete",
            SyncDomainJournal.Snapshot(movie), cancellationToken);
        db.Movies.Remove(movie);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
