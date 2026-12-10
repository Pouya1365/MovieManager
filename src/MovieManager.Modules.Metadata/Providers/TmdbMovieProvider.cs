using System.Globalization;
using System.Net.Http;
using System.Security.Authentication;
using System.Text.Json;
using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Providers;

public sealed class TmdbMovieProvider : IMovieMetadataProvider
{
    private readonly HttpClient _http;
    private readonly TmdbOptions _options;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public string Name => "TMDB";

    public TmdbMovieProvider(HttpClient http, TmdbOptions options)
    {
        _http = http;
        _options = options;
    }

    public async Task<IReadOnlyList<MovieSearchCandidate>> SearchAsync(
        string query, int? year = null, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        if (string.IsNullOrWhiteSpace(query)) return [];

        var uri = BuildUri("search/movie", new Dictionary<string, string?>
        {
            ["query"] = query.Trim(),
            ["include_adult"] = "false",
            ["language"] = _options.Language,
            ["year"] = year?.ToString(CultureInfo.InvariantCulture)
        });

        using var response = await _http.GetAsync(uri, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (!json.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            return [];

        return results.EnumerateArray().Select(item =>
        {
            var id = GetInt(item, "id");
            var date = GetString(item, "release_date");
            return new MovieSearchCandidate
            {
                Provider = Name,
                ProviderId = id.ToString(CultureInfo.InvariantCulture),
                TmdbId = id,
                Title = GetString(item, "title") ?? "",
                OriginalTitle = GetString(item, "original_title"),
                Overview = GetString(item, "overview"),
                ReleaseDate = date,
                PosterPath = GetString(item, "poster_path") is { Length: > 0 } poster
                    ? $"{_options.ImageBaseUrl}w500{poster}" : null,
                Rating = GetDouble(item, "vote_average"),
                OriginalLanguage = GetString(item, "original_language")
            };
        }).ToList();
    }

    public async Task<MovieMetadata?> GetByIdAsync(string providerId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        if (!int.TryParse(providerId, out var tmdbId) || tmdbId <= 0)
            throw new ArgumentException("TMDB movie ID must be a positive integer.", nameof(providerId));

        var uri = BuildUri($"movie/{tmdbId}", new Dictionary<string, string?>
        {
            ["language"] = _options.Language,
            ["append_to_response"] = "external_ids,release_dates,images,translations",
            ["include_image_language"] = "en,fa,null"
        });

        using var response = await _http.GetAsync(uri, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = json.RootElement;

        var externalIds = TryGet(root, "external_ids");
        var countries = TryGet(root, "production_countries");
        var genres = TryGet(root, "genres");
        var releaseDates = TryGet(root, "release_dates");
        // TMDB /movie/{id} poster_path is NOT language-specific. Read the images
        // response to choose artwork by its actual ISO language.
        var images = TryGet(root, "images");
        var preferPersian = _options.Language.StartsWith("fa", StringComparison.OrdinalIgnoreCase);
        var poster = PickArtwork(images, "posters", preferPersian ? "fa" : "en")
            ?? (preferPersian ? null : GetString(root, "poster_path"));
        var backdrop = PickArtwork(images, "backdrops", preferPersian ? "fa" : "en")
            ?? GetString(root, "backdrop_path");

        var metadata = new MovieMetadata
        {
            Provider = Name,
            ProviderItemId = $"{tmdbId}:{_options.Language}",
            TmdbId = tmdbId,
            ImdbId = GetString(externalIds, "imdb_id"),
            Title = preferPersian ? TmdbPersianTitle.Read(root) : GetString(root, "title"),
            OriginalTitle = GetString(root, "original_title"),
            Overview = GetString(root, "overview"),
            ReleaseDate = GetString(root, "release_date"),
            RuntimeMinutes = GetInt(root, "runtime"),
            OriginalLanguage = GetString(root, "original_language"),
            CountryCodes = countries.ValueKind == JsonValueKind.Array
                ? string.Join(",", countries.EnumerateArray().Select(x => GetString(x, "iso_3166_1")).Where(x => !string.IsNullOrWhiteSpace(x)))
                : null,
            Genres = genres.ValueKind == JsonValueKind.Array
                ? string.Join(", ", genres.EnumerateArray().Select(x => GetString(x, "name")).Where(x => !string.IsNullOrWhiteSpace(x)))
                : null,
            PosterPath = poster is { Length: > 0 } ? $"{_options.ImageBaseUrl}original{poster}" : null,
            BackdropPath = backdrop is { Length: > 0 } ? $"{_options.ImageBaseUrl}original{backdrop}" : null,
            Rating = GetDouble(root, "vote_average"),
            AgeRating = GetCertification(releaseDates),
            SourceUrl = $"https://www.themoviedb.org/movie/{tmdbId}"
        };

        foreach (var field in new[] { "production_countries", "spoken_languages" })
            if (root.TryGetProperty(field, out var referenceData))
                metadata.RawFields[field] = referenceData.GetRawText();
        if (root.TryGetProperty("budget", out var budgetElement) && budgetElement.ValueKind == JsonValueKind.Number)
        {
            var budget = MovieBudgetValue.Parse(budgetElement.GetRawText() + " USD");
            if (budget is not null) metadata.RawFields["budgetWithCurrency"] = budget.Display;
        }
        if (root.TryGetProperty("revenue", out var revenueElement) && revenueElement.ValueKind == JsonValueKind.Number)
        {
            var revenue = MovieBudgetValue.Parse(revenueElement.GetRawText() + " USD");
            if (revenue is not null) metadata.RawFields["revenueWithCurrency"] = revenue.Display;
        }
        metadata.RawFields["language"] = _options.Language;
        metadata.RawFields["title"] = metadata.Title;
        metadata.RawFields["original_title"] = metadata.OriginalTitle;
        metadata.RawFields["overview"] = metadata.Overview;
        metadata.RawFields["release_date"] = metadata.ReleaseDate;
        metadata.RawFields["runtime"] = metadata.RuntimeMinutes?.ToString(CultureInfo.InvariantCulture);
        metadata.RawFields["vote_average"] = metadata.Rating?.ToString(CultureInfo.InvariantCulture);
        metadata.RawFields["imdb_id"] = metadata.ImdbId;
        return metadata;
    }


    public async Task<IReadOnlyList<TmdbCredit>> GetCreditsAsync(
        int tmdbId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        if (tmdbId <= 0) throw new ArgumentOutOfRangeException(nameof(tmdbId));

        var uri = BuildUri($"movie/{tmdbId}/credits", new Dictionary<string, string?>
        {
            ["language"] = _options.Language
        });
        using var response = await _http.GetAsync(uri, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = json.RootElement;
        var credits = new List<TmdbCredit>();

        var cast = TryGet(root, "cast");
        if (cast.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in cast.EnumerateArray())
            {
                var personId = GetInt(item, "id");
                var name = GetString(item, "name");
                if (personId <= 0 || string.IsNullOrWhiteSpace(name)) continue;
                var profile = GetString(item, "profile_path");
                credits.Add(new TmdbCredit(personId, name, GetString(item, "original_name"),
                    "Cast", GetString(item, "character"), null,
                    GetInt(item, "order"), profile is null ? null : $"{_options.ImageBaseUrl}w500{profile}"));
            }
        }

        var crew = TryGet(root, "crew");
        if (crew.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in crew.EnumerateArray())
            {
                var personId = GetInt(item, "id");
                var name = GetString(item, "name");
                if (personId <= 0 || string.IsNullOrWhiteSpace(name)) continue;
                var job = GetString(item, "job");
                var department = GetString(item, "department");
                var profile = GetString(item, "profile_path");
                credits.Add(new TmdbCredit(personId, name, GetString(item, "original_name"),
                    "Crew", null, job ?? department, 10000,
                    profile is null ? null : $"{_options.ImageBaseUrl}w500{profile}"));
            }
        }

        return credits;
    }

    /// <summary>
    /// One TMDB request per person for personal facts, English and Persian biographies,
    /// and the verified IMDb external ID. The translations and external_ids responses
    /// are appended by TMDB; no per-field follow-up HTTP calls are required.
    /// </summary>
    public sealed record PreviewPersonDetails(
        string? ImdbId, string? BiographyEnglish, string? BiographyPersian,
        string? Birthday, string? Deathday, string? PlaceOfBirth);

    public async Task<PreviewPersonDetails> GetPreviewPersonDetailsAsync(
        int personId, CancellationToken cancellationToken = default)
    {
        if (personId <= 0) return new(null, null, null, null, null, null);
        EnsureConfigured();
        var uri = BuildUri($"person/{personId}", new Dictionary<string, string?>
        {
            ["language"] = "en-US",
            ["append_to_response"] = "external_ids,translations"
        });
        using var response = await GetWithTransientRetryAsync(uri, personId, "en-US", cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        var id = GetString(TryGet(root, "external_ids"), "imdb_id");
        if (id is not null && !System.Text.RegularExpressions.Regex.IsMatch(id, @"^nm[0-9]+$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)) id = null;
        string? persianBiography = null;
        var translations = TryGet(TryGet(root, "translations"), "translations");
        if (translations.ValueKind == JsonValueKind.Array)
        {
            foreach (var translation in translations.EnumerateArray())
            {
                if (!string.Equals(GetString(translation, "iso_639_1"), "fa", StringComparison.OrdinalIgnoreCase))
                    continue;
                var text = GetString(TryGet(translation, "data"), "biography");
                if (!string.IsNullOrWhiteSpace(text)) { persianBiography = text; break; }
            }
        }
        return new(id, GetString(root, "biography"), persianBiography,
            GetString(root, "birthday"), GetString(root, "deathday"), GetString(root, "place_of_birth"));
    }

    /// <summary>TMDB person facts and biography from a single person-details response.</summary>
    public sealed record PersonDetails(string? Biography, string? Birthday, string? Deathday, string? PlaceOfBirth);

    public async Task<PersonDetails> GetPersonDetailsAsync(int personId, string language, CancellationToken cancellationToken = default)
    {
        if (personId <= 0) return new(null, null, null, null);
        EnsureConfigured();
        var uri = BuildUri($"person/{personId}", new Dictionary<string, string?> { ["language"] = language });
        using var response = await GetWithTransientRetryAsync(uri, personId, language, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = json.RootElement;
        return new(GetString(root, "biography"), GetString(root, "birthday"),
            GetString(root, "deathday"), GetString(root, "place_of_birth"));
    }

    /// <summary>TMDB person biography in the requested language; empty text means unavailable.</summary>
    public async Task<string?> GetPersonBiographyAsync(int personId, string language, CancellationToken cancellationToken = default) =>
        (await GetPersonDetailsAsync(personId, language, cancellationToken).ConfigureAwait(false)).Biography;

    private async Task<HttpResponseMessage> GetWithTransientRetryAsync(
        Uri uri, int personId, string language, CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await _http.GetAsync(uri, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (attempt < maxAttempts && !IsCertificateFailure(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(700 * attempt), cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                var detail = string.Join(" --> ", ExceptionMessages(ex));
                throw new HttpRequestException(
                    $"TMDB biography request failed (person={personId}, language={language}). {detail}", ex);
            }
        }
    }

    private static bool IsCertificateFailure(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is AuthenticationException) return true;
            var message = current.Message;
            if (message.Contains("certificate", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("SSL", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("TLS", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static IEnumerable<string> ExceptionMessages(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (!string.IsNullOrWhiteSpace(current.Message)) yield return current.Message;
    }

    /// <summary>Resolve IMDb person identity using TMDB's authoritative person external IDs.</summary>
    public async Task<string?> GetPersonImdbIdAsync(int personId, CancellationToken cancellationToken = default)
    {
        if (personId <= 0) return null;
        EnsureConfigured();
        var uri = BuildUri($"person/{personId}/external_ids", new Dictionary<string, string?>());
        using var response = await _http.GetAsync(uri, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var id = GetString(json.RootElement, "imdb_id");
        return id is not null && System.Text.RegularExpressions.Regex.IsMatch(id, @"^nm[0-9]+$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? id : null;
    }

    private static string? PickArtwork(JsonElement images, string collection, string language)
    {
        var items = TryGet(images, collection);
        if (items.ValueKind != JsonValueKind.Array) return null;
        // Never mislabel an English poster as a Persian poster. Backdrops can
        // fall back to the general poster_path-independent backdrop URL.
        var candidates = items.EnumerateArray()
            .Where(x => string.Equals(GetString(x, "iso_639_1"), language, StringComparison.OrdinalIgnoreCase))
            .Select(x => new
            {
                Path = GetString(x, "file_path"),
                Votes = GetDouble(x, "vote_average") ?? 0,
                Width = GetInt(x, "width")
            })
            .Where(x => !string.IsNullOrWhiteSpace(x.Path))
            .OrderByDescending(x => x.Votes)
            .ThenByDescending(x => x.Width)
            .FirstOrDefault();
        return candidates?.Path;
    }

    private Uri BuildUri(string path, IReadOnlyDictionary<string, string?> query)
    {
        var values = query.Where(x => !string.IsNullOrWhiteSpace(x.Value))
            .Select(x => $"{Uri.EscapeDataString(x.Key)}={Uri.EscapeDataString(x.Value!)}")
            .ToList();
        // TMDB v3 API key is sent as a query parameter. Never log this URI.
        values.Add($"api_key={Uri.EscapeDataString(_options.ApiKey!)}");
        return new Uri($"https://api.themoviedb.org/3/{path}?{string.Join("&", values)}");
    }

    private void EnsureConfigured()
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
            throw new InvalidOperationException(
                "TMDB API key is missing. Set MOVIEMANAGER_TMDB_API_KEY in your Windows user environment.");
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(ct);
        if (body.Length > 500) body = body[..500];
        throw new HttpRequestException(
            $"TMDB returned {(int)response.StatusCode} ({response.ReasonPhrase}). {body}",
            null, response.StatusCode);
    }

    private static string? GetCertification(JsonElement releaseDates)
    {
        var results = TryGet(releaseDates, "results");
        if (results.ValueKind != JsonValueKind.Array) return null;

        var countries = results.EnumerateArray().ToList();
        var preferred = countries.FirstOrDefault(x => GetString(x, "iso_3166_1") == "US");
        if (preferred.ValueKind == JsonValueKind.Undefined)
            preferred = countries.FirstOrDefault(x => GetString(x, "iso_3166_1") == "GB");
        if (preferred.ValueKind == JsonValueKind.Undefined)
            preferred = countries.FirstOrDefault();

        var dates = TryGet(preferred, "release_dates");
        if (dates.ValueKind != JsonValueKind.Array) return null;
        return dates.EnumerateArray()
            .Select(x => GetString(x, "certification"))
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
    }

    private static JsonElement TryGet(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value)
            ? value : default;

    private static string? GetString(JsonElement parent, string name)
    {
        var value = TryGet(parent, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static int GetInt(JsonElement parent, string name)
    {
        var value = TryGet(parent, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : 0;
    }

    private static int? GetNullableInt(JsonElement parent, string name)
    {
        var value = TryGet(parent, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
    }

    private static double? GetDouble(JsonElement parent, string name)
    {
        var value = TryGet(parent, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : null;
    }
}
