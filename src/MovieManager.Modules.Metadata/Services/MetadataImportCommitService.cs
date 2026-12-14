using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Media;
using MovieManager.Infrastructure.Sync;
using MovieManager.Modules.Metadata.Models;
using MovieManager.Modules.Metadata.Providers;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>
/// Persists an explicitly reviewed movie preview in one database transaction.
/// The preview builder remains database-agnostic; this service is the only commit boundary.
/// </summary>
public sealed class MetadataImportCommitService(MovieManagerDbContext db)
{
    private static readonly HttpClient ImageClient = new() { Timeout = TimeSpan.FromSeconds(30) };

    public async Task<Movie> CommitMovieAsync(
        MetadataImportPreview preview,
        CancellationToken cancellationToken = default,
        int? existingMovieId = null)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (!string.Equals(preview.EntityType, "Movie", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"Entity type '{preview.EntityType}' is not supported by this importer.");
        if (!preview.CanImport)
            throw new InvalidOperationException("The preview is incomplete. Select a valid value for every required field.");
        if (preview.ExpiresUtc <= DateTime.UtcNow)
            throw new InvalidOperationException("This import preview has expired. Fetch the metadata again before importing.");
        if (!string.IsNullOrWhiteSpace(preview.ImdbId) &&
            !System.Text.RegularExpressions.Regex.IsMatch(preview.ImdbId, @"^tt\d{5,12}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new InvalidOperationException("IMDb ID in the preview is invalid.");
        if (!preview.TmdbId.HasValue || preview.TmdbId.Value <= 0)
            throw new InvalidOperationException("TMDB ID in the preview is invalid.");

        if (preview.ReferenceDataVersion < 1)
            throw new InvalidOperationException("این پیش‌نویس شناسهٔ موجودیت‌ها را ندارد؛ اطلاعات فیلم را دوباره دریافت کنید.");

        if (preview.Credits.Any(x => x.IsSelected && string.IsNullOrWhiteSpace(x.NameEnglish)))
            throw new InvalidOperationException("نام بعضی اشخاص انتخاب‌شده دریافت نشده است؛ در تب اشخاص دریافت مجدد را بزنید، منبع TMDB را انتخاب کنید یا تیک ذخیرهٔ آن شخص را بردارید.");

        var previousSuppressedEntity = AuditActorContext.SuppressedEntityType;
        AuditActorContext.SuppressedEntityType = nameof(Movie); // This workflow writes richer per-field provider audit rows below.
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                Movie? movie = null;
                if (existingMovieId.HasValue)
                {
                    movie = await db.Movies.FirstOrDefaultAsync(x => x.Id == existingMovieId.Value, cancellationToken)
                        ?? throw new KeyNotFoundException("The movie selected for metadata refresh no longer exists.");

                    if (!string.IsNullOrWhiteSpace(movie.ImdbId) && !string.IsNullOrWhiteSpace(preview.ImdbId) &&
                        !string.Equals(movie.ImdbId, preview.ImdbId, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("شناسه IMDb دریافت‌شده با شناسه ذخیره‌شده این فیلم یکسان نیست؛ برای جلوگیری از اتصال اطلاعات فیلم اشتباه، ابتدا شناسه را جداگانه اصلاح و ذخیره کنید.");
                    if (movie.TmdbId.HasValue && preview.TmdbId.HasValue && movie.TmdbId.Value != preview.TmdbId.Value)
                        throw new InvalidOperationException("شناسه TMDB انتخاب‌شده با شناسه ذخیره‌شده این فیلم یکسان نیست؛ فیلم درست را از نتایج TMDB انتخاب کنید.");
                    if (!string.IsNullOrWhiteSpace(preview.ImdbId) &&
                        await db.Movies.AnyAsync(x => x.Id != movie.Id && x.ImdbId == preview.ImdbId, cancellationToken))
                        throw new InvalidOperationException("این IMDb ID قبلاً به فیلم دیگری اختصاص یافته است.");
                    if (preview.TmdbId.HasValue &&
                        await db.Movies.AnyAsync(x => x.Id != movie.Id && x.TmdbId == preview.TmdbId, cancellationToken))
                        throw new InvalidOperationException("این TMDB ID قبلاً به فیلم دیگری اختصاص یافته است.");
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(preview.ImdbId))
                        movie = await db.Movies.FirstOrDefaultAsync(x => x.ImdbId == preview.ImdbId, cancellationToken);
                    if (movie is null && preview.TmdbId.HasValue)
                        movie = await db.Movies.FirstOrDefaultAsync(x => x.TmdbId == preview.TmdbId, cancellationToken);
                }

                var isNew = movie is null;
                movie ??= new Movie();
                var now = DateTime.UtcNow;
                var changes = new List<(string Field, string? OldValue, string NewValue, string Provider, string? ProviderItemId, bool Locked)>();

                foreach (var field in preview.Fields)
                {
                    if (field.FieldKey is "PosterEnglish" or "PosterPersian" or "Backdrop")
                        continue; // artwork is stored only as typed PosterAsset rows below.

                    if (string.IsNullOrWhiteSpace(field.SelectedValue))
                    {
                        if (field.IsRequired)
                            throw new InvalidOperationException($"Required field '{field.FieldKey}' has no selected value.");
                        continue;
                    }

                    var provider = string.IsNullOrWhiteSpace(field.SelectedProvider) ? "Manual" : field.SelectedProvider!;
                    var candidate = field.Candidates.FirstOrDefault(x =>
                        string.Equals(x.Provider, provider, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(x.Value, field.SelectedValue, StringComparison.Ordinal));
                    var providerItemId = candidate?.ProviderItemId;
                    var existingSource = !isNew
                        ? await db.MetadataFieldSources.FirstOrDefaultAsync(x =>
                            x.EntityType == "Movie" && x.EntityId == movie.Id && x.FieldName == field.FieldKey,
                            cancellationToken)
                        : null;

                    // Never overwrite a field explicitly locked by the user during a later metadata refresh.
                    if (existingSource?.IsUserLocked == true && !field.IsUserLocked)
                        continue;

                    if ((field.FieldKey is "Budget" or "Revenue") && MovieBudgetValue.Parse(field.SelectedValue) is null)
                        throw new InvalidOperationException("بودجه یا فروش باید مبلغ و کد واحد پول همان منبع را داشته باشد؛ منبع را دوباره انتخاب کنید.");
                    var oldValue = GetMovieField(movie, field.FieldKey);
                    SetMovieField(movie, field.FieldKey, field.SelectedValue!);
                    changes.Add((field.FieldKey, oldValue, field.SelectedValue!, provider, providerItemId,
                        field.IsUserLocked || string.Equals(provider, "Manual", StringComparison.OrdinalIgnoreCase)));
                }

                if (!string.IsNullOrWhiteSpace(preview.ImdbId)) movie.ImdbId ??= preview.ImdbId;
                if (preview.TmdbId.HasValue) movie.TmdbId ??= preview.TmdbId;
                movie.UpdatedUtc = now;
                if (isNew) db.Movies.Add(movie);
                await db.SaveChangesAsync(cancellationToken);

                foreach (var budgetChange in changes.Where(x => x.Field is "Budget" or "Revenue"))
                {
                    var financialType = budgetChange.Field == "Budget" ? "Budget" : "WorldwideGross";
                    var budget = MovieBudgetValue.Parse(budgetChange.NewValue)!;
                    var row = await db.MovieFinancials.FirstOrDefaultAsync(x => x.MovieId == movie.Id &&
                        x.FinancialType == financialType && x.CurrencyCode == budget.Currency &&
                        x.SourceProvider == budgetChange.Provider, cancellationToken);
                    if (row is null)
                    {
                        row = new MovieFinancial
                        {
                            MovieId = movie.Id,
                            FinancialType = financialType,
                            CurrencyCode = budget.Currency,
                            SourceProvider = budgetChange.Provider
                        };
                        db.MovieFinancials.Add(row);
                    }
                    row.Amount = budget.Amount;
                    row.CapturedUtc = now;
                }

                // Save English poster, Persian poster, and backdrop as three independent assets.
                await PersistSelectedArtworkAsync(movie, preview, now, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);

                // Normalize selected list-valued metadata into the existing relational tables.
                await PersistSelectedMovieRelationsAsync(movie, preview, now, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);

                // Each English tagline and its optional Persian translation share one relational record.
                // Do not delete prior taglines merely because the current import lacks a tagline.
                foreach (var english in preview.Fields.Where(f => f.FieldKey.StartsWith("TaglineItem", StringComparison.Ordinal)
                             && f.FieldKey.EndsWith("English", StringComparison.Ordinal)
                             && !string.IsNullOrWhiteSpace(f.SelectedValue)))
                {
                    var numberPart = english.FieldKey.Substring("TaglineItem".Length, 3);
                    if (!int.TryParse(numberPart, out var sequence)) continue;
                    var persian = preview.Fields.FirstOrDefault(f => f.FieldKey == $"TaglineItem{numberPart}Persian");
                    var englishValue = english.SelectedValue!.Trim();
                    var persianValue = string.IsNullOrWhiteSpace(persian?.SelectedValue) ? null : persian.SelectedValue!.Trim();
                    var englishSource = english.SelectedProvider ?? "Manual";
                    var persianSource = persianValue is null ? null : persian?.SelectedProvider ?? "Manual";
                    await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO MovieTaglines
                        (MovieId, SequenceNumber, TextEnglish, TextPersian, EnglishProvider, PersianProvider, CreatedUtc, UpdatedUtc)
                    VALUES ({movie.Id}, {sequence}, {englishValue}, {persianValue}, {englishSource}, {persianSource}, {now.ToString("O")}, {now.ToString("O")})
                    ON CONFLICT(MovieId, SequenceNumber) DO UPDATE SET
                        TextEnglish=excluded.TextEnglish,
                        TextPersian=COALESCE(excluded.TextPersian, MovieTaglines.TextPersian),
                        EnglishProvider=excluded.EnglishProvider,
                        PersianProvider=COALESCE(excluded.PersianProvider, MovieTaglines.PersianProvider),
                        UpdatedUtc=excluded.UpdatedUtc;
                    """, cancellationToken);
                }

                // Keep top-star selection at movie-credit level and limit it to three cast records.
                var selectedTopStars = preview.Credits.Where(x => x.IsSelected && x.CreditType == "Cast" && x.IsTopStar).ToArray();
                if (selectedTopStars.Length > 3)
                    throw new InvalidOperationException("No more than three cast members can be marked as featured stars.");
                // Clear stale marks for cast members previously imported for this movie.
                var storedCast = await db.MovieCredits.Where(x => x.MovieId == movie.Id && x.CreditType == "Cast").ToListAsync(cancellationToken);
                foreach (var stored in storedCast) stored.IsTopStar = false;

                // Persist only credits explicitly selected in the preview. Person rows are
                // de-duplicated by IMDb ID first, then TMDB ID; names are a last-resort match.
                foreach (var credit in preview.Credits.Where(x => x.IsSelected))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    credit.ApplySourceSelection();
                    Person? person = credit.ExistingPersonId.HasValue
                        ? await db.People.FirstOrDefaultAsync(x => x.Id == credit.ExistingPersonId.Value, cancellationToken)
                        : null;
                    if (person is null && !string.IsNullOrWhiteSpace(credit.ImdbPersonId))
                        person = await db.People.FirstOrDefaultAsync(x => x.ImdbId == credit.ImdbPersonId, cancellationToken);
                    if (person is null && credit.TmdbPersonId.HasValue)
                        person = await db.People.FirstOrDefaultAsync(x => x.TmdbId == credit.TmdbPersonId, cancellationToken);
                    if (person is null)
                        person = await db.People.FirstOrDefaultAsync(x => x.Name == credit.NameEnglish, cancellationToken);

                    var isNewPerson = person is null;
                    if (isNewPerson)
                    {
                        person = new Person
                        {
                            Name = credit.NameEnglish,
                            NameLocalized = credit.NamePersian,
                            ImdbId = credit.ImdbPersonId,
                            TmdbId = credit.TmdbPersonId,
                            ProfilePath = null,
                            CreatedUtc = now,
                            UpdatedUtc = now
                        };
                        db.People.Add(person);
                        await db.SaveChangesAsync(cancellationToken);
                    }
                    if (isNewPerson)
                    {
                        // Editable person details; only persist dates when parsing is unambiguous.
                        // Display format: YYYY-MM-DD (ISO 8601), leave empty to preserve prior values.
                        if (DateTime.TryParseExact(credit.BirthDateText, "yyyy-MM-dd",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out var birthDate))
                            person.BirthDate = birthDate;
                        if (DateTime.TryParseExact(credit.DeathDateText, "yyyy-MM-dd",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out var deathDate))
                            person.DeathDate = deathDate;
                        if (!string.IsNullOrWhiteSpace(credit.PlaceOfBirth))
                            person.PlaceOfBirth = credit.PlaceOfBirth.Trim();
                        if (!string.IsNullOrWhiteSpace(credit.PlaceOfDeath))
                            person.PlaceOfDeath = credit.PlaceOfDeath.Trim();
                        if (!string.IsNullOrWhiteSpace(credit.DeathCause))
                            person.DeathCause = credit.DeathCause.Trim();
                        if (!string.IsNullOrWhiteSpace(credit.DeathCauseLocalized))
                            person.DeathCauseLocalized = credit.DeathCauseLocalized.Trim();
                        if (!string.IsNullOrWhiteSpace(credit.Height))
                            person.Height = credit.Height.Trim();

                        // Save only the explicitly selected person biography and its independent Persian translation.
                        // Never replace an existing biography with a missing provider value.
                        if (!string.IsNullOrWhiteSpace(credit.Biography))
                            person.Biography = credit.Biography;
                        if (!string.IsNullOrWhiteSpace(credit.BiographyPersian))
                            person.BiographyLocalized = credit.BiographyPersian;

                        if (!string.IsNullOrWhiteSpace(credit.SelectedProfileUrl))
                        {
                            var savedImage = await DownloadSelectedPersonPhotoAsync(credit.SelectedProfileUrl, cancellationToken);
                            if (savedImage is not null) person.ProfilePath = savedImage;
                        }
                    }
                    else if (credit.IsExistingPerson && credit.AutomaticMissingDetailsFillRequested &&
                             !credit.RefreshExistingPersonRequested && !credit.ExistingBiographyUpdateRequested)
                    {
                        // Bulk preview is NOT a manual overwrite authorization. Only fill
                        // still-empty database columns, preserving existing edits and photos.
                        var changed = false;
                        if (!person.BirthDate.HasValue && DateTime.TryParseExact(credit.BirthDateText, "yyyy-MM-dd",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out var missingBirthDate))
                        { person.BirthDate = missingBirthDate; changed = true; }
                        if (!person.DeathDate.HasValue && DateTime.TryParseExact(credit.DeathDateText, "yyyy-MM-dd",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out var missingDeathDate))
                        { person.DeathDate = missingDeathDate; changed = true; }
                        if (string.IsNullOrWhiteSpace(person.PlaceOfBirth) && !string.IsNullOrWhiteSpace(credit.PlaceOfBirth))
                        { person.PlaceOfBirth = credit.PlaceOfBirth.Trim(); changed = true; }
                        if (string.IsNullOrWhiteSpace(person.PlaceOfDeath) && !string.IsNullOrWhiteSpace(credit.PlaceOfDeath))
                        { person.PlaceOfDeath = credit.PlaceOfDeath.Trim(); changed = true; }
                        if (string.IsNullOrWhiteSpace(person.DeathCause) && !string.IsNullOrWhiteSpace(credit.DeathCause))
                        { person.DeathCause = credit.DeathCause.Trim(); changed = true; }
                        if (string.IsNullOrWhiteSpace(person.Height) && !string.IsNullOrWhiteSpace(credit.Height))
                        { person.Height = credit.Height.Trim(); changed = true; }
                        if (string.IsNullOrWhiteSpace(person.Biography) && !string.IsNullOrWhiteSpace(credit.Biography))
                        { person.Biography = credit.Biography; changed = true; }
                        if (string.IsNullOrWhiteSpace(person.BiographyLocalized) && !string.IsNullOrWhiteSpace(credit.BiographyPersian))
                        { person.BiographyLocalized = credit.BiographyPersian; changed = true; }
                        if (string.IsNullOrWhiteSpace(person.ProfilePath) && !string.IsNullOrWhiteSpace(credit.SelectedProfileUrl))
                        {
                            var image = await DownloadSelectedPersonPhotoAsync(credit.SelectedProfileUrl, cancellationToken);
                            if (image is not null) { person.ProfilePath = image; changed = true; }
                        }
                        if (changed) person.UpdatedUtc = now;
                    }
                    else if (credit.IsExistingPerson && credit.ExistingBiographyUpdateRequested && !credit.RefreshExistingPersonRequested)
                    {
                        // Explicit biography-only update: preserve all other persisted person fields.
                        if (!string.IsNullOrWhiteSpace(credit.Biography)) person.Biography = credit.Biography;
                        if (!string.IsNullOrWhiteSpace(credit.BiographyPersian)) person.BiographyLocalized = credit.BiographyPersian;
                        person.UpdatedUtc = now;
                    }
                    else if (credit.IsExistingPerson && credit.RefreshExistingPersonRequested && credit.PersonRefreshSucceeded)
                    {
                        // Existing person refresh is opt-in. Persist only non-empty refreshed values;
                        // an unavailable provider field never clears a previously stored value.
                        if (DateTime.TryParseExact(credit.BirthDateText, "yyyy-MM-dd",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out var refreshedBirthDate))
                            person.BirthDate = refreshedBirthDate;
                        if (DateTime.TryParseExact(credit.DeathDateText, "yyyy-MM-dd",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out var refreshedDeathDate))
                            person.DeathDate = refreshedDeathDate;
                        if (!string.IsNullOrWhiteSpace(credit.PlaceOfBirth)) person.PlaceOfBirth = credit.PlaceOfBirth.Trim();
                        if (!string.IsNullOrWhiteSpace(credit.PlaceOfDeath)) person.PlaceOfDeath = credit.PlaceOfDeath.Trim();
                        if (!string.IsNullOrWhiteSpace(credit.DeathCause)) person.DeathCause = credit.DeathCause.Trim();
                        if (!string.IsNullOrWhiteSpace(credit.DeathCauseLocalized)) person.DeathCauseLocalized = credit.DeathCauseLocalized.Trim();
                        if (!string.IsNullOrWhiteSpace(credit.Height)) person.Height = credit.Height.Trim();
                        if (!string.IsNullOrWhiteSpace(credit.Biography)) person.Biography = credit.Biography;
                        if (!string.IsNullOrWhiteSpace(credit.BiographyPersian)) person.BiographyLocalized = credit.BiographyPersian;
                        if (!string.IsNullOrWhiteSpace(credit.SelectedProfileUrl))
                        {
                            var refreshedImage = await DownloadSelectedPersonPhotoAsync(credit.SelectedProfileUrl, cancellationToken);
                            if (refreshedImage is not null) person.ProfilePath = refreshedImage;
                        }
                        person.UpdatedUtc = now;
                    }

                    // Basic person facts: direct edits to either title in the preview are saved
                    // at final confirmation, without a dedicated death-cause approval step.
                    // Unedited provider values cannot overwrite the existing database record.
                    if (!isNewPerson && credit.IsExistingPerson)
                    {
                        if (credit.DeathCauseEdited)
                        {
                            person.DeathCause = string.IsNullOrWhiteSpace(credit.DeathCause) ? null : credit.DeathCause.Trim();
                            person.UpdatedUtc = now;
                        }
                        if (credit.DeathCauseLocalizedEdited)
                        {
                            person.DeathCauseLocalized = string.IsNullOrWhiteSpace(credit.DeathCauseLocalized) ? null : credit.DeathCauseLocalized.Trim();
                            person.UpdatedUtc = now;
                        }
                    }

                    var existingCredit = await db.MovieCredits.FirstOrDefaultAsync(x =>
                        x.MovieId == movie.Id && x.PersonId == person.Id && x.CreditType == credit.CreditType &&
                        x.CharacterName == credit.CharacterName && x.Job == credit.Job, cancellationToken);
                    if (existingCredit is null)
                        db.MovieCredits.Add(new MovieCredit
                        {
                            MovieId = movie.Id,
                            PersonId = person.Id,
                            CreditType = credit.CreditType,
                            CharacterName = credit.CharacterName,
                            CharacterNamePersian = string.IsNullOrWhiteSpace(credit.CharacterNamePersian) ? null : credit.CharacterNamePersian.Trim(),
                            Job = credit.Job,
                            Department = credit.Department,
                            SortOrder = credit.SortOrder,
                            IsTopStar = credit.CreditType == "Cast" && credit.IsTopStar,
                            CreatedUtc = now
                        });
                    else
                    {
                        if (credit.IsCharacterNamePersianEdited)
                            existingCredit.CharacterNamePersian = string.IsNullOrWhiteSpace(credit.CharacterNamePersian)
                                ? null : credit.CharacterNamePersian.Trim();
                        existingCredit.SortOrder = credit.SortOrder;
                        existingCredit.IsTopStar = credit.CreditType == "Cast" && credit.IsTopStar;
                    }
                }
                await db.SaveChangesAsync(cancellationToken);

                // Persist only production companies explicitly selected in the review grid.
                foreach (var companyPreview in preview.Companies.Where(x => x.IsSelected && !string.IsNullOrWhiteSpace(x.NameEnglish)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    companyPreview.ApplySourceSelection();
                    var company = companyPreview.TmdbId > 0
                        ? await db.ProductionCompanies.FirstOrDefaultAsync(x => x.TmdbId == companyPreview.TmdbId, cancellationToken)
                        : null;
                    if (company is null && !string.IsNullOrWhiteSpace(companyPreview.ImdbId))
                        company = await db.ProductionCompanies.FirstOrDefaultAsync(x => x.ImdbId == companyPreview.ImdbId, cancellationToken);
                    company ??= await db.ProductionCompanies.FirstOrDefaultAsync(x => x.NameEnglish == companyPreview.NameEnglish, cancellationToken);
                    if (company is null)
                    {
                        company = new ProductionCompany { NameEnglish = companyPreview.NameEnglish, CreatedUtc = now };
                        db.ProductionCompanies.Add(company);
                    }
                    company.NameEnglish = companyPreview.NameEnglish;
                    company.ImdbId ??= string.IsNullOrWhiteSpace(companyPreview.ImdbId) ? null : companyPreview.ImdbId;
                    company.TmdbId ??= companyPreview.TmdbId > 0 ? companyPreview.TmdbId : null;
                    if (!string.IsNullOrWhiteSpace(companyPreview.NamePersian)) company.NamePersian = companyPreview.NamePersian;
                    if (!string.IsNullOrWhiteSpace(companyPreview.CountryCode)) company.CountryCode = companyPreview.CountryCode;
                    if (!string.IsNullOrWhiteSpace(companyPreview.LogoPath)) company.LogoPath = companyPreview.LogoPath;
                    if (!string.IsNullOrWhiteSpace(companyPreview.Homepage)) company.Homepage = companyPreview.Homepage;
                    company.UpdatedUtc = now;
                    await db.SaveChangesAsync(cancellationToken);

                    // Import the actual logo bytes, not just TMDB's relative logo_path.
                    // Keep the raw source path if the image host is unavailable so the
                    // user can retry later from the company editor.
                    if (!string.IsNullOrWhiteSpace(company.LogoPath))
                    {
                        try
                        {
                            var localLogo = await CompanyLogoStorageService.SaveAsync(
                                company.Id, company.LogoPath, cancellationToken);
                            if (!string.IsNullOrWhiteSpace(localLogo))
                            {
                                company.LogoPath = localLogo;
                                await db.SaveChangesAsync(cancellationToken);
                            }
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex) when (ex is HttpRequestException or IOException or
                                                   UnauthorizedAccessException or TaskCanceledException)
                        {
                            System.Diagnostics.Trace.TraceWarning(
                                $"Company {company.Id} logo was not stored locally: {ex.Message}");
                        }
                    }
                    var link = await db.MovieProductionCompanies.FirstOrDefaultAsync(x => x.MovieId == movie.Id && x.ProductionCompanyId == company.Id, cancellationToken);
                    if (link is null) db.MovieProductionCompanies.Add(new MovieProductionCompany { MovieId = movie.Id, ProductionCompanyId = company.Id, SortOrder = companyPreview.SortOrder });
                    else link.SortOrder = companyPreview.SortOrder;
                }
                await db.SaveChangesAsync(cancellationToken);

                // Official TMDB collections are globally de-duplicated by TMDB ID and remain
                // separate from user-created MovieCollection playlists. Only the reviewed
                // collection candidate is committed.
                if (preview.Collection is { IsSelected: true, TmdbId: > 0 } collectionPreview)
                {
                    var collection = await db.MovieSagaCollections.FirstOrDefaultAsync(
                        x => x.TmdbId == collectionPreview.TmdbId, cancellationToken);
                    if (collection is null)
                    {
                        collection = new MovieSagaCollection { TmdbId = collectionPreview.TmdbId };
                        db.MovieSagaCollections.Add(collection);
                    }
                    if (string.IsNullOrWhiteSpace(collection.NameEnglish)) collection.NameEnglish = collectionPreview.NameEnglish;
                    if (!string.IsNullOrWhiteSpace(collectionPreview.NamePersian)) collection.NamePersian = collectionPreview.NamePersian;
                    if (!string.IsNullOrWhiteSpace(collectionPreview.OverviewEnglish)) collection.OverviewEnglish = collectionPreview.OverviewEnglish;
                    if (!string.IsNullOrWhiteSpace(collectionPreview.OverviewPersian)) collection.OverviewPersian = collectionPreview.OverviewPersian;
                    // Persist collection artwork independently from the film poster. Old imports
                    // stored TMDB's relative /abc.jpg as PosterPath, which WPF cannot open.
                    // Download first; if TMDB is offline keep the source path for recovery,
                    // but never replace a valid existing local file with an unverified URL.
                    collection.PosterPath = await StoreCollectionArtworkOrKeepAsync(
                        collection.TmdbId, "poster", collection.PosterPath, collectionPreview.PosterPath, cancellationToken);
                    collection.BackdropPath = await StoreCollectionArtworkOrKeepAsync(
                        collection.TmdbId, "backdrop", collection.BackdropPath, collectionPreview.BackdropPath, cancellationToken);
                    collection.UpdatedUtc = now;
                    await db.SaveChangesAsync(cancellationToken);

                    var collectionLink = await db.MovieSagaCollectionItems.FirstOrDefaultAsync(
                        x => x.MovieSagaCollectionId == collection.Id && x.MovieId == movie.Id, cancellationToken);
                    if (collectionLink is null)
                        db.MovieSagaCollectionItems.Add(new MovieSagaCollectionItem
                        { MovieSagaCollectionId = collection.Id, MovieId = movie.Id, SortOrder = collectionPreview.SortOrder });
                    else collectionLink.SortOrder = collectionPreview.SortOrder;
                    await db.SaveChangesAsync(cancellationToken);
                }

                foreach (var change in changes)
                {
                    var source = await db.MetadataFieldSources.FirstOrDefaultAsync(x =>
                        x.EntityType == "Movie" && x.EntityId == movie.Id && x.FieldName == change.Field, cancellationToken);
                    if (source is null)
                    {
                        source = new MetadataFieldSource { EntityType = "Movie", EntityId = movie.Id, FieldName = change.Field };
                        db.MetadataFieldSources.Add(source);
                    }
                    source.Provider = change.Provider;
                    source.ProviderItemId = change.ProviderItemId;
                    source.IsUserLocked = change.Locked;
                    source.UpdatedUtc = now;

                    db.MetadataChangeLogs.Add(new MetadataChangeLog
                    {
                        CatalogType = "Movie",
                        CatalogItemId = movie.Id,
                        FieldName = change.Field,
                        OldValue = change.OldValue,
                        NewValue = change.NewValue,
                        SourceProvider = change.Provider,
                        ChangeType = isNew ? "Import" : "MetadataUpdate",
                        ActorProfileId = AuditActorContext.ProfileId,
                        ChangedUtc = now
                    });

                    // Keep the approved value and provider snapshot even when the catalog entity
                    // does not yet expose a dedicated column (for example, Taglines).
                    db.MetadataRecords.Add(new MetadataRecord
                    {
                        CatalogType = "Movie",
                        CatalogItemId = movie.Id,
                        Provider = change.Provider,
                        ProviderItemId = change.ProviderItemId ??
                            (change.Provider == "Manual" ? "manual" : preview.ImdbId ?? preview.TmdbId?.ToString() ?? "unknown"),
                        FieldName = change.Field,
                        FieldValue = change.NewValue,
                        RetrievedUtc = now
                    });

                    if (change.Field is "ImdbRating" or "TmdbRating" or "RottenTomatoesCriticScore" or "RottenTomatoesAudienceScore"
                        && double.TryParse(change.NewValue, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var score))
                    {
                        var providerName = change.Field.StartsWith("Imdb", StringComparison.Ordinal) ? "IMDb" :
                            change.Field.StartsWith("Tmdb", StringComparison.Ordinal) ? "TMDB" : "RottenTomatoes";
                        db.ExternalRatingSnapshots.Add(new ExternalRatingSnapshot
                        {
                            MovieId = movie.Id,
                            Provider = providerName,
                            ScoreType = change.Field,
                            Score = score,
                            ScaleMaximum = providerName == "RottenTomatoes" ? 100 : 10,
                            CapturedUtc = now
                        });
                    }
                }

                // Persist the four IMDb award counters in the canonical cache read by
                // MovieEditorWindow. The generic preview MetadataRecords above use field
                // names such as OscarWins and were invisible to that reader.
                // Run inside the movie import transaction so the counters survive restart.
                if (!string.IsNullOrWhiteSpace(movie.ImdbId))
                {
                    int? ApprovedAward(string key)
                    {
                        var value = changes.LastOrDefault(x => x.Field == key).NewValue;
                        return int.TryParse(value, System.Globalization.NumberStyles.None,
                            System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= 0
                            ? n : null;
                    }
                    var oscarWins = ApprovedAward("OscarWins");
                    var oscarNominations = ApprovedAward("OscarNominations");
                    var otherWins = ApprovedAward("OtherAwardWins");
                    var otherNominations = ApprovedAward("OtherAwardNominations");
                    var totalWins = ApprovedAward("TotalWins") ??
                        (oscarWins.HasValue && otherWins.HasValue ? oscarWins.Value + otherWins.Value : (int?)null);
                    var totalNominations = ApprovedAward("TotalNominations") ??
                        (oscarNominations.HasValue && otherNominations.HasValue ? oscarNominations.Value + otherNominations.Value : (int?)null);
                    var counters = new (string Name, int? Value)[]
                    {
                    ("oscarWins", oscarWins), ("oscarNominations", oscarNominations),
                    ("totalWins", totalWins), ("totalNominations", totalNominations)
                    };
                    const string prefix = "imdb.awards.verifiedSummary.";
                    var savedCounters = await db.MetadataRecords.Where(x =>
                        x.CatalogType == "Movie" && x.CatalogItemId == movie.Id &&
                        x.Provider == "IMDb" && x.ProviderItemId == movie.ImdbId &&
                        x.FieldName.StartsWith(prefix)).ToListAsync(cancellationToken);
                    foreach (var (name, value) in counters)
                    {
                        if (!value.HasValue) continue; // Unknown must never overwrite known.
                        var key = prefix + name;
                        var record = savedCounters.OrderByDescending(x => x.RetrievedUtc)
                            .FirstOrDefault(x => x.FieldName == key);
                        if (record is null)
                        {
                            record = new MetadataRecord
                            {
                                CatalogType = "Movie",
                                CatalogItemId = movie.Id,
                                Provider = "IMDb",
                                ProviderItemId = movie.ImdbId,
                                FieldName = key
                            };
                            db.MetadataRecords.Add(record);
                        }
                        record.FieldValue = value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        record.RetrievedUtc = now;
                    }
                }

                await SyncDomainJournal.RecordAsync(db, "Movie", SyncDomainJournal.MovieKey(movie),
                    "Upsert", SyncDomainJournal.Snapshot(movie), cancellationToken);

                var session = await db.MetadataImportSessions.FirstOrDefaultAsync(x => x.Id == preview.SessionId, cancellationToken);
                if (session is null)
                {
                    session = new MetadataImportSession
                    {
                        Id = preview.SessionId,
                        EntityType = "Movie",
                        Query = preview.Query,
                        CreatedUtc = preview.CreatedUtc,
                        ExpiresUtc = preview.ExpiresUtc
                    };
                    db.MetadataImportSessions.Add(session);
                }
                session.Status = "Imported";
                session.ResolvedPreviewJson = JsonSerializer.Serialize(preview);
                session.FieldSelectionsJson = JsonSerializer.Serialize(preview.Fields.Select(x => new
                {
                    x.FieldKey,
                    x.SelectedProvider,
                    x.SelectedValue,
                    x.IsUserLocked
                }));

                // Save approved award rows with the movie in the same transaction.
                // A failed/empty IMDb response never deletes previously stored awards.
                if (preview.DetailedAwards is { } detailedAwards)
                {
                    foreach (var award in detailedAwards.Items.Where(x => x.IsSelected && !string.IsNullOrWhiteSpace(x.AwardText)))
                    {
                        await MovieAwardsStore.UpsertAsync(db, movie.Id, award, detailedAwards, cancellationToken);
                    }
                }
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return movie;
            }
            catch (DbUpdateException ex)
            {
                Debug.WriteLine(ex.GetBaseException().Message);

                foreach (var entry in ex.Entries)
                {
                    Debug.WriteLine($"Entity: {entry.Entity.GetType().Name}");
                    Debug.WriteLine($"State: {entry.State}");
                    foreach (var property in entry.Properties)
                    {
                        Debug.WriteLine(
                            $"{property.Metadata.Name}: {property.CurrentValue}");
                    }
                }


                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }
        finally
        {
            AuditActorContext.SuppressedEntityType = previousSuppressedEntity;
        }
    }

    private async Task PersistSelectedMovieRelationsAsync(Movie movie, MetadataImportPreview preview,
        DateTime now, CancellationToken cancellationToken)
    {
        static string[] SplitValues(string? value, bool splitComma = false) => (value ?? string.Empty)
            .Split(splitComma ? new[] { '\r', '\n', ',', ';', '|', '•' } : new[] { '\r', '\n', ';', '|', '•' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => x.Length is > 0 and <= 160)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var genreField = preview.Fields.FirstOrDefault(x => x.FieldKey == "Genres");
        if (genreField is not null && !string.IsNullOrWhiteSpace(genreField.SelectedValue))
        {
            var selectedNames = SplitValues(genreField.SelectedValue, splitComma: true);
            var selectedIds = new HashSet<int>();
            foreach (var name in selectedNames)
            {
                var genre = await db.MovieGenres.FirstOrDefaultAsync(x => x.NameEnglish == name, cancellationToken);
                if (genre is null)
                {
                    genre = new MovieGenre { NameEnglish = name };
                    db.MovieGenres.Add(genre);
                    await db.SaveChangesAsync(cancellationToken);
                }
                selectedIds.Add(genre.Id);
                var link = await db.MovieGenreLinks.FirstOrDefaultAsync(x => x.MovieId == movie.Id && x.MovieGenreId == genre.Id, cancellationToken);
                if (link is null) db.MovieGenreLinks.Add(new MovieGenreLink { MovieId = movie.Id, MovieGenreId = genre.Id });
            }
            var staleGenreLinks = await db.MovieGenreLinks
                .Where(x => x.MovieId == movie.Id && !selectedIds.Contains(x.MovieGenreId)).ToListAsync(cancellationToken);
            db.MovieGenreLinks.RemoveRange(staleGenreLinks);
            movie.GenresJson = JsonSerializer.Serialize(selectedNames);
        }

        await new MetadataReferenceWriter(db).PersistAsync(movie.Id, preview.References,
            preview.Fields.FirstOrDefault(x => x.FieldKey == "OriginalLanguage")?.SelectedValue,
            cancellationToken);
        var selectedCountries = preview.References.Where(x => x.Kind == "Country" && x.IsSelected &&
                !string.IsNullOrWhiteSpace(x.ExternalId) && System.Text.RegularExpressions.Regex.IsMatch(x.ExternalId, "^[A-Za-z]{2}$"))
            .Select(x => x.ExternalId!.ToUpperInvariant()).Distinct(StringComparer.Ordinal).ToArray();
        if (selectedCountries.Length > 0)
        {
            movie.CountryCodes = string.Join(",", selectedCountries);
            var staleCountryLinks = await db.MovieCountryLinks
                .Where(x => x.MovieId == movie.Id && !selectedCountries.Contains(x.CountryCode))
                .ToListAsync(cancellationToken);
            db.MovieCountryLinks.RemoveRange(staleCountryLinks);
        }


    }

    private static async Task<string?> DownloadSelectedPersonPhotoAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.Host is not ("image.tmdb.org" or "m.media-amazon.com" or "images-na.ssl-images-amazon.com"))
            return null;
        var downloadUri = MetadataImageDownloadPolicy.ForPerson(uri);
        string? destination = null;
        bool completed = false;
        try
        {
            using var response = await ImageClient.GetAsync(downloadUri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is > 10_000_000)
                return null;
            var extension = response.Content.Headers.ContentType?.MediaType switch
            {
                "image/jpeg" => ".jpg",
                "image/png" => ".png",
                "image/webp" => ".webp",
                _ => ""
            };
            if (extension.Length == 0) return null;
            var folder = Path.Combine(DatabaseBootstrapper.DataDirectory, "Images", "People");
            Directory.CreateDirectory(folder);
            destination = Path.Combine(folder, $"metadata_{Guid.NewGuid():N}{extension}");
            await using (var input = await response.Content.ReadAsStreamAsync(ct))
            await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await MetadataImageDownloadPolicy.CopyLimitedAsync(input, output, 10_000_000, ct);
            completed = true;
            return destination;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (HttpRequestException) { return null; }
        catch (IOException) { return null; }
        finally
        {
            // Never keep a partial image when the HTTP stream fails or exceeds the limit.
            if (!completed && destination is not null && File.Exists(destination))
                File.Delete(destination);
        }
    }

    private async Task PersistSelectedArtworkAsync(Movie movie, MetadataImportPreview preview,
        DateTime now, CancellationToken cancellationToken)
    {
        var artwork = new[]
        {
            (Key: "PosterEnglish", Type: "Poster", Language: "en", Folder: "Posters"),
            (Key: "PosterPersian", Type: "Poster", Language: "fa", Folder: "Posters"),
            (Key: "Backdrop", Type: "Backdrop", Language: (string?)null, Folder: "Backdrops")
        };

        foreach (var item in artwork)
        {
            var field = preview.Fields.FirstOrDefault(x => x.FieldKey == item.Key);
            var source = field?.SelectedValue;
            if (string.IsNullOrWhiteSpace(source)) continue;
            var provider = field?.SelectedProvider ?? "TMDB";
            var existing = await db.PosterAssets.FirstOrDefaultAsync(x =>
                x.CatalogType == "Movie" && x.CatalogItemId == movie.Id && x.AssetType == item.Type &&
                x.LanguageCode == item.Language && x.SourceUrl == source, cancellationToken);
            if (existing is not null && File.Exists(existing.LocalPath))
            {
                if (item.Key == "PosterEnglish" && string.IsNullOrWhiteSpace(movie.PosterPath))
                    movie.PosterPath = existing.LocalPath;
                if (item.Key == "Backdrop") movie.BackdropPath = existing.LocalPath;
                continue;
            }

            var url = source.StartsWith("/", StringComparison.Ordinal)
                ? "https://image.tmdb.org/t/p/original" + source : source;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.Host is not ("image.tmdb.org" or "m.media-amazon.com" or "images-na.ssl-images-amazon.com"))
                continue;

            var downloadUri = MetadataImageDownloadPolicy.ForMovieArtwork(uri, item.Key == "Backdrop");
            using var response = await ImageClient.GetAsync(downloadUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is > 15_000_000)
            {
                if (item.Key == "PosterPersian")
                    throw new IOException($"دانلود پوستر فارسی ناموفق بود (HTTP {(int)response.StatusCode} یا حجم بیش از ۱۵ مگابایت). ");
                continue;
            }
            var extension = response.Content.Headers.ContentType?.MediaType switch
            {
                "image/jpeg" => ".jpg",
                "image/png" => ".png",
                "image/webp" => ".webp",
                _ => Path.GetExtension(uri.AbsolutePath).ToLowerInvariant()
            };
            if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp"))
            {
                if (item.Key == "PosterPersian") throw new IOException("فرمت فایل پوستر فارسی معتبر نیست.");
                continue;
            }
            var directory = Path.Combine(DatabaseBootstrapper.DataDirectory, "Images", item.Folder);
            Directory.CreateDirectory(directory);
            var localPath = Path.Combine(directory, $"metadata_{Guid.NewGuid():N}{extension}");
            try
            {
                await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
                await using (var output = new FileStream(localPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await MetadataImageDownloadPolicy.CopyLimitedAsync(input, output, 15_000_000, cancellationToken);
            }
            catch
            {
                if (File.Exists(localPath)) File.Delete(localPath);
                throw;
            }

            db.PosterAssets.Add(new PosterAsset
            {
                CatalogType = "Movie",
                CatalogItemId = movie.Id,
                AssetType = item.Type,
                LanguageCode = item.Language,
                LocalPath = localPath,
                SourceUrl = source,
                SourceProvider = provider,
                DownloadedUtc = now
            });
            if (item.Key == "PosterEnglish" && string.IsNullOrWhiteSpace(movie.PosterPath))
                movie.PosterPath = localPath;
            if (item.Key == "Backdrop") movie.BackdropPath = localPath;
        }
    }

    private static async Task<string?> StoreCollectionArtworkOrKeepAsync(
        int tmdbId, string type, string? currentPath, string? selectedPath, CancellationToken ct)
    {
        var source = !string.IsNullOrWhiteSpace(selectedPath) ? selectedPath : currentPath;
        if (string.IsNullOrWhiteSpace(source)) return currentPath;
        try
        {
            var stored = await MovieSagaArtworkStorageService.SaveAsync(tmdbId, type, source, ct);
            if (!string.IsNullOrWhiteSpace(stored)) return stored;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or
                                   UnauthorizedAccessException or TaskCanceledException)
        {
            System.Diagnostics.Trace.TraceWarning($"TMDB collection {tmdbId} {type} download failed: {ex.Message}");
        }
        if (!string.IsNullOrWhiteSpace(currentPath) && File.Exists(currentPath)) return currentPath;
        return source; // source retained for a future retry, NOT claimed to be a local image.
    }

    private static string? GetMovieField(Movie movie, string key) => key switch
    {
        "TitleEnglish" => movie.TitleOriginal,
        "TitlePersian" => movie.TitleLocalized,
        "OverviewEnglish" => movie.OverviewOriginal,
        "OverviewPersian" => movie.OverviewLocalized,
        "ReleaseDate" => movie.ReleaseYear?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "RuntimeMinutes" => movie.RuntimeMinutes?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "OriginalLanguage" => movie.OriginalLanguage,
        "Genres" => movie.GenresJson,
        "Certificate" => movie.AgeRating,
        "ImdbRating" => movie.ImdbRating?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "TmdbRating" => movie.TmdbRating?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "RottenTomatoesCriticScore" => movie.RottenTomatoesCriticScore?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "RottenTomatoesAudienceScore" => movie.RottenTomatoesAudienceScore?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => null
    };

    private static void SetMovieField(Movie movie, string key, string value)
    {
        switch (key)
        {
            case "TitleEnglish": movie.TitleOriginal = value; break;
            case "TitlePersian": movie.TitleLocalized = value; break;
            case "OverviewEnglish": movie.OverviewOriginal = value; break;
            case "OverviewPersian": movie.OverviewLocalized = value; break;
            case "ReleaseDate":
                if (DateTime.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var releaseDate))
                    movie.ReleaseYear = releaseDate.Year;
                else if (value.Length >= 4 && int.TryParse(value[..4], out var releaseYear) && releaseYear is >= 1888 and <= 2200)
                    movie.ReleaseYear = releaseYear;
                break;
            case "RuntimeMinutes":
                if (int.TryParse(value, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var runtime) && runtime > 0)
                    movie.RuntimeMinutes = runtime;
                break;
            case "OriginalLanguage": movie.OriginalLanguage = value; break;
            case "Genres":
                var genres = value.Split(new[] { ',', ';', '|', '\n', '\r' },
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                movie.GenresJson = JsonSerializer.Serialize(genres);
                break;
            case "Certificate": movie.AgeRating = value; break;
            case "ImdbRating": movie.ImdbRating = ParseScore(value, key); break;
            case "TmdbRating": movie.TmdbRating = ParseScore(value, key); break;
            case "RottenTomatoesCriticScore": movie.RottenTomatoesCriticScore = ParseScore(value, key); break;
            case "RottenTomatoesAudienceScore": movie.RottenTomatoesAudienceScore = ParseScore(value, key); break;
            case "StorylineEnglish":
            case "StorylinePersian":
                // Storyline is separate from Overview and persists via MetadataRecords and
                // MetadataFieldSources without overwriting the catalog movie summary.
                break;
            case "TaglineEnglish":
            case "TaglinePersian":
                // Taglines are retained in the import/session metadata until dedicated catalog columns are introduced.
                break;
            default:
                // Unknown fields are intentionally not written to arbitrary entity properties.
                break;
        }
    }

    private static double ParseScore(string value, string field)
    {
        if (!double.TryParse(value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var score))
            throw new InvalidOperationException($"Selected value for '{field}' is not a valid numeric score.");
        return score;
    }
}
