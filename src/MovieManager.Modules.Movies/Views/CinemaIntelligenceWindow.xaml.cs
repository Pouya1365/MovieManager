using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MovieManager.Modules.Movies.Models;
using MovieManager.Modules.Movies.Services;
using MovieManager.Localization;

namespace MovieManager.Modules.Movies.Views;

public partial class CinemaIntelligenceWindow : Window
{
    private readonly CinemaIntelligenceService _service = new();
    private IReadOnlyList<CinemaMovieOption> _movies = [];
    private bool _loading;

    public CinemaIntelligenceWindow()
    {
        InitializeComponent();
        MovieManager.Localization.LocalizationRuntime.Localize(this);
        Loaded += (_, _) => MovieManager.Localization.LocalizationRuntime.Localize(this);
        MovieManager.Localization.LocalizedChoiceLabels.Attach(RelationshipTypeBox);
        Loaded += async (_, _) =>
        {
            SelectCurrentSynopsisLanguage();
            await LoadMoviesAsync();
        };
    }

    private string CurrentLanguage => LocalizationService.Current.Language;
    private bool IsPersian => CurrentLanguage.Equals("fa", StringComparison.OrdinalIgnoreCase);

    private static string LanguageLabel(string? code) => code switch
    {
        "fa" => "فارسی", "en" => "English", "de" => "Deutsch",
        "es" => "Español", "fr" => "Français", "ar" => "العربية", _ => code ?? "English"
    };

    private void SelectCurrentSynopsisLanguage()
    {
        var code = CurrentLanguage;
        foreach (var item in SynopsisLanguageBox.Items.OfType<ComboBoxItem>())
            if (string.Equals(item.Tag?.ToString(), code, StringComparison.OrdinalIgnoreCase))
            {
                SynopsisLanguageBox.SelectedItem = item;
                break;
            }
    }

    private async Task LoadMoviesAsync()
    {
        try
        {
            _loading = true;
            _movies = await _service.GetMoviesAsync();
            MovieBox.ItemsSource = _movies;
            TargetMovieBox.ItemsSource = _movies;
            MovieBox.SelectedIndex = _movies.Count > 0 ? 0 : -1;
            StatusText.Text = $"{_movies.Count} فیلم در کتابخانه موجود است.";
        }
        catch (Exception ex) { ShowError(ex); }
        finally { _loading = false; }
        if (MovieBox.SelectedItem is CinemaMovieOption selected) await LoadSelectedAsync(selected.Id);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadMoviesAsync();

    private async void Movie_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || MovieBox.SelectedItem is not CinemaMovieOption movie) return;
        await LoadSelectedAsync(movie.Id);
    }

    private async Task LoadSelectedAsync(int movieId)
    {
        try
        {
            var dna = await _service.GetDnaAsync(movieId, CurrentLanguage);
            RenderDna(dna);
            UniverseGrid.ItemsSource = await _service.GetUniverseLinksAsync(movieId);
            SynopsisHistoryGrid.ItemsSource = await _service.GetSynopsisHistoryAsync(movieId);
            SimilarityGrid.ItemsSource = await _service.GetSimilarMoviesAsync(movieId);
            SynopsisText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Select a saved synopsis draft or generate a new spoiler-free draft.");
            TargetMovieBox.SelectedItem = null;
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e)
    {
        if (MovieBox.SelectedItem is not CinemaMovieOption movie) return;
        AnalyzeButton.IsEnabled = false;
        try
        {
            var selectedLanguage = CurrentLanguage;
            DnaStatus.Text = IsPersian
                ? $"در حال تولید تحلیل به زبان {LanguageLabel(selectedLanguage)} با Ollama…"
                : $"Generating Cinema DNA in {LanguageLabel(selectedLanguage)} with Ollama…";
            var dna = await _service.AnalyzeAndSaveDnaAsync(movie.Id, selectedLanguage);
            RenderDna(dna);
            DnaStatus.Text = IsPersian
                ? $"تحلیل فارسی با {dna.Model} ذخیره شد · {dna.GeneratedUtc.ToLocalTime():g}"
                : $"Analysis saved in {LanguageLabel(selectedLanguage)} with {dna.Model} · {dna.GeneratedUtc.ToLocalTime():g}";
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Cinema DNA generated and saved locally.");
        }
        catch (Exception ex)
        {
            DnaStatus.Text = (IsPersian ? "تحلیل ذخیره نشد: " : "Analysis was not saved: ") + ex.Message;
            ShowError(ex);
        }
        finally { AnalyzeButton.IsEnabled = true; }
    }

    private async void GenerateSynopsis_Click(object sender, RoutedEventArgs e)
    {
        if (MovieBox.SelectedItem is not CinemaMovieOption movie) return;
        try
        {
            SynopsisText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Generating a source-grounded synopsis with Ollama…");
            var language = (SynopsisLanguageBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "fa";
            var draft = await _service.GenerateSynopsisAsync(movie.Id, language);
            SynopsisText.Text = draft.Synopsis;
            SynopsisHistoryGrid.ItemsSource = await _service.GetSynopsisHistoryAsync(movie.Id);
            SynopsisHistoryGrid.SelectedItem = draft;
            StatusText.Text = $"پیش‌نویس خلاصه با مدل {draft.Model} تولید شد؛ پس از بررسی، در صورت تأیید آن را ثبت کن.";
        }
        catch (Exception ex) { SynopsisText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Synopsis generation failed."); ShowError(ex); }
    }

    private async void ApproveSynopsis_Click(object sender, RoutedEventArgs e)
    {
        if (SynopsisHistoryGrid.SelectedItem is not MovieManager.Core.Entities.GeneratedMovieSynopsis draft)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a synopsis draft first.", "AI Synopsis", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            await _service.ApproveSynopsisAsync(draft.Id);
            if (MovieBox.SelectedItem is CinemaMovieOption movie)
                SynopsisHistoryGrid.ItemsSource = await _service.GetSynopsisHistoryAsync(movie.Id);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Synopsis draft approved. Provider overview fields remain unchanged.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void SynopsisHistory_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (SynopsisHistoryGrid.SelectedItem is MovieManager.Core.Entities.GeneratedMovieSynopsis draft)
            SynopsisText.Text = draft.Synopsis;
    }

    private async void AddRelationship_Click(object sender, RoutedEventArgs e)
    {
        if (MovieBox.SelectedItem is not CinemaMovieOption source || TargetMovieBox.SelectedItem is not CinemaMovieOption target)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("ابتدا فیلم فعلی و فیلم مرتبط را انتخاب کن.", "Movie Universe", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var type = MovieManager.Localization.LocalizedChoiceLabels.SelectedCode(RelationshipTypeBox, "Related");
        try
        {
            await _service.AddRelationshipAsync(source.Id, target.Id, type, RelationshipNotesBox.Text);
            UniverseGrid.ItemsSource = await _service.GetUniverseLinksAsync(source.Id);
            RelationshipNotesBox.Clear();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("ارتباط تأییدشده ذخیره شد.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void RenderDna(MovieManager.Core.Entities.CinemaDnaProfile? dna)
    {
        ToneText.Text = dna?.Tone ?? "—";
        NarrativeText.Text = dna?.NarrativeStyle ?? "—";
        VisualText.Text = dna?.VisualStyle ?? "—";
        PacingText.Text = dna?.Pacing ?? "—";
        EmotionText.Text = dna?.EmotionalProfile ?? "—";
        EndingText.Text = dna?.EndingType ?? "—";
        ThemesText.Text = FormatArray(dna?.ThemesJson);
        TagsText.Text = FormatArray(dna?.SimilarityTagsJson);
        var language = LanguageLabel(CurrentLanguage);
        if (dna is null)
        {
            ModelText.Text = IsPersian
                ? $"هنوز تحلیل به زبان {language} برای این فیلم ذخیره نشده است. تحلیل‌های قبلی به زبان‌های دیگر حذف نشده‌اند."
                : $"No analysis saved in {language} for this movie. Other-language results are preserved.";
            DnaStatus.Text = IsPersian
                ? $"برای تولید تحلیل به زبان {language}، دکمه «تحلیل با Ollama» را بزن."
                : $"Select Analyze with Ollama to generate a result in {language}.";
        }
        else
        {
            ModelText.Text = IsPersian
                ? $"زبان: {language} · مدل: {dna.Model} · تاریخ: {dna.GeneratedUtc.ToLocalTime():g} · {dna.SpoilerPolicy}"
                : $"Language: {language} · Model: {dna.Model} · Generated: {dna.GeneratedUtc.ToLocalTime():g} · {dna.SpoilerPolicy}";
            DnaStatus.Text = IsPersian
                ? $"تحلیل ذخیره‌شده به زبان {language} نمایش داده می‌شود."
                : $"Showing the saved analysis in {language}.";
        }
    }

    private static string FormatArray(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return "—";
        try { return string.Join(" · ", JsonSerializer.Deserialize<string[]>(json) ?? []); }
        catch (JsonException) { return "—"; }
    }

    private void ShowError(Exception ex) => MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Cinema Intelligence", MessageBoxButton.OK, MessageBoxImage.Error);
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
