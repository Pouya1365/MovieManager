using System.IO;
using System.Net.Http;
using System.Text.Json;
using MovieManager.Modules.Metadata.Models;
using MovieManager.Modules.Metadata.Providers;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>
/// Builds an editable, in-memory preview from provider results. This service deliberately has
/// no DbContext dependency: provider data cannot reach the catalog until a later explicit commit.
/// </summary>
public sealed class MetadataImportPreviewBuilder
{
    public MetadataImportPreview Build(
        string query,
        MovieSearchCandidate selectedCandidate,
        MovieMetadata? tmdbEnglish,
        MovieMetadata? tmdbPersian,
        MovieMetadata? imdb,
        MovieMetadata? rottenTomatoes)
    {
        ArgumentNullException.ThrowIfNull(selectedCandidate);

        var fields = new List<MetadataImportFieldPreview>
        {
            CreateField("TitleEnglish", "عنوان انگلیسی", true,
                Candidate("IMDb", imdb?.Title, imdb?.ProviderItemId, "en"),
                Candidate("TMDB", tmdbEnglish?.Title, tmdbEnglish?.ProviderItemId, "en")),
            CreateField("TitlePersian", "عنوان فارسی", false,
                Candidate("TMDB", TmdbPersianTitle.IsDisplayable(tmdbPersian?.Title) ? tmdbPersian?.Title : null, tmdbPersian?.ProviderItemId, "fa"),
                Candidate("Ollama", null, languageCode: "fa", machineTranslated: true)),
            CreateField("OverviewEnglish", "خلاصه انگلیسی", false,
                Candidate("IMDb", imdb?.Overview ?? Read(imdb, "overview", "plot"), imdb?.ProviderItemId, "en"),
                Candidate("TMDB", tmdbEnglish?.Overview, tmdbEnglish?.ProviderItemId, "en")),
            BuildStorylineField(imdb),
            CreateField("StorylinePersian", "Storyline — ترجمه فارسی", false,
                Candidate("TMDB", null, tmdbPersian?.ProviderItemId, "fa")),
            CreateField("OverviewPersian", "خلاصه فارسی", false,
                Candidate("TMDB", tmdbPersian?.Overview, tmdbPersian?.ProviderItemId, "fa"),
                Candidate("Ollama", null, languageCode: "fa", machineTranslated: true)),
            CreateField("TaglineEnglish", "شعارهای انگلیسی (تمام موارد)", false,
                Candidate("IMDb", Read(imdb, "taglinesText", "tagline"), imdb?.ProviderItemId, "en"),
                Candidate("TMDB", Read(tmdbEnglish, "tagline"), tmdbEnglish?.ProviderItemId, "en")),
            CreateField("ImdbVoteCount", "تعداد رأی‌های IMDb", false,
                Candidate("IMDb", imdb?.RatingVoteCount?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    imdb?.ProviderItemId)),
            CreateField("ImdbDataCoverage", "صفحه‌های دریافت‌شده IMDb", false,
                Candidate("IMDb", BuildImdbCoverage(imdb), imdb?.ProviderItemId)),
            CreateField("TaglinePersian", "شعار فارسی", false,
                Candidate("TMDB", Read(tmdbPersian, "tagline"), tmdbPersian?.ProviderItemId, "fa"),
                Candidate("Ollama", null, languageCode: "fa", machineTranslated: true)),
            CreateField("ImdbRating", "امتیاز IMDb", false,
                Candidate("IMDb", imdb?.Rating?.ToString(System.Globalization.CultureInfo.InvariantCulture), imdb?.ProviderItemId),
                Candidate("TMDB", null)),
            CreateField("ImdbTopRank", "رتبه در فهرست برترین‌های IMDb", false,
                Candidate("IMDb", Read(imdb, "imdb.topRanking.rank"), imdb?.ProviderItemId)),
            CreateField("TmdbRating", "امتیاز TMDB", false,
                Candidate("TMDB", tmdbEnglish?.Rating?.ToString(System.Globalization.CultureInfo.InvariantCulture), tmdbEnglish?.ProviderItemId)),
            CreateField("RottenTomatoesCriticScore", "امتیاز منتقدان Rotten Tomatoes", false,
                Candidate("RottenTomatoes", Read(rottenTomatoes, "criticScore", "tomatometerScore"), rottenTomatoes?.ProviderItemId)),
            CreateField("RottenTomatoesAudienceScore", "امتیاز مخاطبان Rotten Tomatoes", false,
                Candidate("RottenTomatoes", Read(rottenTomatoes, "audienceScore"), rottenTomatoes?.ProviderItemId)),
            // Artwork is intentionally three independent assets. Persian and English posters
            // must never compete for one selection; backdrop is a separate, language-neutral asset.
            CreateField("PosterEnglish", "پوستر انگلیسی — IMDb یا TMDB", false,
                Candidate("IMDb", imdb?.PosterPath, imdb?.ProviderItemId, "en"),
                Candidate("TMDB", tmdbEnglish?.PosterPath, tmdbEnglish?.ProviderItemId, "en")),
            CreateField("PosterPersian", "پوستر فارسی", false,
                Candidate("TMDB", tmdbPersian?.PosterPath, tmdbPersian?.ProviderItemId, "fa")),
            CreateField("Backdrop", "تصویر پس‌زمینه — TMDB Backdrop", false,
                Candidate("TMDB", tmdbEnglish?.BackdropPath ?? tmdbPersian?.BackdropPath, tmdbEnglish?.ProviderItemId, "en"))
        };

        // Individual tagline entries retain stable pair indices.  The corresponding
        // Persian entry can be filled manually without merging all English taglines.
        var imdbTaglines = Read(imdb, "taglinesText", "tagline");
        if (!string.IsNullOrWhiteSpace(imdbTaglines))
        {
            // Remove legacy newline-joined fields: each tagline must be individually selectable.
            fields.RemoveAll(x => x.FieldKey is "TaglineEnglish" or "TaglinePersian");
            var taglineValues = imdbTaglines.Split(new[] { '\r', '\n' },
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToArray();
            for (var index = 0; index < taglineValues.Length; index++)
            {
                var key = $"TaglineItem{index + 1:D3}";
                fields.Add(CreateField(key + "English", $"شعار {index + 1} — انگلیسی", false,
                    Candidate("IMDb", taglineValues[index], imdb?.ProviderItemId, "en")));
                fields.Add(CreateField(key + "Persian", $"شعار {index + 1} — ترجمه فارسی", false));
            }
        }

        // Core film attributes are also independently selectable across IMDb and both TMDB locales.
        AddCoreField(fields, "ReleaseDate", "تاریخ انتشار", Candidate("IMDb", imdb?.ReleaseDate, imdb?.ProviderItemId, "en"), Candidate("TMDB", tmdbEnglish?.ReleaseDate, tmdbEnglish?.ProviderItemId, "en"));
        AddCoreField(fields, "RuntimeMinutes", "مدت زمان (دقیقه)", Candidate("IMDb", imdb?.RuntimeMinutes?.ToString(System.Globalization.CultureInfo.InvariantCulture), imdb?.ProviderItemId), Candidate("TMDB", Read(tmdbEnglish, "runtime"), tmdbEnglish?.ProviderItemId));
        AddCoreField(fields, "OriginalLanguage", "زبان اصلی", Candidate("IMDb", imdb?.OriginalLanguage, imdb?.ProviderItemId, "en"), Candidate("TMDB", tmdbEnglish?.OriginalLanguage, tmdbEnglish?.ProviderItemId, "en"));
        AddCoreField(fields, "Genres", "ژانرها", Candidate("IMDb", imdb?.Genres, imdb?.ProviderItemId, "en"), Candidate("TMDB", tmdbEnglish?.Genres, tmdbEnglish?.ProviderItemId, "en"));
        AddCoreField(fields, "Certificate", "رده‌بندی سنی", Candidate("IMDb", imdb?.AgeRating, imdb?.ProviderItemId, "en"), Candidate("TMDB", Read(tmdbEnglish, "certification", "releaseCertification"), tmdbEnglish?.ProviderItemId, "en"));
        // Keep amount and currency atomic: selecting a provider selects both together.
        foreach (var kind in new[] { "Budget", "Revenue" })
            fields.Add(new MetadataImportFieldPreview
            {
                FieldKey = kind,
                DisplayName = kind == "Budget" ? "Budget / بودجه و واحد پول" : "Revenue / فروش جهانی و واحد پول",
                SelectedProvider = "IMDb", SelectedValue = FinancialText(imdb, kind),
                Candidates = new List<MetadataFieldCandidate>
                {
                    Candidate("IMDb", FinancialText(imdb, kind), imdb?.ProviderItemId, "en"),
                    Candidate("TMDB", FinancialText(tmdbEnglish, kind), tmdbEnglish?.ProviderItemId, "en")
                }
            });
        // Awards are numeric, independent counters. Never use generic flattened
        // text containing "award" as a value: it can contain genres and other data.
        var totalWins = AwardCount(imdb, "imdb.awards.totalWins");
        var totalNominations = AwardCount(imdb, "imdb.awards.totalNominations");
        var oscarWins = AwardCount(imdb, "imdb.awards.oscarWins");
        var oscarNominations = AwardCount(imdb, "imdb.awards.oscarNominations");
        var otherWins = totalWins.HasValue && oscarWins.HasValue && totalWins.Value >= oscarWins.Value
            ? totalWins.Value - oscarWins.Value : (int?)null;
        var otherNominations = totalNominations.HasValue && oscarNominations.HasValue
            && totalNominations.Value >= oscarNominations.Value
            ? totalNominations.Value - oscarNominations.Value : (int?)null;
        fields.Add(CreateField("TotalWins", "کل بردهای جوایز", false, Candidate("IMDb", AwardText(totalWins), imdb?.ProviderItemId)));
        fields.Add(CreateField("TotalNominations", "کل نامزدی‌های جوایز", false, Candidate("IMDb", AwardText(totalNominations), imdb?.ProviderItemId)));
        fields.Add(CreateField("OscarWins", "بردهای اسکار", false, Candidate("IMDb", AwardText(oscarWins), imdb?.ProviderItemId)));
        fields.Add(CreateField("OscarNominations", "نامزدی‌های اسکار", false, Candidate("IMDb", AwardText(oscarNominations), imdb?.ProviderItemId)));
        fields.Add(CreateField("OtherAwardWins", "بردهای سایر جوایز", false, Candidate("IMDb", AwardText(otherWins), imdb?.ProviderItemId)));
        fields.Add(CreateField("OtherAwardNominations", "نامزدی‌های سایر جوایز", false, Candidate("IMDb", AwardText(otherNominations), imdb?.ProviderItemId)));

        // Preserve the full legacy Scrapping.zip coverage in independently selectable rows.
        // IMDb's current Puppeteer provider retains complete __NEXT_DATA__ payloads and a flattened
        // index; these groups expose useful scraper domains without discarding the original payload.
        AddScrapedDomainFields(fields, imdb);

        var warnings = new List<string>();
        if (string.IsNullOrWhiteSpace(tmdbPersian?.Title))
            warnings.Add("عنوان فارسی از TMDB در دسترس نیست؛ برای تولید ترجمه باید متن انگلیسی به Ollama ارسال شود.");
        if (string.IsNullOrWhiteSpace(tmdbPersian?.Overview))
            warnings.Add("خلاصه فارسی از TMDB در دسترس نیست؛ ترجمه Ollama باید پیش از ذخیره تأیید شود.");
        if (imdb is null) warnings.Add("اطلاعات IMDb دریافت نشده است.");
        else
        {
            if (!imdb.Rating.HasValue) warnings.Add("IMDb: امتیاز در داده‌های __NEXT_DATA__ صفحه‌های دریافت‌شده پیدا نشد.");
            if (!imdb.RatingVoteCount.HasValue) warnings.Add("IMDb: تعداد رأی‌ها در داده‌های __NEXT_DATA__ پیدا نشد.");
            if (string.IsNullOrWhiteSpace(Read(imdb, "taglinesText", "tagline")))
                warnings.Add("IMDb: هیچ Taglineای از __NEXT_DATA__ صفحه taglines استخراج نشد.");
            if (Read(imdb, "imdb.page.taglines.status") != "loaded")
                warnings.Add("IMDb: صفحه taglines دریافت نشد؛ جزئیات خطا در RawFields موجود است.");
        }
        if (rottenTomatoes is null)
            warnings.Add("اطلاعات Rotten Tomatoes دریافت نشده است یا URL آن ارائه نشده است.");
        else
        {
            if (string.IsNullOrWhiteSpace(Read(rottenTomatoes, "criticScore", "tomatometerScore")))
                warnings.Add("Rotten Tomatoes: امتیاز منتقدان در صفحه پیدا نشد.");
            if (string.IsNullOrWhiteSpace(Read(rottenTomatoes, "audienceScore")))
                warnings.Add("Rotten Tomatoes: امتیاز مخاطبان در صفحه پیدا نشد.");
        }

        if (string.IsNullOrWhiteSpace(tmdbPersian?.PosterPath))
            warnings.Add("پوستر دارای برچسب فارسی (fa) در تصاویر TMDB پیدا نشد؛ می‌توانید در تب تصاویر آدرس پوستر فارسی را دستی وارد کنید.");
        if (!TmdbPersianTitle.IsDisplayable(tmdbPersian?.Title))
            warnings.Add("عنوان فارسی معتبر از TMDB دریافت نشد؛ عنوان انگلیسی جای آن قرار نمی‌گیرد. عنوان فارسی را دستی وارد کنید یا از ترجمهٔ فعال‌شده استفاده کنید.");
        var references = MetadataReferenceExtractor.Extract(imdb, tmdbEnglish);
        if (references.Any(x => !x.CanSelect))
            warnings.Add("شناسهٔ بعضی موجودیت‌ها از پاسخ دریافت‌شده استخراج نشده؛ این ردیف‌ها در تب مربوطه نمایش داده می‌شوند اما ذخیره نمی‌شوند.");
        return new MetadataImportPreview
        {
            Query = query,
            ImdbId = selectedCandidate.ImdbId ?? imdb?.ImdbId,
            TmdbId = selectedCandidate.TmdbId,
            Fields = fields,
            ReferenceDataVersion = 1,
            References = references,
            ImdbKeywordDiagnostics = imdb?.RawFields.Where(x =>
                x.Key is "imdb.page.main.nextData" or "imdb.page.keywords.nextData"
                    or "imdb.page.main.keywordLinks" or "imdb.page.keywords.keywordLinks"
                    or "imdb.page.keywords.error" or "imdb.page.keywords.status")
                .ToDictionary(x => x.Key, x => x.Value) ?? [],
            Warnings = warnings
        };
    }


    /// <summary>
    /// Adds Ollama-generated Persian candidates only when TMDB did not provide a Persian value.
    /// The preview remains in memory; this method never writes to the catalog database.
    /// </summary>
    public async Task TranslateMissingPersianFieldsAsync(
        MetadataImportPreview preview,
        MovieMetadata? tmdbEnglish,
        MovieMetadata? imdb,
        MovieManager.Modules.Settings.Models.AppSettings settings,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default,
        IReadOnlySet<string>? allowedFallbackFields = null)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var translator = new OllamaMetadataTranslationService();
        var mappings = new (string FieldKey, string? SourceText)[]
        {
            ("TitlePersian", tmdbEnglish?.Title ?? imdb?.Title),
            ("OverviewPersian", tmdbEnglish?.Overview ?? Read(imdb, "overview", "plot")),
            ("TaglinePersian", Read(tmdbEnglish, "tagline"))
        };

        foreach (var mapping in mappings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (allowedFallbackFields is not null && !allowedFallbackFields.Contains(mapping.FieldKey)) continue;
            var field = preview.Fields.FirstOrDefault(x => x.FieldKey == mapping.FieldKey);
            if (field is null || field.Candidates.Any(x =>
                    string.Equals(x.Provider, "TMDB", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(x.LanguageCode, "fa", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(x.Value)))
                continue;
            if (string.IsNullOrWhiteSpace(mapping.SourceText))
                continue;

            try
            {
                progress?.Report($"Generating Persian metadata: {field.DisplayName}…");
                var translated = await translator.TranslateToPersianAsync(
                    mapping.SourceText, mapping.FieldKey, settings, cancellationToken);
                if (mapping.FieldKey == "TitlePersian" && !TmdbPersianTitle.IsDisplayable(translated))
                {
                    preview.Warnings.Add("خروجی ترجمهٔ عنوان فارسی معتبر نبود؛ عنوان فارسی خالی باقی ماند.");
                    continue;
                }
                field.Candidates.Add(new MetadataFieldCandidate(
                    "Ollama", translated, settings.OllamaModel, "fa", IsMachineTranslated: true));
                if (string.IsNullOrWhiteSpace(field.SelectedValue))
                {
                    field.SelectedProvider = "Ollama";
                    field.SelectedValue = translated;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or
                                       TaskCanceledException or JsonException or InvalidDataException)
            {
                preview.Warnings.Add($"Persian translation for {mapping.FieldKey} was not generated: {ex.Message}");
            }
        }
    }

    public void ApplySelection(MetadataImportPreview preview, MetadataFieldSelectionRequest selection)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(selection);
        var field = preview.Fields.FirstOrDefault(x =>
            string.Equals(x.FieldKey, selection.FieldKey, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown metadata field '{selection.FieldKey}'.", nameof(selection));

        if (string.Equals(selection.Provider, "Manual", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(selection.ManualValue))
                throw new ArgumentException("A manual value is required when Manual is selected.", nameof(selection));
            field.SelectedProvider = "Manual";
            field.SelectedValue = selection.ManualValue.Trim();
            field.IsUserLocked = true;
            return;
        }

        var candidate = field.Candidates.FirstOrDefault(x =>
            string.Equals(x.Provider, selection.Provider, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(x.Value));
        if (candidate is null)
            throw new InvalidOperationException($"Provider '{selection.Provider}' has no value for '{selection.FieldKey}'.");

        field.SelectedProvider = candidate.Provider;
        field.SelectedValue = candidate.Value;
        field.IsUserLocked = false;
    }

    private static MetadataImportFieldPreview BuildStorylineField(MovieMetadata? imdb)
    {
        var options = new List<MetadataFieldCandidate>();
        var json = Read(imdb, "storylinesJson");
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var value in doc.RootElement.EnumerateArray())
                    {
                        if (value.ValueKind != System.Text.Json.JsonValueKind.String) continue;
                        var text = value.GetString();
                        if (!string.IsNullOrWhiteSpace(text) && !options.Any(x => string.Equals(x.Value, text, StringComparison.OrdinalIgnoreCase)))
                            options.Add(new MetadataFieldCandidate("IMDb", text, imdb?.ProviderItemId, "en"));
                    }
                }
            }
            catch (System.Text.Json.JsonException) { /* Invalid optional metadata should not crash preview. */ }
        }
        if (options.Count == 0)
        {
            var fallback = Read(imdb, "storyline");
            if (!string.IsNullOrWhiteSpace(fallback))
                options.Add(new MetadataFieldCandidate("IMDb", fallback, imdb?.ProviderItemId, "en"));
        }
        // Unlike titles, Storyline has multiple genuinely different IMDb summaries.
        // No selection is made implicitly: user chooses the exact text.
        return new MetadataImportFieldPreview
        {
            FieldKey = "StorylineEnglish",
            DisplayName = "Storyline — داستان اصلی IMDb (خلاصه دوم)",
            IsRequired = false,
            Candidates = options,
            SelectedProvider = options.Count > 0 ? "IMDb" : null,
            SelectedValue = options.Count > 0 ? options[0].Value : null
        };
    }

    private static MetadataImportFieldPreview CreateField(
        string key, string displayName, bool required, params MetadataFieldCandidate?[] candidates)
    {
        var available = candidates.Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Value))
            .Cast<MetadataFieldCandidate>().ToList();
        var selected = available.FirstOrDefault();
        return new MetadataImportFieldPreview
        {
            FieldKey = key,
            DisplayName = displayName,
            IsRequired = required,
            Candidates = candidates.Where(x => x is not null).Cast<MetadataFieldCandidate>().ToList(),
            SelectedProvider = selected?.Provider,
            SelectedValue = selected?.Value
        };
    }

    private static void AddCoreField(List<MetadataImportFieldPreview> fields, string key, string label, params MetadataFieldCandidate?[] candidates)
    {
        var available = candidates.Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Value)).Cast<MetadataFieldCandidate>().ToList();
        if (available.Count == 0 || fields.Any(x => x.FieldKey == key)) return;
        var selected = available[0];
        fields.Add(new MetadataImportFieldPreview { FieldKey = key, DisplayName = label, IsRequired = false,
            Candidates = available, SelectedProvider = selected.Provider, SelectedValue = selected.Value });
    }

    private static void AddScrapedDomainFields(List<MetadataImportFieldPreview> fields, MovieMetadata? imdb)
    {
        if (imdb is null) return;
        var domains = new (string Key, string Label, string[] Tokens)[]
        {
            ("Taglines", "IMDb — تمام شعارها", ["tagline"]),
            ("PlotSummaries", "IMDb — خلاصه‌ها و داستان‌ها", ["plotsummary", "plot"]),
            ("ReleaseDates", "IMDb — تاریخ‌های انتشار", ["releasedate", "release_date"]),
            ("Certificates", "IMDb — رده‌بندی سنی", ["certificate", "certification"]),
            ("BudgetAndGross", "IMDb — بودجه و فروش", ["budget", "gross", "cumulativeworldwide"]),
        };

        foreach (var domain in domains)
        {
            var values = imdb.RawFields
                .Where(pair => pair.Key.StartsWith("imdb.page.", StringComparison.OrdinalIgnoreCase)
                    && domain.Tokens.Any(token => pair.Key.Contains(token, StringComparison.OrdinalIgnoreCase))
                    && (pair.Key.EndsWith(".text", StringComparison.OrdinalIgnoreCase)
                        || pair.Key.EndsWith(".plainText", StringComparison.OrdinalIgnoreCase)
                        || pair.Key.EndsWith(".name", StringComparison.OrdinalIgnoreCase)
                        || pair.Key.EndsWith(".value", StringComparison.OrdinalIgnoreCase)
                        || pair.Key.EndsWith(".title", StringComparison.OrdinalIgnoreCase)
                        || pair.Key.EndsWith(".displayText", StringComparison.OrdinalIgnoreCase)))
                .Select(pair => pair.Value?.Trim())
                .Where(value => !string.IsNullOrWhiteSpace(value) && value!.Length <= 2000)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(80)
                .ToArray();
            if (values.Length == 0) continue;
            var fieldKey = "ImdbScraped" + domain.Key;
            if (fields.Any(x => x.FieldKey == fieldKey)) continue;
            var value = string.Join(Environment.NewLine, values!);
            fields.Add(new MetadataImportFieldPreview
            {
                FieldKey = fieldKey,
                DisplayName = domain.Label,
                IsRequired = false,
                Candidates = [new MetadataFieldCandidate("IMDb", value, imdb.ProviderItemId, "en")],
                SelectedProvider = "IMDb",
                SelectedValue = value
            });
        }
    }

    private static string? BuildImdbCoverage(MovieMetadata? imdb)
    {
        if (imdb is null) return null;
        var loaded = imdb.RawFields
            .Where(x => x.Key.StartsWith("imdb.page.", StringComparison.OrdinalIgnoreCase) &&
                        x.Key.EndsWith(".status", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(x.Value, "loaded", StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Key["imdb.page.".Length..^".status".Length])
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var failed = imdb.RawFields
            .Where(x => x.Key.StartsWith("imdb.page.", StringComparison.OrdinalIgnoreCase) &&
                        x.Key.EndsWith(".status", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(x.Value, "failed", StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Key["imdb.page.".Length..^".status".Length])
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return $"Loaded ({loaded.Length}): {string.Join(", ", loaded)}" +
               (failed.Length > 0 ? $" | Failed ({failed.Length}): {string.Join(", ", failed)}" : "");
    }

    private static MetadataFieldCandidate? Candidate(
        string provider, string? value, string? providerItemId = null,
        string? languageCode = null, bool machineTranslated = false) =>
        new(provider, value, providerItemId, languageCode, machineTranslated);

    private static int? AwardCount(MovieMetadata? metadata, string key) =>
        int.TryParse(Read(metadata, key), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var result) && result >= 0 ? result : null;

    private static string? AwardText(int? count) =>
        count?.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string? FinancialText(MovieMetadata? metadata, string kind)
    {
        var normalized = Read(metadata, kind == "Budget" ? "budgetWithCurrency" : "revenueWithCurrency");
        if (MovieBudgetValue.Parse(normalized) is not null) return normalized;
        // Older cached IMDb responses retain complete NextData even without the normalized key.
        if (metadata?.Provider == "IMDb")
            foreach (var item in metadata.RawFields.Where(x => x.Key.EndsWith(".nextData", StringComparison.Ordinal)))
            {
                try
                {
                    using var json = JsonDocument.Parse(item.Value ?? "{}");
                    var budget = MovieBudgetValue.FromImdb(json.RootElement, metadata.ImdbId ?? metadata.ProviderItemId, worldwideGross: kind == "Revenue");
                    if (budget is not null) return budget.Display;
                }
                catch (JsonException) { }
            }
        return null;
    }

    private static string? Read(MovieMetadata? metadata, params string[] keys)
    {
        if (metadata is null) return null;
        foreach (var key in keys)
            if (metadata.RawFields.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
                return value;
        return null;
    }
}
