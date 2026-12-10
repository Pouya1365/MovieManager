using System.Net.Http;
using System.Diagnostics;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using MovieManager.Modules.Metadata.Models;
using MovieManager.Modules.Metadata.Providers;
using MovieManager.Modules.Metadata.Services;
using MovieManager.Modules.Settings.Services;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Metadata.Views;

public partial class MetadataView : UserControl
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private MetadataSyncService? _service;
    private readonly ExternalRatingHistoryService _ratingHistoryService = new();
    private IReadOnlyList<MovieSearchCandidate> _results = [];
    private MetadataProviderSearchReport? _providerReport;
    private CancellationTokenSource? _previewCancellation;
    private readonly Stopwatch _previewStopwatch = new();
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private static string Tr(string key) => MovieManager.Localization.LocalizationService.Current.TranslateText(key);

    private void BeginPreviewLoading()
    {
        _previewCancellation = new CancellationTokenSource();
        _previewStopwatch.Restart();
        PreviewElapsedText.Text = $"{Tr("Elapsed:")} 00:00";
        PreviewStageText.Text = Tr("Connecting to providers…");
        PreviewProgressBar.IsIndeterminate = true;
        PreviewLongWaitText.Visibility = Visibility.Collapsed;
        CancelPreviewButton.IsEnabled = true;
        PreviewLoadingOverlay.Visibility = Visibility.Visible;
        // The progress overlay starts collapsed. Localize it after opening so
        // labels (especially the Cancel button) follow the active UI language.
        MovieManager.Localization.LocalizationRuntime.Localize(PreviewLoadingOverlay);
        CancelPreviewButton.Content = Tr("Cancel preview");
        ImportButton.IsEnabled = false;
        SearchButton.IsEnabled = false;
        OpenDraftsButton.IsEnabled = false;
        ResultsGrid.IsEnabled = false;
        _previewTimer.Start();
    }

    private void EndPreviewLoading()
    {
        _previewTimer.Stop();
        _previewStopwatch.Stop();
        PreviewLoadingOverlay.Visibility = Visibility.Collapsed;
        SearchButton.IsEnabled = true;
        OpenDraftsButton.IsEnabled = true;
        ResultsGrid.IsEnabled = true;
        ImportButton.IsEnabled = ResultsGrid.SelectedItem is MovieSearchCandidate;
        _previewCancellation?.Dispose();
        _previewCancellation = null;
    }

    private void ReportPreviewProgress(MetadataPreviewProgress progress)
    {
        if (_previewCancellation?.IsCancellationRequested != false) return;
        var stage = Tr(progress.Stage);
        if (progress.Total > 0)
            stage += $"  ({progress.Current}/{progress.Total})";
        if (!string.IsNullOrWhiteSpace(progress.Detail))
            stage += $" · {progress.Detail}";
        PreviewStageText.Text = stage;
        StatusText.Text = stage;
    }

    private void CancelPreview_Click(object sender, RoutedEventArgs e)
    {
        if (_previewCancellation is null) return;
        _previewCancellation.Cancel();
        CancelPreviewButton.IsEnabled = false;
        PreviewStageText.Text = Tr("Cancelling preview…");
        StatusText.Text = Tr("Cancelling preview…");
    }
    private MetadataSyncService CreateMetadataService(string apiKey)
    {
        return new MetadataSyncService(
            new TmdbMovieProvider(_http, new TmdbOptions
            {
                ApiKey = apiKey,
                Language = "fa-IR"
            }),
            new TmdbMovieProvider(_http, new TmdbOptions
            {
                ApiKey = apiKey,
                Language = "en-US"
            }),
            new ImdbPageScraper(),
            new RottenTomatoesPageScraper(_http),
            _http);
    }
    public MetadataView()
    {
        InitializeComponent();
        _previewTimer.Tick += (_, _) =>
        {
            var elapsed = _previewStopwatch.Elapsed;
            PreviewElapsedText.Text = $"{Tr("Elapsed:")} {elapsed.ToString(@"hh\:mm\:ss")}";
            PreviewLongWaitText.Visibility = elapsed >= TimeSpan.FromSeconds(35)
                ? Visibility.Visible : Visibility.Collapsed;
        };
        Unloaded += (_, _) => _previewCancellation?.Cancel();
        //_service = new MetadataSyncService(
        //    new TmdbMovieProvider(_http, new TmdbOptions
        //    {
        //        ApiKey = Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY"),
        //        Language = "fa-IR"
        //    }),
        //    new TmdbMovieProvider(_http, new TmdbOptions
        //    {
        //        ApiKey = Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY"),
        //        Language = "en-US"
        //    }),
        //    new ImdbPageScraper(),
        //    new RottenTomatoesPageScraper(_http),
        //    _http);
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Enter a movie title first.", "Metadata Engine",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        int? year = null;
        if (!string.IsNullOrWhiteSpace(YearBox.Text))
        {
            if (!int.TryParse(YearBox.Text, out var parsed) || parsed is < 1888 or > 2200)
            {
                MovieManager.Localization.LocalizedMessageBox.Show("Enter a valid release year.", "Metadata Engine",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            year = parsed;
        }

        try
        {
            var settings = await new SettingsService().LoadAsync();

            var apiKey = !string.IsNullOrWhiteSpace(settings.TmdbApiKey)
                ? settings.TmdbApiKey.Trim()
                : Environment.GetEnvironmentVariable(
                    "MOVIEMANAGER_TMDB_API_KEY")?.Trim();

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                throw new InvalidOperationException(
                    "TMDB API Key is missing. Please enter it in Settings > Providers.");
            }

            _service = CreateMetadataService(apiKey);
            SearchButton.IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Searching TMDB and checking optional provider pages…");
            _providerReport = await _service.SearchAllSourcesAsync(
                SearchBox.Text.Trim(), year, ImdbIdBox.Text, RottenTomatoesUrlBox.Text);
            _results = _providerReport.Results;
            ResultsGrid.ItemsSource = _results;
            var highConfidence = _results.Count(x => x.MatchConfidence >= 80);
            ProviderStatusText.Text =
                $"{_providerReport.TmdbStatus}\nIMDb: {_providerReport.ImdbStatus}\nRotten Tomatoes: {_providerReport.RottenTomatoesStatus}";
            StatusText.Text = $"{_results.Count} TMDB result(s) · {highConfidence} high-confidence match(es).";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Search failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Metadata Engine", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { SearchButton.IsEnabled = true; }
    }

    private void Results_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not MovieSearchCandidate item)
        {
            ImportButton.IsEnabled = false;
            return;
        }

        SelectedTitle.Text = item.Title;
        SelectedOriginalTitle.Text = item.OriginalTitle ?? "";
        SelectedOverview.Text = item.Overview ?? "No overview available.";
        SelectedInfo.Text = $"Release: {item.ReleaseDate ?? "—"}\n" +
                            $"TMDB ID: {item.TmdbId}\n" +
                            $"Original language: {item.OriginalLanguage ?? "—"}\n" +
                            $"TMDB score: {item.Rating?.ToString("0.0") ?? "—"}\n" +
                            $"Match confidence: {item.MatchConfidence}%\n" +
                            $"Match reason: {item.MatchReason}\n" +
                            $"Search index: {item.MatchedLanguage}\n" +
                            $"IMDb enrichment: {_providerReport?.ImdbMetadata?.Title ?? "Not checked / unavailable"}\n" +
                            $"IMDb rating: {_providerReport?.ImdbMetadata?.Rating?.ToString("0.0") ?? "—"}\n" +
                            $"Rotten Tomatoes page: {_providerReport?.RottenTomatoesMetadata?.Title ?? "Not checked / unavailable"}\n" +
                            $"RT structured rating: {_providerReport?.RottenTomatoesMetadata?.Rating?.ToString("0.0") ?? "—"}";
        ImportButton.IsEnabled = true;
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not MovieSearchCandidate selected || _previewCancellation is not null) return;

        BeginPreviewLoading();
        try
        {
            // Yield once so the progress overlay is drawn before the first request.
            await Task.Yield();
            var cancellationToken = _previewCancellation!.Token;
            var progress = new Progress<MetadataPreviewProgress>(ReportPreviewProgress);
            StatusText.Text = Tr("Fetching provider details for preview. Nothing will be saved yet…");
            var service = _service ?? throw new InvalidOperationException(
                "Please search for a movie before opening the preview.");

            var settings = await new SettingsService().LoadAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var apiKey = !string.IsNullOrWhiteSpace(settings.TmdbApiKey)
                ? settings.TmdbApiKey.Trim()
                : Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY")?.Trim();
            var preview = await service.BuildImportPreviewAsync(
                selected, ImdbIdBox.Text, RottenTomatoesUrlBox.Text,
                ct: cancellationToken, settings: settings, progress: progress,
                detailedPersonEnrichment: FullPersonDetailsBox.IsChecked == true,
                previouslyFetchedImdb: _providerReport?.ImdbMetadata,
                previouslyFetchedRottenTomatoes: _providerReport?.RottenTomatoesMetadata);
            cancellationToken.ThrowIfCancellationRequested();

            if (preview.TmdbId is > 0)
            {
                try
                {
                    ReportPreviewProgress(new MetadataPreviewProgress("Fetching official TMDB collection…"));
                    preview.Collection = await new MovieCollectionMetadataPreviewService()
                        .FetchForMovieAsync(preview.TmdbId.Value, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception collectionError) when (collectionError is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or TaskCanceledException)
                {
                    preview.Warnings.Add("TMDB collection: " + collectionError.Message);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            ReportPreviewProgress(new MetadataPreviewProgress("Opening review window…"));
            EndPreviewLoading();
            await ReviewAndCommitPreviewAsync(preview, apiKey);
        }
        catch (OperationCanceledException) when (_previewCancellation?.IsCancellationRequested == true)
        {
            StatusText.Text = Tr("Preview cancelled. Nothing was saved.");
        }
        catch (Exception ex)
        {
            StatusText.Text = Tr("Preview failed.") + " " + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Metadata Preview", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (_previewCancellation is not null) EndPreviewLoading();
        }
    }

    private async void OpenDrafts_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new MetadataDraftPickerWindow { Owner = Window.GetWindow(this) };
            if (picker.ShowDialog() != true || picker.SelectedDraft is null) return;

            OpenDraftsButton.IsEnabled = false;
            StatusText.Text = "در حال بازکردن پیش‌نویس ذخیره‌شده…";
            var preview = await MetadataImportDraftStore.LoadAsync(picker.SelectedDraft);

            // A saved draft is completely local: opening it does not require a new provider search.
            // TMDB is optional here and is used only for an explicit person-photo refresh.
            var settings = await new SettingsService().LoadAsync();
            var apiKey = !string.IsNullOrWhiteSpace(settings.TmdbApiKey)
                ? settings.TmdbApiKey.Trim()
                : Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY")?.Trim();
            SearchBox.Text = preview.Query;
            ImdbIdBox.Text = preview.ImdbId ?? "";
            await ReviewAndCommitPreviewAsync(preview, apiKey);
        }
        catch (Exception ex)
        {
            StatusText.Text = "بازکردن یا ثبت پیش‌نویس ناموفق بود.";
            MovieManager.Localization.LocalizedMessageBox.Show(
                "پیش‌نویس یا عملیات ذخیره قابل تکمیل نیست: " + ex.Message,
                "Metadata Draft", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { OpenDraftsButton.IsEnabled = true; }
    }

    private async Task ReviewAndCommitPreviewAsync(MetadataImportPreview preview, string? apiKey)
    {
        var persianProvider = string.IsNullOrWhiteSpace(apiKey) ? null
            : new TmdbMovieProvider(_http, new TmdbOptions { ApiKey = apiKey, Language = "fa-IR" });
        var window = new MetadataImportPreviewWindow(preview, persianProvider)
        {
            Owner = Window.GetWindow(this)
        };
        if (window.ShowDialog() != true)
        {
            StatusText.Text = "پیش‌نمایش بسته شد. چیزی به دیتابیس فیلم‌ها اضافه نشد؛ پیش‌نویس حفظ شده است.";
            return;
        }

        StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText(
            "Saving approved metadata in a database transaction…");
        // Never discard the draft until the database transaction successfully commits.
        await using var db = DatabaseBootstrapper.CreateContext();
        var commitService = new MetadataImportCommitService(db);
        var savedMovie = await commitService.CommitMovieAsync(preview);
        try { MetadataImportDraftStore.Delete(preview.SessionId); }
        catch (System.IO.IOException) { /* Keep the committed movie; a stale draft may be removed manually. */ }
        catch (UnauthorizedAccessException) { /* Same: do not report a successful commit as a failure. */ }
        StatusText.Text = $"فیلم «{savedMovie.TitleOriginal}» با شناسه {savedMovie.Id} در کتابخانه ثبت شد؛ در حال بررسی تحلیل Cinema DNA…";
        await MoviePostSaveActions.RunAnalysisAsync(savedMovie.Id, onlyIfMissing: true);
        StatusText.Text = $"فیلم «{savedMovie.TitleOriginal}» با شناسه {savedMovie.Id} در کتابخانه ثبت شد.";
        MovieManager.Localization.LocalizedMessageBox.Show(
            $"فیلم با موفقیت در کتابخانه ذخیره شد.\n\n" +
            $"عنوان: {savedMovie.TitleOriginal}\n" +
            $"شناسه داخلی: {savedMovie.Id}\n" +
            "منابع و انتخاب‌های تأییدشده نیز ثبت شدند.",
            "ثبت نهایی فیلم", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OpenQualityCenter_Click(object sender, RoutedEventArgs e)
    {
        var window = new MetadataQualityWindow { Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }

    private static string FormatRating(double? value, double scale) =>
        value.HasValue ? $"{value.Value:0.##}/{scale:0}" : "Not available";

    private void YearBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RottenTomatoesUrlBox.Text = $@"https://www.rottentomatoes.com/m/{SearchBox.Text.ToLower().Replace(" ", "_")}_{YearBox.Text}";
    }
}
