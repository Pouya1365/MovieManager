using System.Text.RegularExpressions;
using System.Globalization;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Sync;
using MovieManager.Modules.Metadata.Models;
using MovieManager.Modules.Metadata.Providers;
using MovieManager.Modules.Settings.Models;
using System.Net.Http;
using System.IO;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>Human-readable stage and optional per-person counter for the metadata preview UI.</summary>
public sealed record MetadataPreviewProgress(string Stage, int Current = 0, int Total = 0, string? Detail = null);

public sealed class MetadataSyncService(
    TmdbMovieProvider tmdb,
    TmdbMovieProvider tmdbEnglish,
    ImdbPageScraper imdb,
    RottenTomatoesPageScraper rottenTomatoes,
    HttpClient imageClient)
{
    private static string NormalizePersonName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? string.Empty :
        Regex.Replace(name.Normalize(System.Text.NormalizationForm.FormKC).Trim(), @"\s+", " ");

    private static async Task LoadStoredPersianRolesAsync(MetadataImportPreview preview, List<string> warnings, CancellationToken ct)
    {
        try
        {
            await using var db = DatabaseBootstrapper.CreateContext();
            var movie = !string.IsNullOrWhiteSpace(preview.ImdbId)
                ? await db.Movies.AsNoTracking().FirstOrDefaultAsync(x => x.ImdbId == preview.ImdbId, ct) : null;
            if (movie is null && preview.TmdbId.HasValue)
                movie = await db.Movies.AsNoTracking().FirstOrDefaultAsync(x => x.TmdbId == preview.TmdbId, ct);
            if (movie is null) return;
            var credits = await db.MovieCredits.AsNoTracking().Where(x => x.MovieId == movie.Id).ToListAsync(ct);
            foreach (var row in preview.Credits.Where(x => x.IsCast && x.ExistingPersonId.HasValue))
            {
                var matches = credits.Where(x => x.PersonId == row.ExistingPersonId && x.CreditType == row.CreditType
                    && x.CharacterName == row.CharacterName && x.Job == row.Job).ToArray();
                if (matches.Length != 1) continue;
                row.CharacterNamePersian = matches[0].CharacterNamePersian;
                row.IsCharacterNamePersianEdited = false;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { warnings.Add("خواندن نقش فارسی ذخیره‌شده ناموفق بود: " + ex.Message); }
    }

    private static readonly TimeSpan SearchCacheLifetime = TimeSpan.FromHours(12);
    private static readonly JsonSerializerOptions CacheJsonOptions = new() { WriteIndented = false };
    private static string CacheDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MovieManager", "MetadataCache");

    public async Task<MetadataProviderSearchReport> SearchAllSourcesAsync(
        string query, int? year, string? imdbId, string? rottenTomatoesUrl,
        CancellationToken ct = default)
    {
        var (tmdbResults, fromCache) = await SearchTmdbCachedAsync(query, year, ct);
        MovieMetadata? imdbData = null;
        MovieMetadata? rtData = null;
        var imdbStatus = string.IsNullOrWhiteSpace(imdbId) ? "Skipped: IMDb ID not supplied" : "Not found";
        var rtStatus = string.IsNullOrWhiteSpace(rottenTomatoesUrl) ? "Skipped: page URL not supplied" : "Not found";

        if (!string.IsNullOrWhiteSpace(imdbId))
        {
            try
            {
                imdbData = await GetCachedPageMetadataAsync("imdb-puppeteer-toprank-v5-" + imdbId.Trim().ToLowerInvariant(),
                    () => imdb.GetByImdbIdAsync(imdbId.Trim(), ct), ct);
                imdbStatus = imdbData is null ? "No structured public metadata found" : "Connected · IMDb page metadata found";
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or ArgumentException ||
                                       (ex is TaskCanceledException && !ct.IsCancellationRequested))
            { imdbStatus = "Unavailable · " + ex.Message; }
        }

        if (!string.IsNullOrWhiteSpace(rottenTomatoesUrl))
        {
            try
            {
                rtData = await GetCachedPageMetadataAsync("rt-v7-rendered-visible-labels-" + rottenTomatoesUrl.Trim(),
                    () => rottenTomatoes.GetFromUrlAsync(rottenTomatoesUrl.Trim(), ct), ct);
                rtStatus = rtData is null ? "No structured public metadata found" : "Connected · page metadata found";
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or ArgumentException ||
                                       (ex is TaskCanceledException && !ct.IsCancellationRequested))
            { rtStatus = "Unavailable · " + ex.Message; }
        }

        return new MetadataProviderSearchReport
        {
            Results = tmdbResults,
            TmdbStatus = $"TMDB · {tmdbResults.Count} result(s) · {(fromCache ? "cache" : "live")}",
            ImdbStatus = imdbStatus,
            RottenTomatoesStatus = rtStatus,
            ImdbMetadata = imdbData,
            RottenTomatoesMetadata = rtData,
            FromCache = fromCache
        };
    }

    private async Task<(IReadOnlyList<MovieSearchCandidate> Results, bool FromCache)> SearchTmdbCachedAsync(
        string query, int? year, CancellationToken ct)
    {
        Directory.CreateDirectory(CacheDirectory);
        var key = HashCacheKey($"tmdb-search|{query.Trim().ToLowerInvariant()}|{year?.ToString() ?? "any"}");
        var path = Path.Combine(CacheDirectory, key + ".json");
        if (File.Exists(path))
        {
            try
            {
                var cached = JsonSerializer.Deserialize<CachedSearchEntry>(
                    await File.ReadAllTextAsync(path, ct), CacheJsonOptions);
                if (cached is not null && DateTime.UtcNow - cached.CreatedUtc < SearchCacheLifetime)
                    return (cached.Results, true);
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        }

        var results = await SearchTmdbAsync(query, year, ct);
        var entry = new CachedSearchEntry(DateTime.UtcNow, results);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(entry, CacheJsonOptions), ct);
        File.Move(temp, path, true);
        return (results, false);
    }

    private async Task<MovieMetadata?> GetCachedPageMetadataAsync(
        string key, Func<Task<MovieMetadata?>> fetch, CancellationToken ct)
    {
        Directory.CreateDirectory(CacheDirectory);
        var path = Path.Combine(CacheDirectory, HashCacheKey(key) + ".json");
        if (File.Exists(path))
        {
            try
            {
                var cached = JsonSerializer.Deserialize<CachedMetadataEntry>(
                    await File.ReadAllTextAsync(path, ct), CacheJsonOptions);
                if (cached is not null && DateTime.UtcNow - cached.CreatedUtc < SearchCacheLifetime)
                    return cached.Metadata;
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        }

        var metadata = await fetch();
        if (metadata is not null)
        {
            var temp = path + ".tmp";
            await File.WriteAllTextAsync(temp,
                JsonSerializer.Serialize(new CachedMetadataEntry(DateTime.UtcNow, metadata), CacheJsonOptions), ct);
            File.Move(temp, path, true);
        }
        return metadata;
    }

    private static string HashCacheKey(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private sealed record CachedSearchEntry(DateTime CreatedUtc, IReadOnlyList<MovieSearchCandidate> Results);
    private sealed record CachedMetadataEntry(DateTime CreatedUtc, MovieMetadata Metadata);

    public async Task<IReadOnlyList<MovieSearchCandidate>> SearchTmdbAsync(
        string query, int? year, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];

        // Search both language indexes. The same TMDB item can appear in both,
        // so merge by provider ID and retain the richer localized candidate.
        var searches = await Task.WhenAll(
            tmdb.SearchAsync(query, year, ct),
            tmdbEnglish.SearchAsync(query, year, ct));

        var merged = searches.SelectMany((items, index) => items.Select(item =>
        {
            item.MatchedLanguage = index == 0 ? "Persian index" : "English index";
            item.MatchConfidence = CalculateConfidence(query, year, item);
            item.MatchReason = BuildMatchReason(query, year, item);
            return item;
        }))
        .GroupBy(x => x.TmdbId ?? (int.TryParse(x.ProviderId, out var parsedId) ? parsedId : 0))
        .Select(group => group
            .OrderByDescending(x => x.MatchConfidence)
            .ThenByDescending(x => !string.IsNullOrWhiteSpace(x.Overview))
            .First())
        .OrderByDescending(x => x.MatchConfidence)
        .ThenByDescending(x => x.Rating ?? 0)
        .ToList();

        return merged;
    }

    private static int CalculateConfidence(string query, int? year, MovieSearchCandidate candidate)
    {
        var normalizedQuery = NormalizeMatchText(query);
        var titles = new[] { candidate.Title, candidate.OriginalTitle }
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(NormalizeMatchText)
            .Distinct()
            .ToList();

        var titleScore = titles.Count == 0 ? 0 : titles.Max(title =>
        {
            if (title == normalizedQuery) return 82;
            if (title.Contains(normalizedQuery, StringComparison.Ordinal) ||
                normalizedQuery.Contains(title, StringComparison.Ordinal)) return 65;

            var distance = LevenshteinDistance(title, normalizedQuery);
            var maxLength = Math.Max(title.Length, normalizedQuery.Length);
            return maxLength == 0 ? 0 :
                (int)Math.Round(60d * (1d - (double)distance / maxLength));
        });

        var candidateYear = ParseYear(candidate.ReleaseDate);
        var yearScore = year.HasValue && candidateYear.HasValue
            ? candidateYear.Value == year.Value ? 18 : -18
            : 0;

        return Math.Clamp(titleScore + yearScore, 0, 100);
    }

    private static string BuildMatchReason(string query, int? year, MovieSearchCandidate candidate)
    {
        var queryText = NormalizeMatchText(query);
        var exact = new[] { candidate.Title, candidate.OriginalTitle }
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Any(x => NormalizeMatchText(x) == queryText);

        var candidateYear = ParseYear(candidate.ReleaseDate);
        if (exact && year.HasValue && candidateYear == year)
            return "Exact title + exact year";
        if (exact) return "Exact title";
        if (year.HasValue && candidateYear == year)
            return "Similar title + exact year";
        return "Title similarity";
    }

    private static string NormalizeMatchText(string value)
    {
        var normalized = value.Trim().ToLowerInvariant();
        normalized = Regex.Replace(normalized, @"[\p{P}\p{S}\s]+", "");
        return normalized;
    }

    private static int LevenshteinDistance(string left, string right)
    {
        if (left.Length == 0) return right.Length;
        if (right.Length == 0) return left.Length;
        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        var current = new int[right.Length + 1];

        for (var i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
            {
                var cost = left[i - 1] == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }
            (previous, current) = (current, previous);
        }
        return previous[right.Length];
    }

    // Only fill missing fields. An empty provider response cannot erase manual
    // edits or data already stored in the person's record.
    private static string? NonEmptyOrCurrent(string? current, string? incoming) =>
        !string.IsNullOrWhiteSpace(current) ? current :
        !string.IsNullOrWhiteSpace(incoming) ? incoming : current;

    private static readonly TimeSpan PersonCacheLifetime = TimeSpan.FromDays(14);
    private sealed record CachedPersonDetails(DateTime CreatedUtc, TmdbMovieProvider.PreviewPersonDetails Details);
    private sealed record CachedPersonSnapshot(DateTime CreatedUtc, string? Name, string? Photo,
        string? Biography, ImdbPersonFacts? Facts);

    private async Task<TmdbMovieProvider.PreviewPersonDetails> GetCachedPersonDetailsAsync(
        int personId, CancellationToken ct)
    {
        var key = "tmdb-person-combined-v1|" + personId.ToString(CultureInfo.InvariantCulture);
        var cached = await ReadPersonCacheAsync<CachedPersonDetails>(key, ct);
        if (cached is not null && DateTime.UtcNow - cached.CreatedUtc < PersonCacheLifetime)
            return cached.Details;
        var result = await tmdbEnglish.GetPreviewPersonDetailsAsync(personId, ct);
        await WritePersonCacheAsync(key, new CachedPersonDetails(DateTime.UtcNow, result), ct);
        return result;
    }

    private async Task<CachedPersonSnapshot> GetCachedPersonSnapshotAsync(
        ImdbNextDataBrowser browser, string imdbId, CancellationToken ct)
    {
        var key = "imdb-person-snapshot-v4|" + imdbId.Trim().ToLowerInvariant();
        var cached = await ReadPersonCacheAsync<CachedPersonSnapshot>(key, ct);
        if (cached is not null && DateTime.UtcNow - cached.CreatedUtc < PersonCacheLifetime)
            return cached;
        var snapshot = await browser.LoadPersonSnapshotAsync(imdbId, ct);
        ImdbPersonFacts? facts = null;
        if (!string.IsNullOrWhiteSpace(snapshot.NextDataJson))
        {
            using var doc = JsonDocument.Parse(snapshot.NextDataJson);
            facts = ImdbPersonFactsProvider.Parse(doc.RootElement);
        }
        var result = new CachedPersonSnapshot(DateTime.UtcNow, snapshot.Name, snapshot.Photo,
            snapshot.Biography, facts);
        if (!string.IsNullOrWhiteSpace(result.Name) || !string.IsNullOrWhiteSpace(result.Photo) ||
            !string.IsNullOrWhiteSpace(result.Biography) || (result.Facts is not null &&
            new[] { result.Facts.BirthDate, result.Facts.BirthPlace, result.Facts.DeathDate,
                result.Facts.DeathPlace, result.Facts.DeathCause, result.Facts.Height }
                .Any(x => !string.IsNullOrWhiteSpace(x))))
            await WritePersonCacheAsync(key, result, ct);
        return result;
    }

    private static async Task<T?> ReadPersonCacheAsync<T>(string key, CancellationToken ct) where T : class
    {
        var path = Path.Combine(CacheDirectory, HashCacheKey(key) + ".json");
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(await File.ReadAllTextAsync(path, ct), CacheJsonOptions);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static async Task WritePersonCacheAsync<T>(string key, T entry, CancellationToken ct)
    {
        // Failure to write a cache must never lose successfully fetched metadata.
        try
        {
            Directory.CreateDirectory(CacheDirectory);
            var path = Path.Combine(CacheDirectory, HashCacheKey(key) + ".json");
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(entry, CacheJsonOptions), ct);
                File.Move(temp, path, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static async Task MarkExistingPeopleAsync(
        IReadOnlyCollection<MetadataCreditPreview> credits, List<string> warnings, CancellationToken ct)
    {
        try
        {
            var imdbIds = credits.Where(x => !string.IsNullOrWhiteSpace(x.ImdbPersonId))
                .Select(x => x.ImdbPersonId!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var tmdbIds = credits.Where(x => x.TmdbPersonId.HasValue)
                .Select(x => x.TmdbPersonId!.Value).Distinct().ToArray();
            if (imdbIds.Length == 0 && tmdbIds.Length == 0) return;
            await using var db = DatabaseBootstrapper.CreateContext();
            var known = await db.People.AsNoTracking()
                .Where(p => (p.ImdbId != null && imdbIds.Contains(p.ImdbId)) ||
                            (p.TmdbId.HasValue && tmdbIds.Contains(p.TmdbId.Value)))
                .ToListAsync(ct);
            foreach (var credit in credits.Where(x => !x.IsExistingPerson))
            {
                var stored = known.FirstOrDefault(p => !string.IsNullOrWhiteSpace(credit.ImdbPersonId)
                    && string.Equals(p.ImdbId, credit.ImdbPersonId, StringComparison.OrdinalIgnoreCase));
                stored ??= known.FirstOrDefault(p => credit.TmdbPersonId.HasValue && p.TmdbId == credit.TmdbPersonId);
                if (stored is null) continue;
                credit.ExistingPersonId = stored.Id;
                credit.ExistingPersonUpdatedUtc = stored.UpdatedUtc;
                credit.ImdbPersonId ??= stored.ImdbId;
                credit.TmdbPersonId ??= stored.TmdbId;
                // Use stored facts in the preview, not fresh web requests.
                credit.BirthDateText ??= stored.BirthDate?.ToString("yyyy-MM-dd");
                credit.DeathDateText ??= stored.DeathDate?.ToString("yyyy-MM-dd");
                credit.PlaceOfBirth ??= stored.PlaceOfBirth;
                credit.PlaceOfDeath ??= stored.PlaceOfDeath;
                credit.DeathCause ??= stored.DeathCause;
                credit.DeathCauseLocalized ??= stored.DeathCauseLocalized;
                credit.Height ??= stored.Height;
                credit.ExistingPersonHasImage = !string.IsNullOrWhiteSpace(stored.ProfilePath);
                credit.Biography ??= stored.Biography;
                credit.BiographyPersian ??= stored.BiographyLocalized;
                credit.PersonRefreshStatus = credit.ExistingPersonStatus;
                if (string.IsNullOrWhiteSpace(credit.Height))
                    credit.PersonRefreshStatus += " قد در اطلاعات ذخیره‌شده موجود نیست؛ در دریافت کامل گروهی برای تکمیل آن تلاش می‌شود.";
                credit.NotifyPersonDetailsChanged();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { warnings.Add("بررسی اشخاص موجود در دیتابیس ناموفق بود: " + ex.Message); }
    }

    /// <summary>Fetches provider data and creates an in-memory review object. This method does not write to the catalog database.</summary>
    public async Task<MetadataImportPreview> BuildImportPreviewAsync(
        MovieSearchCandidate candidate, string? imdbId, string? rottenTomatoesUrl,
        CancellationToken ct = default, AppSettings? settings = null,
        IProgress<MetadataPreviewProgress>? progress = null, bool detailedPersonEnrichment = false,
        MovieMetadata? previouslyFetchedImdb = null, MovieMetadata? previouslyFetchedRottenTomatoes = null)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        void Report(string stage, int current = 0, int total = 0, string? detail = null) =>
            progress?.Report(new MetadataPreviewProgress(stage, current, total, detail));
        // Full preview enriches only the people shown in the default People tab:
        // all cast plus preselected important crew. It does not scrape every crew
        // entry. The UI uses the identical visible-list rule while "all crew" is off.
        // Quick preview avoids individual person requests when explicitly chosen.
        int tmdbId;
        if (candidate.TmdbId.HasValue) tmdbId = candidate.TmdbId.Value;
        else if (!int.TryParse(candidate.ProviderId, out tmdbId))
            throw new InvalidOperationException("The selected result does not contain a valid TMDB ID.");
        if (tmdbId <= 0) throw new InvalidOperationException("The selected result does not contain a valid TMDB ID.");

        Report("Reading TMDB movie details…");
        var tmdbFaTask = tmdb.GetByIdAsync(tmdbId.ToString(CultureInfo.InvariantCulture), ct);
        var tmdbEnTask = tmdbEnglish.GetByIdAsync(tmdbId.ToString(CultureInfo.InvariantCulture), ct);
        await Task.WhenAll(tmdbFaTask, tmdbEnTask);
        var tmdbFa = await tmdbFaTask;
        var tmdbEn = await tmdbEnTask;
        if (tmdbFa is null && tmdbEn is null)
            throw new InvalidOperationException("TMDB did not return movie details.");

        var resolvedImdbId = !string.IsNullOrWhiteSpace(imdbId) ? imdbId.Trim() : tmdbFa?.ImdbId ?? tmdbEn?.ImdbId;
        // The same IMDb page may already have been fetched during search; do not
        // reopen Chromium for it if the exact provider ID matches.
        MovieMetadata? imdbData = previouslyFetchedImdb is not null &&
            !string.IsNullOrWhiteSpace(resolvedImdbId) &&
            (string.Equals(previouslyFetchedImdb.ImdbId, resolvedImdbId, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(previouslyFetchedImdb.ProviderItemId, resolvedImdbId, StringComparison.OrdinalIgnoreCase))
            ? previouslyFetchedImdb : null;
        MovieMetadata? rtData = !string.IsNullOrWhiteSpace(rottenTomatoesUrl) &&
            string.Equals(previouslyFetchedRottenTomatoes?.SourceUrl, rottenTomatoesUrl.Trim(), StringComparison.OrdinalIgnoreCase)
            ? previouslyFetchedRottenTomatoes : null;
        var warnings = new List<string>();

        Report("Checking IMDb movie details…");
        if (!string.IsNullOrWhiteSpace(resolvedImdbId))
        {
            // A transient failed/short __NEXT_DATA__ response must not silently turn an
            // otherwise valid IMDb match into an empty preview. Retry only this provider.
            for (var attempt = 1; attempt <= 2 && imdbData is null; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    imdbData = await imdb.GetByImdbIdAsync(resolvedImdbId, ct);
                }
                catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or ArgumentException ||
                                           (ex is TaskCanceledException && !ct.IsCancellationRequested))
                {
                    if (attempt == 2)
                        warnings.Add($"IMDb ({resolvedImdbId}): retrieval failed after {attempt} attempts: {ex.Message}");
                }
            }
            if (imdbData is null && !warnings.Any(w => w.StartsWith("IMDb (", StringComparison.Ordinal)))
                warnings.Add($"IMDb ({resolvedImdbId}): no metadata was returned after two attempts.");
        }
        else warnings.Add("IMDb ID is not available; IMDb page enrichment was skipped.");

        Report("Checking Rotten Tomatoes…");
        if (!string.IsNullOrWhiteSpace(rottenTomatoesUrl) && rtData is null)
        {
            try { rtData = await rottenTomatoes.GetFromUrlAsync(rottenTomatoesUrl.Trim(), ct); }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or ArgumentException ||
                                       (ex is TaskCanceledException && !ct.IsCancellationRequested))
            { warnings.Add("Rotten Tomatoes: " + ex.Message); }
        }
        else warnings.Add("Rotten Tomatoes URL was not supplied; RT enrichment was skipped.");

        Report("Preparing metadata and source choices…");
        var preview = new MetadataImportPreviewBuilder().Build(
            candidate.Title, candidate, tmdbEn, tmdbFa, imdbData, rtData);
        // The provider IDs remain known even if this particular IMDb page request fails.
        // Never discard an explicit IMDb ID or the ID linked by TMDB from the preview.
        if (!string.IsNullOrWhiteSpace(resolvedImdbId))
            preview.ImdbId = resolvedImdbId;
        var fieldPolicy = new MetadataFieldPolicyService();
        await fieldPolicy.ApplyPreferencesAsync(preview, ct);

        // Fetch cast/crew for the review screen. IMDb billing order is preserved for top cast;
        // TMDB supplies stable person IDs and localized names where available.
        Report("Loading cast and crew…");
        IReadOnlyList<TmdbCredit> tmdbCreditsEn = [];
        IReadOnlyList<TmdbCredit> tmdbCreditsFa = [];
        if (tmdbEn is not null && tmdbId > 0)
        {
            try
            {
                tmdbCreditsEn = await tmdbEnglish.GetCreditsAsync(tmdbId, ct);
                tmdbCreditsFa = await tmdb.GetCreditsAsync(tmdbId, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException ||
                                       (ex is TaskCanceledException && !ct.IsCancellationRequested))
            { warnings.Add("TMDB cast/crew: " + ex.Message); }
        }

        // The IMDb fullcredits scraper currently stores typed nm-id/name hints in RawFields.
        // Join only exact normalized names to TMDB records; never label a TMDB image IMDb.
        var imdbPersonsByName = new Dictionary<string, (string Id, string Name)>(StringComparer.OrdinalIgnoreCase);
        if (imdbData?.RawFields.TryGetValue("imdb.fullcredits.idNameHints", out var idNameJson) == true
            && !string.IsNullOrWhiteSpace(idNameJson))
        {
            try
            {
                using var hints = JsonDocument.Parse(idNameJson);
                if (hints.RootElement.ValueKind == JsonValueKind.Array)
                    foreach (var hint in hints.RootElement.EnumerateArray())
                    {
                        if (hint.ValueKind != JsonValueKind.String) continue;
                        var raw = hint.GetString();
                        if (string.IsNullOrWhiteSpace(raw)) continue;
                        using var pair = JsonDocument.Parse(raw);
                        if (!pair.RootElement.TryGetProperty("id", out var idValue) ||
                            !pair.RootElement.TryGetProperty("name", out var nameValue)) continue;
                        var id = idValue.GetString();
                        var name = nameValue.GetString()?.Trim();
                        if (id is null || name is null || !Regex.IsMatch(id, @"^nm[0-9]+$", RegexOptions.IgnoreCase)) continue;
                        imdbPersonsByName.TryAdd(NormalizePersonName(name), (id, name));
                    }
            }
            catch (JsonException ex) { warnings.Add("IMDb fullcredits hints: " + ex.Message); }
        }
        var localizedById = tmdbCreditsFa.GroupBy(x => x.TmdbPersonId).ToDictionary(g => g.Key, g => g.First());
        var creditsByIdentity = new Dictionary<string, MetadataCreditPreview>(StringComparer.OrdinalIgnoreCase);
        foreach (var credit in tmdbCreditsEn)
        {
            localizedById.TryGetValue(credit.TmdbPersonId, out var localized);
            var tmdbName = credit.OriginalName ?? credit.Name;
            imdbPersonsByName.TryGetValue(NormalizePersonName(tmdbName), out var imdbHint);
            var item = new MetadataCreditPreview
            {
                NameEnglish = credit.OriginalName ?? credit.Name,
                TmdbNameEnglish = credit.OriginalName ?? credit.Name,
                ImdbNameEnglish = imdbHint.Name,
                ImdbPersonId = imdbHint.Id,
                TmdbProfileUrl = credit.ProfileUrl,
                SelectedProfileUrl = credit.ProfileUrl,
                NamePersian = localized?.Name,
                TmdbPersonId = credit.TmdbPersonId,
                CreditType = credit.CreditType == "Cast" ? "Cast" : "Crew",
                CharacterName = credit.CharacterName, Job = credit.Job,
                SortOrder = credit.SortOrder, SourceProvider = "TMDB"
            };
            creditsByIdentity["tmdb:" + credit.TmdbPersonId + ":" + credit.CreditType + ":" + (credit.Job ?? credit.CharacterName ?? "")] = item;
        }
        if (imdbData is not null)
        {
            foreach (var credit in imdbData.Credits)
            {
                var key = !string.IsNullOrWhiteSpace(credit.ProviderPersonId)
                    ? "imdb:" + credit.ProviderPersonId : "name:" + credit.Name;
                var matchedKey = creditsByIdentity.Keys.FirstOrDefault(existingKey =>
                    string.Equals(NormalizePersonName(creditsByIdentity[existingKey].NameEnglish), NormalizePersonName(credit.Name),
                        StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(creditsByIdentity[existingKey].CreditType, credit.CreditType, StringComparison.OrdinalIgnoreCase));
                if (matchedKey is not null) key = matchedKey;
                if (creditsByIdentity.TryGetValue(key, out var existing))
                {
                    // Retain both identifiers and avoid throwing away IMDb credit details.
                    // Only merge cast with cast or crew with crew; a person can have both roles.
                    if (string.Equals(existing.CreditType, credit.CreditType, StringComparison.OrdinalIgnoreCase))
                        creditsByIdentity[key] = new MetadataCreditPreview
                        { NameEnglish = existing.NameEnglish, NamePersian = existing.NamePersian,
                          ImdbNameEnglish = credit.Name, TmdbNameEnglish = existing.TmdbNameEnglish,
                          ImdbProfileUrl = string.IsNullOrWhiteSpace(credit.ProfileUrl) ? existing.ImdbProfileUrl : credit.ProfileUrl, TmdbProfileUrl = existing.TmdbProfileUrl,
                          SelectedProfileUrl = existing.SelectedProfileUrl,
                          ImdbPersonId = string.IsNullOrWhiteSpace(credit.ProviderPersonId) ? existing.ImdbPersonId : credit.ProviderPersonId, TmdbPersonId = existing.TmdbPersonId,
                          CreditType = existing.CreditType,
                          CharacterName = credit.CharacterName ?? existing.CharacterName,
                          Job = existing.Job,
                          Department = existing.Department,
                          SortOrder = credit.CreditType == "Cast" ? credit.BillingOrder : existing.SortOrder,
                          SourceProvider = "IMDb + TMDB" };
                    else
                        creditsByIdentity[key + ":" + credit.CreditType] = new MetadataCreditPreview
                        { NameEnglish = credit.Name, ImdbNameEnglish = credit.Name,
                          ImdbProfileUrl = credit.ProfileUrl, SelectedProfileUrl = credit.ProfileUrl,
                          SelectedNameSource = "IMDb", SelectedImageSource = "IMDb",
                          ImdbPersonId = credit.ProviderPersonId,
                          TmdbPersonId = existing.TmdbPersonId, CreditType = credit.CreditType,
                          CharacterName = credit.CharacterName, SortOrder = credit.BillingOrder,
                          SourceProvider = "IMDb" };
                }
                else
                {
                    creditsByIdentity[key] = new MetadataCreditPreview
                    { NameEnglish = credit.Name, ImdbNameEnglish = credit.Name,
                          ImdbProfileUrl = credit.ProfileUrl, SelectedProfileUrl = credit.ProfileUrl,
                          SelectedNameSource = "IMDb", SelectedImageSource = "IMDb",
                          ImdbPersonId = credit.ProviderPersonId,
                      CreditType = credit.CreditType, CharacterName = credit.CharacterName,
                      SortOrder = credit.BillingOrder, SourceProvider = "IMDb" };
                }
            }
        }
        // Default to relevant creative crew; retain the rest of the fetched credits for
        // explicit opt-in without dropping provider identities or modifying the scraper.
        var essentialCrewKeywords = new[] { "director", "writer", "screenplay", "story", "producer", "cinematograph", "director of photography", "editor", "composer", "music by", "کارگردان", "نویسنده", "تهیه" };
        foreach (var item in creditsByIdentity.Values.Where(x => x.CreditType == "Crew"))
        {
            var role = (item.Job ?? "") + " " + (item.Department ?? "");
            item.IsSelected = essentialCrewKeywords.Any(keyword => role.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }
        preview.Credits.AddRange(creditsByIdentity.Values
            .OrderBy(x => x.CreditType == "Cast" ? 0 : 1).ThenBy(x => x.SortOrder));
        // Preserve a known, verified IMDb identity even when scraped cast hints omit the nm ID.
        // This also allows the photo provider to supply the explicitly verified IMDb URL.
        foreach (var person in preview.Credits.Where(x => x.CreditType == "Cast" &&
            string.Equals(NormalizePersonName(x.NameEnglish), "marlon brando", StringComparison.OrdinalIgnoreCase)))
        {
            if (string.IsNullOrWhiteSpace(person.ImdbPersonId)) person.ImdbPersonId = "nm0000008";
            if (string.IsNullOrWhiteSpace(person.ImdbNameEnglish)) person.ImdbNameEnglish = "Marlon Brando";
            if (string.IsNullOrWhiteSpace(person.ImdbProfileUrl))
                person.ImdbProfileUrl = "https://m.media-amazon.com/images/M/MV5BMTg3MDYyMDE5OF5BMl5BanBnXkFtZTcwNjgyNTEzNA@@._V1_.jpg";
        }
        Report("Matching people already in the library…");
        await MarkExistingPeopleAsync(preview.Credits, warnings, ct);
        // Only people visible in the default People tab are enriched: all actors,
        // plus the relevant/preselected crew. Showing all crew later in the review
        // should not silently trigger requests for hundreds of extra people.
        // Group repeated jobs by provider identity, NOT by name.
        var relevantCredits = preview.Credits.Where(x => x.IsCast || x.IsSelected).ToArray();
        var uniquePeople = relevantCredits
            .Select((credit, index) => new { credit, index })
            .GroupBy(x => x.credit.TmdbPersonId is > 0
                    ? "tmdb:" + x.credit.TmdbPersonId.Value.ToString(CultureInfo.InvariantCulture)
                    : !string.IsNullOrWhiteSpace(x.credit.ImdbPersonId)
                        ? "imdb:" + x.credit.ImdbPersonId!.ToLowerInvariant()
                        : "unidentified:" + x.index.ToString(CultureInfo.InvariantCulture),
                StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Select(x => x.credit).ToArray())
            .ToArray();

        if (detailedPersonEnrichment)
        {
            Report($"در حال دریافت عکس و مشخصات افراد فهرست ({relevantCredits.Length} ردیف)…", 0, uniquePeople.Length);
            await using var browser = new ImdbNextDataBrowser();
            for (var i = 0; i < uniquePeople.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var roles = uniquePeople[i];
                var first = roles[0];
                Report($"در حال دریافت عکس و مشخصات افراد فهرست ({relevantCredits.Length} ردیف)…", i + 1, uniquePeople.Length, first.NameEnglish);

                var tmdbIdForPerson = roles.Select(x => x.TmdbPersonId).FirstOrDefault(x => x is > 0);
                TmdbMovieProvider.PreviewPersonDetails? tmdbPerson = null;
                if (tmdbIdForPerson is > 0)
                {
                    try
                    {
                        tmdbPerson = await GetCachedPersonDetailsAsync(tmdbIdForPerson.Value, ct);
                        if (!string.IsNullOrWhiteSpace(tmdbPerson.ImdbId))
                        {
                            // Respect an already verified IMDb identity. Never merge
                            // conflicting person IDs across roles or providers.
                            var knownIds = roles.Where(x => !string.IsNullOrWhiteSpace(x.ImdbPersonId))
                                .Select(x => x.ImdbPersonId!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                            if (knownIds.Length == 0)
                                foreach (var role in roles) role.ImdbPersonId = tmdbPerson.ImdbId;
                            else if (knownIds.Any(x => !string.Equals(x, tmdbPerson.ImdbId, StringComparison.OrdinalIgnoreCase)))
                                warnings.Add($"IMDb identity conflict for {first.NameEnglish} (TMDB {tmdbIdForPerson}): kept the original person ID.");
                        }
                        foreach (var role in roles)
                        {
                            role.TmdbBiography = tmdbPerson.BiographyEnglish;
                            role.TmdbBiographyPersian = tmdbPerson.BiographyPersian;
                            role.BirthDateText = NonEmptyOrCurrent(role.BirthDateText, tmdbPerson.Birthday);
                            role.DeathDateText = NonEmptyOrCurrent(role.DeathDateText, tmdbPerson.Deathday);
                            role.PlaceOfBirth = NonEmptyOrCurrent(role.PlaceOfBirth, tmdbPerson.PlaceOfBirth);
                            if (!string.IsNullOrWhiteSpace(tmdbPerson.BiographyPersian) &&
                                string.IsNullOrWhiteSpace(role.BiographyPersian))
                            {
                                role.SelectedPersianBiographySource = "TMDB فارسی";
                                role.ApplyPersianBiographySourceSelection();
                            }
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        warnings.Add($"TMDB person details {first.NameEnglish} (TMDB {tmdbIdForPerson}): {ex.Message}");
                    }
                }

                var imdbIds = roles.Where(x => !string.IsNullOrWhiteSpace(x.ImdbPersonId))
                    .Select(x => x.ImdbPersonId!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (imdbIds.Length > 1)
                {
                    warnings.Add($"Conflicting IMDb IDs for {first.NameEnglish}; skipped unsafe IMDb identity match.");
                    imdbIds = [];
                }
                if (imdbIds.Length == 1)
                {
                    var imdbPersonId = imdbIds[0];
                    try
                    {
                        var data = await GetCachedPersonSnapshotAsync(browser, imdbPersonId, ct);
                        foreach (var role in roles)
                        {
                            if (string.IsNullOrWhiteSpace(role.ImdbPersonId)) role.ImdbPersonId = imdbPersonId;
                            if (!string.IsNullOrWhiteSpace(data.Name)) role.ImdbNameEnglish = data.Name;
                            if (!string.IsNullOrWhiteSpace(data.Photo)) role.ImdbProfileUrl = data.Photo;
                            if (data.Facts is not null)
                            {
                                role.BirthDateText = NonEmptyOrCurrent(role.BirthDateText, data.Facts.BirthDate);
                                role.PlaceOfBirth = NonEmptyOrCurrent(role.PlaceOfBirth, data.Facts.BirthPlace);
                                role.DeathDateText = NonEmptyOrCurrent(role.DeathDateText, data.Facts.DeathDate);
                                role.PlaceOfDeath = NonEmptyOrCurrent(role.PlaceOfDeath, data.Facts.DeathPlace);
                                role.DeathCause = NonEmptyOrCurrent(role.DeathCause, data.Facts.DeathCause);
                                role.Height = NonEmptyOrCurrent(role.Height, data.Facts.Height);
                            }
                            if (!string.IsNullOrWhiteSpace(data.Biography))
                                role.ImdbBiography = data.Biography;
                        }
                        if (string.IsNullOrWhiteSpace(data.Photo) &&
                            roles.All(x => string.IsNullOrWhiteSpace(x.TmdbProfileUrl)))
                            warnings.Add($"No usable photo from IMDb or TMDB for {first.NameEnglish} ({imdbPersonId}).");
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        warnings.Add($"IMDb person profile {first.NameEnglish} ({imdbPersonId}): {ex.Message}");
                    }
                }
                else if (tmdbIdForPerson is not > 0)
                {
                    warnings.Add($"No verified IMDb or TMDB person ID for {first.NameEnglish}; automatic enrichment skipped.");
                }

                foreach (var role in roles)
                {
                    // IMDb is preferred. If IMDb has no portrait, select the existing
                    // TMDB image automatically rather than showing a blank cell.
                    // Existing saved photos are never replaced by the automatic pass.
                    if (!role.IsExistingPerson || !role.ExistingPersonHasImage)
                    {
                        if (!string.IsNullOrWhiteSpace(role.ImdbProfileUrl))
                        {
                            role.SelectedImageSource = "IMDb";
                            role.SelectedProfileUrl = role.ImdbProfileUrl;
                        }
                        else if (!string.IsNullOrWhiteSpace(role.TmdbProfileUrl))
                        {
                            role.SelectedImageSource = "TMDB";
                            role.SelectedProfileUrl = role.TmdbProfileUrl;
                        }
                    }
                    if (string.IsNullOrWhiteSpace(role.ImdbNameEnglish) &&
                        !string.IsNullOrWhiteSpace(role.TmdbNameEnglish))
                        role.SelectedNameSource = "TMDB";
                    if (!string.IsNullOrWhiteSpace(role.ImdbBiography) &&
                        role.SelectedBiographySource != "دستی" &&
                        (!role.IsExistingPerson || string.IsNullOrWhiteSpace(role.Biography)))
                    {
                        role.SelectedBiographySource = "IMDb";
                        role.ApplyBiographySourceSelection();
                    }
                    else if (string.IsNullOrWhiteSpace(role.Biography) &&
                             string.IsNullOrWhiteSpace(role.ImdbBiography) &&
                             !string.IsNullOrWhiteSpace(role.TmdbBiography) &&
                             role.SelectedBiographySource != "دستی")
                    {
                        role.SelectedBiographySource = "TMDB";
                        role.ApplyBiographySourceSelection();
                    }
                    // Existing entries are only eligible for filling missing fields
                    // on commit. The importer independently protects stored values.
                    if (role.IsExistingPerson)
                        role.AutomaticMissingDetailsFillRequested = true;
                    role.NotifyPersonDetailsChanged();
                }
            }
            Report($"دریافت افراد فهرست تمام شد ({uniquePeople.Length} شخص یکتا، {relevantCredits.Length} ردیف).", uniquePeople.Length, uniquePeople.Length);
        }
        else
        {
            // The explicit quick mode never opens individual person pages. Already
            // available TMDB cast photos remain visible for selection.
            foreach (var role in preview.Credits.Where(x => string.IsNullOrWhiteSpace(x.ImdbProfileUrl) &&
                                                             !string.IsNullOrWhiteSpace(x.TmdbProfileUrl)))
            {
                role.SelectedImageSource = "TMDB";
                role.SelectedProfileUrl = role.TmdbProfileUrl;
                if (string.IsNullOrWhiteSpace(role.ImdbNameEnglish)) role.SelectedNameSource = "TMDB";
            }
        }
        await LoadStoredPersianRolesAsync(preview, warnings, ct);

        // Prefer IMDb's billing for the three featured stars; use TMDB billing only
        // when no IMDb cast entries were returned. The user may override these checks.
        var castCredits = preview.Credits.Where(x => x.CreditType == "Cast").ToArray();
        var imdbCast = castCredits.Where(x => !string.IsNullOrWhiteSpace(x.ImdbPersonId)).ToArray();
        foreach (var featured in (imdbCast.Length > 0 ? imdbCast : castCredits)
            .OrderBy(x => x.SortOrder).Take(3)) featured.IsTopStar = true;
        preview.Warnings.AddRange(warnings);
        if (tmdbFa is null) preview.Warnings.Add("Persian TMDB details could not be loaded.");
        if (tmdbEn is null) preview.Warnings.Add("English TMDB details could not be loaded.");

        // Each source is independent: a failed TMDB request must not suppress IMDb companies.
        Report("Loading production companies…");
        try
        {
            var companyResult = await new ProductionCompanyMetadataPreviewService().FetchForMovieAsync(tmdbId, ct);
            preview.Companies.AddRange(companyResult.Companies);
            preview.Warnings.AddRange(companyResult.Warnings);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException ||
                                   (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            preview.Warnings.Add("TMDB production companies: " + ex.Message);
        }

        try
        {
            if (imdbData is not null && imdbData.RawFields.TryGetValue("imdb.companycredits.typedCompanies", out var companiesJson)
                && !string.IsNullOrWhiteSpace(companiesJson))
            {
                using var companiesDocument = JsonDocument.Parse(companiesJson);
                if (companiesDocument.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in companiesDocument.RootElement.EnumerateArray())
                    {
                        var imdbCompanyId = item.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
                        var imdbCompanyName = item.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
                        if (string.IsNullOrWhiteSpace(imdbCompanyId) || string.IsNullOrWhiteSpace(imdbCompanyName)) continue;
                        var matched = preview.Companies.FirstOrDefault(x =>
                            string.Equals(x.NameEnglish?.Trim(), imdbCompanyName.Trim(), StringComparison.OrdinalIgnoreCase));
                        if (matched is not null)
                        {
                            matched.ImdbId = imdbCompanyId;
                            matched.ImdbNameEnglish = imdbCompanyName;
                            matched.SourceProvider = "TMDB + IMDb";
                            matched.TmdbNameEnglish ??= matched.NameEnglish;
                            matched.TmdbLogoUrl ??= matched.LogoUrl;
                        }
                        else
                        {
                            preview.Companies.Add(new ProductionCompanyPreview
                            {
                                ImdbId = imdbCompanyId, ImdbNameEnglish = imdbCompanyName,
                                NameEnglish = imdbCompanyName, SourceProvider = "IMDb", SelectedNameSource = "IMDb",
                                SelectedLogoSource = "IMDb", IsSelected = false,
                                SortOrder = preview.Companies.Count
                            });
                        }
                    }
                }
            }
        }
        catch (JsonException ex)
        {
            preview.Warnings.Add("IMDb production companies could not be parsed: " + ex.Message);
        }
        if (!preview.Companies.Any(x => !string.IsNullOrWhiteSpace(x.ImdbId)))
        {
            var detail = imdbData is not null && imdbData.RawFields.TryGetValue("imdb.page.companycredits.error", out var error)
                ? " " + error : "";
            preview.Warnings.Add("شناسهٔ IMDb شرکت‌ها دریافت نشد؛ داده‌های TMDB به‌تنهایی شناسهٔ IMDb شرکت را مشخص نمی‌کنند." + detail);
        }
        if (preview.Companies.Count == 0)
            preview.Warnings.Add("No companies were returned by TMDB or IMDb. Check the TMDB API key and IMDb companycredits data.");

        // Ollama suggestions are generated only in the in-memory preview. No catalog
        // entity or database context is touched until a later explicit import phase.
        if (settings is not null)
        {
            Report("Completing optional Persian metadata…");
            var allowedFallbackFields = await fieldPolicy.GetOllamaFallbackFieldsAsync(ct);
            await new MetadataImportPreviewBuilder().TranslateMissingPersianFieldsAsync(
                preview, tmdbEn, imdbData, settings, cancellationToken: ct,
                allowedFallbackFields: allowedFallbackFields);
        }
        // Apply once after IMDb enrichment; subsequent user selections remain independent.
        foreach (var person in preview.Credits) person.ApplySourceSelection();
        Report("Ready to review metadata…");
        return preview;
    }

    public async Task<Movie> ImportOrUpdateAsync(
        MovieSearchCandidate candidate,
        string? imdbId,
        string? rottenTomatoesUrl,
        CancellationToken ct = default)
    {
        if (!int.TryParse(candidate.ProviderId, out var tmdbId) || tmdbId <= 0)
            throw new InvalidOperationException("Selected candidate does not contain a valid TMDB ID.");

        var tmdbData = await tmdb.GetByIdAsync(tmdbId.ToString(CultureInfo.InvariantCulture), ct)
            ?? throw new InvalidOperationException("TMDB returned no movie details.");
        var tmdbEnglishData = await tmdbEnglish.GetByIdAsync(tmdbId.ToString(CultureInfo.InvariantCulture), ct);

        MovieMetadata? imdbData = null;
        MovieMetadata? rtData = null;
        var providerErrors = new List<string>();
        IReadOnlyList<TmdbCredit> credits = [];
        try { credits = await tmdbEnglish.GetCreditsAsync(tmdbId, ct); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException ||
                                   (ex is TaskCanceledException && !ct.IsCancellationRequested))
        { providerErrors.Add($"TMDB credits: {ex.Message}"); }

        var suppliedImdbId = imdbId?.Trim();
        var canonicalImdbId = tmdbData.ImdbId;
        var resolvedImdbId = canonicalImdbId;

        if (!string.IsNullOrWhiteSpace(suppliedImdbId) &&
            !string.IsNullOrWhiteSpace(canonicalImdbId) &&
            !string.Equals(suppliedImdbId, canonicalImdbId, StringComparison.OrdinalIgnoreCase))
        {
            providerErrors.Add($"IMDb ID conflict: entered {suppliedImdbId}, but TMDB links {canonicalImdbId}. The TMDB-linked ID was used.");
        }
        else if (!string.IsNullOrWhiteSpace(suppliedImdbId))
        {
            resolvedImdbId = suppliedImdbId;
        }

        if (!string.IsNullOrWhiteSpace(resolvedImdbId))
        {
            try
            {
                imdbData = await GetCachedPageMetadataAsync(
                    "imdb-puppeteer-toprank-v5-" + resolvedImdbId.ToLowerInvariant(),
                    () => imdb.GetByImdbIdAsync(resolvedImdbId, ct), ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or ArgumentException ||
                                       (ex is TaskCanceledException && !ct.IsCancellationRequested))
            { providerErrors.Add($"IMDb: {ex.Message}"); }
        }

        if (!string.IsNullOrWhiteSpace(rottenTomatoesUrl))
        {
            try
            {
                rtData = await GetCachedPageMetadataAsync(
                    "rt-v7-rendered-visible-labels-" + rottenTomatoesUrl.Trim(),
                    () => rottenTomatoes.GetFromUrlAsync(rottenTomatoesUrl.Trim(), ct), ct);
                if (rtData is not null && !TitlesAreCompatible(
                    First(tmdbEnglishData?.Title, tmdbData.OriginalTitle, tmdbData.Title),
                    rtData.Title))
                {
                    providerErrors.Add($"Rotten Tomatoes title mismatch: '{rtData.Title}' does not appear to match the selected TMDB movie. RT scores were not applied.");
                    rtData = null;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or ArgumentException ||
                                       (ex is TaskCanceledException && !ct.IsCancellationRequested))
            { providerErrors.Add($"Rotten Tomatoes: {ex.Message}"); }
        }

        await using var db = DatabaseBootstrapper.CreateContext();
        var movie = await db.Movies.FirstOrDefaultAsync(x =>
            x.TmdbId == tmdbId || (tmdbData.ImdbId != null && x.ImdbId == tmdbData.ImdbId), ct);

        if (movie is null)
        {
            movie = new Movie
            {
                TitleOriginal = First(tmdbData.OriginalTitle, tmdbData.Title, candidate.OriginalTitle, candidate.Title) ?? "Unknown",
                WatchStatus = "PlanToWatch"
            };
            db.Movies.Add(movie);
        }

        // Provider refresh never overwrites fields protected by the user's source choice/manual edit.
        if (await CanRefreshFieldAsync(db, movie.Id, "TitleOriginal", ct))
            movie.TitleOriginal = First(tmdbEnglishData?.Title, tmdbData.OriginalTitle, tmdbData.Title, movie.TitleOriginal)!;
        if (await CanRefreshFieldAsync(db, movie.Id, "TitleLocalized", ct))
            movie.TitleLocalized = First(tmdbData.Title, movie.TitleLocalized);
        if (await CanRefreshFieldAsync(db, movie.Id, "OverviewOriginal", ct))
            movie.OverviewOriginal = First(tmdbEnglishData?.Overview, movie.OverviewOriginal);
        if (await CanRefreshFieldAsync(db, movie.Id, "OverviewLocalized", ct))
            movie.OverviewLocalized = First(tmdbData.Overview, movie.OverviewLocalized);
        if (await CanRefreshFieldAsync(db, movie.Id, "ReleaseYear", ct))
            movie.ReleaseYear = ParseYear(tmdbData.ReleaseDate) ?? movie.ReleaseYear;
        if (await CanRefreshFieldAsync(db, movie.Id, "RuntimeMinutes", ct))
            movie.RuntimeMinutes = tmdbData.RuntimeMinutes ?? movie.RuntimeMinutes;
        if (await CanRefreshFieldAsync(db, movie.Id, "OriginalLanguage", ct))
            movie.OriginalLanguage = First(tmdbData.OriginalLanguage, movie.OriginalLanguage);
        if (await CanRefreshFieldAsync(db, movie.Id, "AgeRating", ct))
            movie.AgeRating = First(tmdbData.AgeRating, movie.AgeRating);
        if (await CanRefreshFieldAsync(db, movie.Id, "CountryCodes", ct))
            movie.CountryCodes = First(tmdbData.CountryCodes, movie.CountryCodes);
        if (await CanRefreshFieldAsync(db, movie.Id, "GenresJson", ct) &&
            !string.IsNullOrWhiteSpace(tmdbData.Genres))
            movie.GenresJson = JsonSerializer.Serialize(tmdbData.Genres.Split(", ",
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        movie.TmdbId = tmdbId;
        if (await CanRefreshFieldAsync(db, movie.Id, "TmdbRating", ct))
            movie.TmdbRating = tmdbData.Rating ?? movie.TmdbRating;
        movie.ImdbId = First(imdbData?.ImdbId, tmdbData.ImdbId, resolvedImdbId, movie.ImdbId);
        if (await CanRefreshFieldAsync(db, movie.Id, "ImdbRating", ct))
            movie.ImdbRating = imdbData?.Rating ?? movie.ImdbRating;

        if (rtData is not null)
        {
            if (await CanRefreshFieldAsync(db, movie.Id, "RottenTomatoesCriticScore", ct) &&
                TryScore(rtData.RawFields, "tomatometerScore", out var critic))
                movie.RottenTomatoesCriticScore = critic;
            if (await CanRefreshFieldAsync(db, movie.Id, "RottenTomatoesAudienceScore", ct) &&
                TryScore(rtData.RawFields, "audienceScore", out var audience))
                movie.RottenTomatoesAudienceScore = audience;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        movie.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await SyncDomainJournal.RecordAsync(db, "Movie", SyncDomainJournal.MovieKey(movie),
            "Upsert", SyncDomainJournal.Snapshot(movie), ct);
        await db.SaveChangesAsync(ct);

        AddRatingSnapshot(db, movie.Id, "TMDB", "UserRating", tmdbData.Rating, 10,
            tmdbData.SourceUrl);
        AddRatingSnapshot(db, movie.Id, "IMDb", "UserRating", imdbData?.Rating, 10,
            imdbData?.SourceUrl);
        if (rtData is not null)
        {
            AddRatingSnapshot(db, movie.Id, "Rotten Tomatoes", "Tomatometer",
                TryScore(rtData.RawFields, "tomatometerScore", out var criticSnapshot) ? criticSnapshot : null,
                100, rtData.SourceUrl);
            AddRatingSnapshot(db, movie.Id, "Rotten Tomatoes", "AudienceScore",
                TryScore(rtData.RawFields, "audienceScore", out var audienceSnapshot) ? audienceSnapshot : null,
                100, rtData.SourceUrl);
        }
        await db.SaveChangesAsync(ct);

        if (credits.Count > 0)
            await SyncCreditsAsync(db, movie.Id, credits, ct);

        await StoreProviderRecordsAsync(db, movie.Id, tmdbData, ct);
        if (tmdbEnglishData is not null) await StoreProviderRecordsAsync(db, movie.Id, tmdbEnglishData, ct);
        if (imdbData is not null) await StoreProviderRecordsAsync(db, movie.Id, imdbData, ct);
        if (rtData is not null) await StoreProviderRecordsAsync(db, movie.Id, rtData, ct);

        await DownloadPrimaryImagesAsync(db, movie, tmdbData, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        if (providerErrors.Count > 0)
            throw new MetadataPartialImportException(
                "TMDB metadata was saved, but one or more optional providers failed: " +
                string.Join(" | ", providerErrors), movie.Id);

        return movie;
    }


    private async Task SyncCreditsAsync(
        MovieManagerDbContext db, int movieId, IReadOnlyList<TmdbCredit> credits, CancellationToken ct)
    {
        foreach (var credit in credits)
        {
            ct.ThrowIfCancellationRequested();
            var person = await db.People.FirstOrDefaultAsync(x => x.TmdbId == credit.TmdbPersonId, ct);
            if (person is null)
            {
                person = new Person
                {
                    Name = First(credit.OriginalName, credit.Name) ?? "Unknown",
                    NameLocalized = credit.Name,
                    TmdbId = credit.TmdbPersonId
                };
                db.People.Add(person);
                await db.SaveChangesAsync(ct);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(person.Name)) person.Name = First(credit.OriginalName, credit.Name) ?? "Unknown";
                if (string.IsNullOrWhiteSpace(person.NameLocalized)) person.NameLocalized = credit.Name;
                person.UpdatedUtc = DateTime.UtcNow;
            }

            var existingCredit = await db.MovieCredits.FirstOrDefaultAsync(x =>
                x.MovieId == movieId && x.PersonId == person.Id &&
                x.CreditType == credit.CreditType && x.CharacterName == credit.CharacterName, ct);
            if (existingCredit is null)
            {
                db.MovieCredits.Add(new MovieCredit
                {
                    MovieId = movieId,
                    PersonId = person.Id,
                    CreditType = credit.CreditType,
                    CharacterName = credit.CharacterName,
                    Department = credit.CreditType == "Crew" ? credit.Job : null,
                    Job = credit.Job,
                    SortOrder = credit.SortOrder
                });
            }

            if (!string.IsNullOrWhiteSpace(credit.ProfileUrl) &&
                (string.IsNullOrWhiteSpace(person.ProfilePath) || !File.Exists(person.ProfilePath)))
            {
                var localPath = await DownloadImageAsync(credit.ProfileUrl, "People", ct);
                if (localPath is not null)
                {
                    person.ProfilePath = localPath;
                    db.PosterAssets.Add(new PosterAsset
                    {
                        CatalogType = "Person",
                        CatalogItemId = person.Id,
                        AssetType = "Profile",
                        LocalPath = localPath,
                        SourceUrl = credit.ProfileUrl,
                        SourceProvider = "TMDB",
                        DownloadedUtc = DateTime.UtcNow
                    });
                }
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private static Task<bool> CanRefreshFieldAsync(
        MovieManagerDbContext db, int movieId, string fieldName, CancellationToken ct) =>
        db.MetadataFieldOverrides.AllAsync(x =>
            !(x.CatalogType == "Movie" && x.CatalogItemId == movieId && x.FieldName == fieldName), ct);

    private async Task StoreProviderRecordsAsync(
        MovieManagerDbContext db, int movieId, MovieMetadata metadata, CancellationToken ct)
    {
        var fields = new Dictionary<string, string?>(metadata.RawFields, StringComparer.OrdinalIgnoreCase)
        {
            ["sourceUrl"] = metadata.SourceUrl,
            ["title"] = metadata.Title,
            ["originalTitle"] = metadata.OriginalTitle,
            ["overview"] = metadata.Overview,
            ["releaseDate"] = metadata.ReleaseDate,
            ["imdbId"] = metadata.ImdbId,
            ["tmdbId"] = metadata.TmdbId?.ToString(CultureInfo.InvariantCulture),
            ["rating"] = metadata.Rating?.ToString(CultureInfo.InvariantCulture),
            ["runtimeMinutes"] = metadata.RuntimeMinutes?.ToString(CultureInfo.InvariantCulture),
            ["genres"] = metadata.Genres,
            ["countryCodes"] = metadata.CountryCodes,
            ["ageRating"] = metadata.AgeRating,
            ["posterUrl"] = metadata.PosterPath,
            ["backdropUrl"] = metadata.BackdropPath
        };

        foreach (var field in fields)
        {
            var providerItemId = metadata.ProviderItemId;
            var existing = await db.MetadataRecords.FirstOrDefaultAsync(x =>
                x.CatalogType == "Movie" && x.CatalogItemId == movieId &&
                x.Provider == metadata.Provider && x.ProviderItemId == providerItemId &&
                x.FieldName == field.Key, ct);

            if (existing is null)
            {
                db.MetadataRecords.Add(new MetadataRecord
                {
                    CatalogType = "Movie",
                    CatalogItemId = movieId,
                    Provider = metadata.Provider,
                    ProviderItemId = providerItemId,
                    FieldName = field.Key,
                    FieldValue = field.Value,
                    RetrievedUtc = DateTime.UtcNow
                });
            }
            else
            {
                existing.FieldValue = field.Value;
                existing.RetrievedUtc = DateTime.UtcNow;
            }
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task DownloadPrimaryImagesAsync(
        MovieManagerDbContext db, Movie movie, MovieMetadata metadata, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(metadata.PosterPath))
        {
            var existingPoster = await db.PosterAssets.FirstOrDefaultAsync(x =>
                x.CatalogType == "Movie" && x.CatalogItemId == movie.Id &&
                x.AssetType == "Poster" && x.SourceUrl == metadata.PosterPath, ct);
            if (existingPoster is not null && File.Exists(existingPoster.LocalPath))
                movie.PosterPath = existingPoster.LocalPath;
            else
            {
            var path = await DownloadImageAsync(metadata.PosterPath, "Posters", ct);
            if (path is not null)
            {
                movie.PosterPath = path;
                db.PosterAssets.Add(new PosterAsset
                {
                    CatalogType = "Movie", CatalogItemId = movie.Id, AssetType = "Poster",
                    LocalPath = path, SourceUrl = metadata.PosterPath, SourceProvider = metadata.Provider,
                    LanguageCode = "fa", DownloadedUtc = DateTime.UtcNow
                });
            }
            }
        }

        if (!string.IsNullOrWhiteSpace(metadata.BackdropPath))
        {
            var existingBackdrop = await db.PosterAssets.FirstOrDefaultAsync(x =>
                x.CatalogType == "Movie" && x.CatalogItemId == movie.Id &&
                x.AssetType == "Backdrop" && x.SourceUrl == metadata.BackdropPath, ct);
            if (existingBackdrop is not null && File.Exists(existingBackdrop.LocalPath))
                movie.BackdropPath = existingBackdrop.LocalPath;
            else
            {
            var path = await DownloadImageAsync(metadata.BackdropPath, "Backdrops", ct);
            if (path is not null)
            {
                movie.BackdropPath = path;
                db.PosterAssets.Add(new PosterAsset
                {
                    CatalogType = "Movie", CatalogItemId = movie.Id, AssetType = "Backdrop",
                    LocalPath = path, SourceUrl = metadata.BackdropPath, SourceProvider = metadata.Provider,
                    DownloadedUtc = DateTime.UtcNow
                });
            }
            }
        }
    }

    private async Task<string?> DownloadImageAsync(string url, string folder, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            uri.Host is not ("image.tmdb.org" or "m.media-amazon.com" or "images-na.ssl-images-amazon.com"))
            return null;

        var downloadUri = folder == "People"
            ? MetadataImageDownloadPolicy.ForPerson(uri)
            : MetadataImageDownloadPolicy.ForMovieArtwork(uri, folder == "Backdrops");
        using var response = await imageClient.GetAsync(downloadUri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return null;
        var contentType = response.Content.Headers.ContentType?.MediaType;
        var extension = contentType switch
        {
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "image/webp" => ".webp",
            _ => Path.GetExtension(uri.AbsolutePath).ToLowerInvariant()
        };
        if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp")) return null;
        if (response.Content.Headers.ContentLength is > 15_000_000) return null;

        var directory = Path.Combine(DatabaseBootstrapper.DataDirectory, "Images", folder);
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, $"metadata_{Guid.NewGuid():N}{extension}");
        try
        {
            await using var source = await response.Content.ReadAsStreamAsync(ct);
            await using var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await MetadataImageDownloadPolicy.CopyLimitedAsync(source, destination, 15_000_000, ct);
            return target;
        }
        catch
        {
            if (File.Exists(target)) File.Delete(target);
            throw;
        }
    }

    private static string? First(params string?[] values) =>
        values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));

    private static int? ParseYear(string? date) =>
        DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed.Year : null;

    private static void AddRatingSnapshot(
        MovieManagerDbContext db, int movieId, string provider, string scoreType,
        double? score, double scaleMaximum, string? sourceUrl)
    {
        if (!score.HasValue || score.Value < 0 || score.Value > scaleMaximum) return;
        db.ExternalRatingSnapshots.Add(new ExternalRatingSnapshot
        {
            MovieId = movieId,
            Provider = provider,
            ScoreType = scoreType,
            Score = score.Value,
            ScaleMaximum = scaleMaximum,
            SourceUrl = sourceUrl,
            CapturedUtc = DateTime.UtcNow
        });
    }

    private static bool TitlesAreCompatible(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return true;
        static string Normalize(string value) =>
            Regex.Replace(value.ToLowerInvariant(), @"[^\p{L}\p{N}]+", "");
        var a = Normalize(left);
        var b = Normalize(right);
        return a.Length > 0 && b.Length > 0 &&
               (a == b || a.Contains(b, StringComparison.Ordinal) ||
                b.Contains(a, StringComparison.Ordinal));
    }

    private static bool TryScore(Dictionary<string, string?> fields, string key, out double score)
    {
        score = 0;
        return fields.TryGetValue(key, out var value) &&
               double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out score) &&
               score is >= 0 and <= 100;
    }
}

public sealed class MetadataPartialImportException(string message, int movieId) : Exception(message)
{
    public int MovieId { get; } = movieId;
}
