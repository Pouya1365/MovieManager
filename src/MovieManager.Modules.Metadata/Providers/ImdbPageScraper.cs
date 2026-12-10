using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Providers;

/// <summary>
/// IMDb metadata provider backed exclusively by PuppeteerSharp + script#__NEXT_DATA__.
/// Every page payload is retained intact in RawFields so future fields can be mapped
/// without having to scrape IMDb again.
/// </summary>
public sealed class ImdbPageScraper
{
    private static readonly (string Key, string Path)[] DetailPages =
    {
        ("ratings", "ratings"),
        ("reviews", "reviews"),
        ("awards", "awards"),
        ("fullcredits", "fullcredits"),
        ("taglines", "taglines"),
        ("locations", "locations"),
        ("companycredits", "companycredits"),
        ("boxoffice", "boxoffice"),
        ("plotsummary", "plotsummary"),
        ("keywords", "keywords")
    };

    private const int MaxConcurrentDetailPages = 2;
    private const int MaxFlattenedFieldsPerPage = 25_000;

    public async Task<MovieMetadata?> GetByImdbIdAsync(
        string imdbId, CancellationToken ct = default)
    {
        if (!Regex.IsMatch(imdbId ?? "", @"^tt\d{5,12}$", RegexOptions.IgnoreCase))
            throw new ArgumentException("IMDb ID must look like tt1234567.", nameof(imdbId));

        imdbId = imdbId.Trim().ToLowerInvariant();
        await using var browser = new ImdbNextDataBrowser();

        var mainUrl = ImdbUrlBuilder.BuildTitleUrl(imdbId);
        using var mainPage = await browser.LoadAsync(mainUrl, "main", ct).ConfigureAwait(false);

        var metadata = new MovieMetadata
        {
            Provider = "IMDb",
            ProviderItemId = imdbId,
            ImdbId = imdbId,
            SourceUrl = mainUrl
        };

        StorePagePayload(metadata, mainPage);

        // The main title page uses props.pageProps.aboveTheFoldData.
        ExtractMainPage(metadata, mainPage.Document.RootElement);

        // Main-page credits remain useful when the separate companycredits route fails.
        // Scope extraction to this title's company fields, excluding recommendations.
        foreach (var column in new[] { "mainColumnData", "aboveTheFoldData" })
            foreach (var field in new[] { "production", "productionCompanies", "distributors", "companyCredits" })
            {
                var companyData = Path(mainPage.Document.RootElement, "props", "pageProps", column, field);
                if (companyData.HasValue) ExtractCompanies(metadata, companyData.Value);
            }


        // Detail pages each have their own pageProps/contentData shape. Preserve each
        // entire __NEXT_DATA__ document, even when no known field extractor exists yet.
        using var concurrency = new SemaphoreSlim(MaxConcurrentDetailPages);
        var pageTasks = DetailPages.Select(async page =>
        {
            await concurrency.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var url = ImdbUrlBuilder.BuildTitleUrl(imdbId, page.Path);
                var loaded = await browser.LoadAsync(url, page.Key, ct).ConfigureAwait(false);
                return (Page: loaded, Error: (string?)null, Key: page.Key);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (Page: (ImdbNextDataPage?)null, Error: ex.Message, Key: page.Key);
            }
            finally
            {
                concurrency.Release();
            }
        }).ToArray();

        var pageResults = await Task.WhenAll(pageTasks).ConfigureAwait(false);
        foreach (var result in pageResults)
        {
            if (result.Page is null)
            {
                metadata.RawFields[$"imdb.page.{result.Key}.status"] = "failed";
                metadata.RawFields[$"imdb.page.{result.Key}.error"] = result.Error;
                continue;
            }

            using (var page = result.Page)
            {
                StorePagePayload(metadata, page);
                if (page.PageKey == "taglines")
                    ExtractTaglines(metadata, page.Document.RootElement);
                else if (page.PageKey == "ratings")
                    ExtractRatingsPage(metadata, page.Document.RootElement);
                else if (page.PageKey == "fullcredits")
                    ExtractCreditHints(metadata, page.Document.RootElement);
                else if (page.PageKey == "awards")
                    ExtractAwardCounters(metadata, page.Document.RootElement);
                else if (page.PageKey == "companycredits")
                    ExtractCompanies(metadata, page.Document.RootElement);
                else if (page.PageKey == "plotsummary")
                    ExtractStoryline(metadata, page.Document.RootElement);
            }
        }

        // Awards may be present on the main page even when /awards is blocked.
        ExtractAwardCounters(metadata, mainPage.Document.RootElement);

        // The main payload occasionally includes detailed plotSummaries as well.
        if (Read(metadata, "storyline") is null)
            ExtractStoryline(metadata, mainPage.Document.RootElement);

        // Taglines may also appear on the main payload in some IMDb page variants.
        if (Read(metadata, "taglines") is null)
            ExtractTaglines(metadata, mainPage.Document.RootElement);

        metadata.RawFields["imdb.scraper.engine"] = "PuppeteerSharp";
        metadata.RawFields["imdb.scraper.source"] = "script#__NEXT_DATA__ only";
        metadata.RawFields["imdb.scraper.pageCount.requested"] =
            (DetailPages.Length + 1).ToString(CultureInfo.InvariantCulture);
        metadata.RawFields["imdb.scraper.pageCount.loaded"] =
            metadata.RawFields.Keys.Count(k => k.StartsWith("imdb.page.", StringComparison.OrdinalIgnoreCase)
                && k.EndsWith(".status", StringComparison.OrdinalIgnoreCase)
                && metadata.RawFields[k] == "loaded").ToString(CultureInfo.InvariantCulture);

        // A valid __NEXT_DATA__ page is still a useful result even if a field is absent.
        return metadata;
    }

    private static void StorePagePayload(MovieMetadata metadata, ImdbNextDataPage page)
    {
        var prefix = $"imdb.page.{page.PageKey}";
        var budget = MovieBudgetValue.FromImdb(page.Document.RootElement, metadata.ImdbId ?? metadata.ProviderItemId);
        if (budget is not null) metadata.RawFields["budgetWithCurrency"] = budget.Display;
        var revenue = MovieBudgetValue.FromImdb(page.Document.RootElement, metadata.ImdbId ?? metadata.ProviderItemId, worldwideGross: true);
        if (revenue is not null) metadata.RawFields["revenueWithCurrency"] = revenue.Display;
        metadata.RawFields[$"{prefix}.status"] = "loaded";
        metadata.RawFields[$"{prefix}.url"] = page.Url;
        metadata.RawFields[$"{prefix}.httpStatus"] = page.HttpStatus.ToString(CultureInfo.InvariantCulture);
        metadata.RawFields[$"{prefix}.pageTitle"] = page.PageTitle;
        metadata.RawFields[$"{prefix}.jsonLength"] = page.Json.Length.ToString(CultureInfo.InvariantCulture);
        metadata.RawFields[$"{prefix}.nextData"] = page.Json;
        if (page.TopRank is > 0)
        {
            metadata.RawFields["imdb.topRanking.rank"] = page.TopRank.Value.ToString(CultureInfo.InvariantCulture);
            metadata.RawFields["imdb.topRanking.sourcePage"] = page.PageKey;
        }
        if (!string.IsNullOrWhiteSpace(page.KeywordLinksJson))
            metadata.RawFields[$"{prefix}.keywordLinks"] = page.KeywordLinksJson;

        // A bounded flattened index makes the payload searchable in logs/debug UI;
        // the complete original JSON above is never truncated.
        var flattened = 0;
        FlattenJson(page.Document.RootElement, prefix + ".field", metadata.RawFields,
            ref flattened, MaxFlattenedFieldsPerPage, 0);
        metadata.RawFields[$"{prefix}.flattenedFieldCount"] =
            flattened.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Extract strictly numeric award counters (never free-text page fields).
    /// Mirrors the original Scrapping/AwardsExtractor.cs mapping.
    /// Unknown counters remain unknown; other-awards counts are derived only
    /// when both the total and prestigious/Oscar count are available.
    /// </summary>
    private static void ExtractAwardCounters(MovieMetadata metadata, JsonElement root)
    {
        var counts = MovieManager.Modules.Metadata.Services.MovieAwardCountersService.Parse(root);
        Put("imdb.awards.totalWins", counts.TotalWins);
        Put("imdb.awards.totalNominations", counts.TotalNominations);
        Put("imdb.awards.oscarWins", counts.OscarWins);
        Put("imdb.awards.oscarNominations", counts.OscarNominations);

        void Put(string key, int? count)
        {
            if (count.HasValue && count.Value >= 0)
                metadata.RawFields[key] = count.Value.ToString(CultureInfo.InvariantCulture);
        }
    }

    private static void ExtractMainPage(MovieMetadata metadata, JsonElement root)
    {
        var above = Path(root, "props", "pageProps", "aboveTheFoldData");
        if (above is null)
        {
            metadata.RawFields["imdb.main.extractorStatus"] =
                "props.pageProps.aboveTheFoldData not found in __NEXT_DATA__";
            return;
        }

        var data = above.Value;
        metadata.Title = ReadText(Path(data, "titleText"));
        metadata.OriginalTitle = ReadText(Path(data, "originalTitleText")) ?? metadata.Title;
        metadata.ReleaseDate = ReadText(Path(data, "releaseYear", "year"));
        metadata.RuntimeMinutes = ReadInt(Path(data, "runtime", "seconds")) is int seconds && seconds > 0
            ? seconds / 60 : null;
        metadata.PosterPath = ReadText(Path(data, "primaryImage", "url"));
        metadata.Overview = ReadText(Path(data, "plot", "plotText", "plainText"))
            ?? ReadText(Path(data, "plot", "plainText"));

        var ratingSummary = Path(data, "ratingsSummary");
        if (ratingSummary is not null)
        {
            metadata.Rating = ReadDouble(Path(ratingSummary.Value, "aggregateRating"));
            metadata.RatingVoteCount = ReadInt(Path(ratingSummary.Value, "voteCount"));
        }

        metadata.RawFields["imdb.main.extractorStatus"] = "aboveTheFoldData found";
        metadata.RawFields["ratingValue"] = metadata.Rating?.ToString(CultureInfo.InvariantCulture);
        metadata.RawFields["ratingCount"] = metadata.RatingVoteCount?.ToString(CultureInfo.InvariantCulture);
        metadata.RawFields["voteCount"] = metadata.RatingVoteCount?.ToString(CultureInfo.InvariantCulture);
        metadata.RawFields["numVotes"] = metadata.RatingVoteCount?.ToString(CultureInfo.InvariantCulture);

        var genres = Path(data, "genres", "genres");
        if (genres is { ValueKind: JsonValueKind.Array })
        {
            var names = genres.Value.EnumerateArray()
                .Select(x => ReadText(x)).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct()
                .ToArray();
            metadata.Genres = string.Join(", ", names!);
        }

        metadata.OriginalLanguage = ReadText(Path(data, "originalLanguage", "text"));
        metadata.AgeRating = ReadText(Path(data, "certificate", "rating"));
    }

    /// <summary>
    /// Reads full plot summaries from the IMDb plotsummary __NEXT_DATA__ payload.
    /// This is deliberately distinct from the short above-the-fold Overview.
    /// </summary>
    private static void ExtractStoryline(MovieMetadata metadata, JsonElement root)
    {
        // Preserve the exact semantic mapping from the user's PlotExtractor.cs:
        // plotSummaries.edges[0] = Plot, plotSummaries.edges[1] = Storyline.
        // Do NOT infer Storyline from plotSynopsis, the main-page overview,
        // or the first summary. Different texts are not interchangeable.
        var edges = Path(root, "props", "pageProps", "contentData", "data", "title", "plotSummaries", "edges")
            ?? Path(root, "props", "pageProps", "mainColumnData", "title", "plotSummaries", "edges");
        if (edges is not { ValueKind: JsonValueKind.Array })
        {
            metadata.RawFields["imdb.storyline.status"] = "plotSummaries.edges not present";
            return;
        }

        var summaries = edges.Value.EnumerateArray().Take(2).ToArray();
        if (summaries.Length < 2)
        {
            metadata.RawFields["imdb.storyline.status"] = "IMDb returned fewer than two plotSummaries; no verified Storyline";
            return;
        }

        var texts = new List<string>();
        var sourceText = Path(summaries[1], "node", "plotText", "plaidHtml")
            ?? Path(summaries[1], "node", "plotText", "plainText");
        if (sourceText is { ValueKind: JsonValueKind.String })
            AddStorylineText(sourceText.Value.GetString(), texts);
        if (texts.Count == 0)
        {
            metadata.RawFields["imdb.storyline.status"] = "Second plot summary missing text";
            return;
        }

        // Exactly one candidate: the second summary, as in PlotExtractor.cs.
        metadata.RawFields["storyline"] = texts[0];
        metadata.RawFields["storylinesJson"] = JsonSerializer.Serialize(texts);
        metadata.RawFields["storylineCount"] = "1";
        metadata.RawFields["imdb.storyline.status"] = "loaded from plotSummaries.edges[1].node.plotText";
    }

    private static void CollectPlotScopes(JsonElement element, List<JsonElement> found, int depth)
    {
        if (depth > 45 || found.Count > 100) return;
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name.Equals("plotSummaries", StringComparison.OrdinalIgnoreCase))
                {
                    found.Add(property.Value);
                    continue;
                }
                CollectPlotScopes(property.Value, found, depth + 1);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray())
                CollectPlotScopes(child, found, depth + 1);
    }

    private static void CollectPlotSynopsisScopes(JsonElement element, List<JsonElement> found, int depth)
    {
        if (depth > 45 || found.Count > 100) return;
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name.Equals("plotSynopsis", StringComparison.OrdinalIgnoreCase)
                    || property.Name.Equals("plotSynopses", StringComparison.OrdinalIgnoreCase))
                    found.Add(property.Value);
                else CollectPlotSynopsisScopes(property.Value, found, depth + 1);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray()) CollectPlotSynopsisScopes(child, found, depth + 1);
    }

    private static void CollectPlotTexts(JsonElement element, List<string> texts, int depth)
    {
        if (depth > 35 || texts.Count >= 100) return;
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
                CollectPlotTexts(child, texts, depth + 1);
            return;
        }
        if (element.ValueKind == JsonValueKind.String)
        {
            AddStorylineText(element.GetString(), texts);
            return;
        }
        if (element.ValueKind != JsonValueKind.Object) return;

        // Known fields holding prose. Avoid traversing arbitrary metadata fields
        // (e.g. author names, badges and votes) as if they were story text.
        foreach (var key in new[] { "plotText", "displayableProperty", "plainText", "plaidHtml", "text", "value", "summary", "body", "description" })
        {
            var candidate = Path(element, key);
            if (candidate.HasValue && candidate.Value.ValueKind == JsonValueKind.String)
                AddStorylineText(candidate.Value.GetString(), texts);
        }
        foreach (var property in element.EnumerateObject())
        {
            if (property.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) continue;
            if (property.Name.Equals("edges", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("nodes", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("items", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("node", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("plotText", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("displayableProperty", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("value", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("text", StringComparison.OrdinalIgnoreCase))
                CollectPlotTexts(property.Value, texts, depth + 1);
        }
    }

    private static void AddStorylineText(string? raw, List<string> texts)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        var cleaned = Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(raw, "<[^>]+>", " ")), @"\s+", " ").Trim();
        if (cleaned.Length < 50 || cleaned.Length > 60000
            || texts.Contains(cleaned, StringComparer.OrdinalIgnoreCase)) return;
        texts.Add(cleaned);
    }

    private static void ExtractRatingsPage(MovieMetadata metadata, JsonElement root)
    {
        var ratingSummary = FindObject(root, "ratingsSummary");
        if (ratingSummary is null) return;

        metadata.Rating ??= ReadDouble(Path(ratingSummary.Value, "aggregateRating"));
        metadata.RatingVoteCount ??= ReadInt(Path(ratingSummary.Value, "voteCount"));
        metadata.RawFields["ratingValue"] ??= metadata.Rating?.ToString(CultureInfo.InvariantCulture);
        metadata.RawFields["ratingCount"] ??= metadata.RatingVoteCount?.ToString(CultureInfo.InvariantCulture);
        metadata.RawFields["voteCount"] ??= metadata.RatingVoteCount?.ToString(CultureInfo.InvariantCulture);
    }

    private static void ExtractTaglines(MovieMetadata metadata, JsonElement root)
    {
        var taglinesWrapper = Path(root, "props", "pageProps", "contentData", "data", "title", "taglines")
            ?? Path(root, "props", "pageProps", "mainColumnData", "title", "taglines")
            ?? FindObject(root, "taglines");

        if (taglinesWrapper is null) return;
        var edges = Path(taglinesWrapper.Value, "edges");
        if (edges is not { ValueKind: JsonValueKind.Array }) return;

        var values = new List<string>();
        foreach (var edge in edges.Value.EnumerateArray())
        {
            var html = ReadText(Path(edge, "node", "displayableProperty", "value", "plaidHtml"))
                ?? ReadText(Path(edge, "node", "text"));
            if (string.IsNullOrWhiteSpace(html)) continue;

            var decoded = WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " "));
            decoded = Regex.Replace(decoded, @"\s+", " ").Trim();
            if (decoded.Length > 0 && !values.Contains(decoded, StringComparer.OrdinalIgnoreCase))
                values.Add(decoded);
        }

        if (values.Count == 0) return;
        metadata.RawFields["taglines"] = JsonSerializer.Serialize(values);
        metadata.RawFields["taglinesText"] = string.Join(Environment.NewLine, values);
        metadata.RawFields["tagline"] = values[0];
        metadata.RawFields["taglineCount"] = values.Count.ToString(CultureInfo.InvariantCulture);
    }

    // Only accept typed IMDb company identifiers; never guess identities from arbitrary names.
    private static void ExtractCompanies(MovieMetadata metadata, JsonElement root)
    {
        var companies = ImdbCompanyExtractor.Extract(root);
        if (metadata.RawFields.TryGetValue("imdb.companycredits.typedCompanies", out var previous)
            && !string.IsNullOrWhiteSpace(previous))
        {
            using var existing = JsonDocument.Parse(previous);
            foreach (var company in ImdbCompanyExtractor.Extract(existing.RootElement))
                companies.TryAdd(company.Key, company.Value);
        }
        if (companies.Count > 0)
            metadata.RawFields["imdb.companycredits.typedCompanies"] = JsonSerializer.Serialize(
                companies.Select(x => new { id = x.Key, name = x.Value }));
    }

    private static void ExtractCreditHints(MovieMetadata metadata, JsonElement root)
    {
        // Preserve the complete credits page in nextData. This lightweight pass also records
        // person-like IDs/names for future typed mapping without guessing credit categories.
        var found = new List<string>();
        CollectIdNamePairs(root, found, 0);
        if (found.Count > 0)
            metadata.RawFields["imdb.fullcredits.idNameHints"] = JsonSerializer.Serialize(found);
    }

    private static void CollectIdNamePairs(JsonElement element, List<string> output, int depth)
    {
        if (depth > 24 || output.Count >= 5000) return;
        if (element.ValueKind == JsonValueKind.Object)
        {
            var id = ReadText(Path(element, "id"));
            var name = ReadText(Path(element, "nameText", "text")) ?? ReadText(Path(element, "name"));
            if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name))
                output.Add(JsonSerializer.Serialize(new { id, name }));
            foreach (var property in element.EnumerateObject())
                CollectIdNamePairs(property.Value, output, depth + 1);
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray())
                CollectIdNamePairs(child, output, depth + 1);
    }

    private static void FlattenJson(JsonElement element, string path,
        Dictionary<string, string?> output, ref int count, int limit, int depth)
    {
        if (count >= limit || depth > 30) return;
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
                FlattenJson(property.Value, path + "." + property.Name, output,
                    ref count, limit, depth + 1);
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray())
                FlattenJson(item, path + "[" + index++ + "]", output,
                    ref count, limit, depth + 1);
        }
        else if (element.ValueKind is JsonValueKind.String or JsonValueKind.Number or
                 JsonValueKind.True or JsonValueKind.False)
        {
            var value = element.ToString();
            if (value.Length > 20_000) value = value[..20_000];
            output[path] = value;
            count++;
        }
    }

    private static JsonElement? Path(JsonElement element, params string[] segments)
    {
        var current = element;
        foreach (var segment in segments)
        {
            if (current.ValueKind != JsonValueKind.Object) return null;
            JsonElement next = default;
            var found = false;
            foreach (var property in current.EnumerateObject())
            {
                if (!property.Name.Equals(segment, StringComparison.OrdinalIgnoreCase)) continue;
                next = property.Value;
                found = true;
                break;
            }
            if (!found) return null;
            current = next;
        }
        return current;
    }

    private static JsonElement? FindObject(JsonElement element, string propertyName, int depth = 0)
    {
        if (depth > 30) return null;
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.Object)
                    return property.Value;
                var nested = FindObject(property.Value, propertyName, depth + 1);
                if (nested is not null) return nested;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var nested = FindObject(item, propertyName, depth + 1);
                if (nested is not null) return nested;
            }
        }
        return null;
    }

    private static string? ReadText(JsonElement? element)
    {
        if (!element.HasValue) return null;
        var value = element.Value;
        if (value.ValueKind == JsonValueKind.String) return value.GetString();
        if (value.ValueKind == JsonValueKind.Number) return value.ToString();
        if (value.ValueKind == JsonValueKind.Object)
            return ReadText(Path(value, "text")) ?? ReadText(Path(value, "plainText")) ??
                   ReadText(Path(value, "value"));
        return null;
    }

    private static int? ReadInt(JsonElement? element)
    {
        if (!element.HasValue) return null;
        var value = element.Value;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
            return number;
        return int.TryParse(value.ToString().Replace(",", ""), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out number) ? number : null;
    }

    private static double? ReadDouble(JsonElement? element)
    {
        if (!element.HasValue) return null;
        var value = element.Value;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number))
            return number;
        return double.TryParse(value.ToString().Replace(",", ""), NumberStyles.Float,
            CultureInfo.InvariantCulture, out number) ? number : null;
    }

    private static string? Read(MovieMetadata metadata, string key) =>
        metadata.RawFields.TryGetValue(key, out var value) ? value : null;
}
