using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MovieManager.Modules.Movies.Models;
using MovieManager.Modules.Movies.Services;

namespace MovieManager.Modules.Movies.Views;

public partial class AdvancedSearchView : UserControl
{
    private readonly AdvancedSearchService _service = new();
    private SearchState _state = new();
    private bool _loadingState;
    private bool _applyingSaved;

    public AdvancedSearchView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            MovieManager.Localization.LocalizationRuntime.Localize(this);
            await LoadStateAsync();
        };
    }

    private async Task LoadStateAsync()
    {
        try
        {
            _loadingState = true;
            _state = await _service.LoadStateAsync();
            SavedSearchBox.ItemsSource = _state.Saved;
            HistoryBox.ItemsSource = _state.History;
        }
        catch (Exception ex) { ShowError(ex); }
        finally { _loadingState = false; }
    }

    private AdvancedSearchCriteria ReadCriteria() => new()
    {
        Query = QueryBox.Text.Trim(),
        CatalogType = Selected(TypeBox, "All"),
        Person = PersonBox.Text.Trim(),
        CreditType = Selected(CreditBox, "Any"),
        Genre = GenreBox.Text.Trim(),
        Country = CountryBox.Text.Trim(),
        YearFrom = ParseInt(YearFromBox.Text),
        YearTo = ParseInt(YearToBox.Text),
        ImdbMinimum = ParseDouble(ImdbBox.Text),
        TmdbMinimum = ParseDouble(TmdbBox.Text),
        RottenTomatoesMinimum = ParseDouble(RtBox.Text),
        Resolution = Selected(ResolutionBox, "Any"),
        AudioLanguage = Selected(AudioBox, "Any"),
        SubtitleLanguage = Selected(SubtitleBox, "Any"),
        WatchStatus = Selected(WatchStatusBox, "Any")
    };

    private static string Selected(ComboBox box, string fallback)
    {
        if (box.SelectedItem is not ComboBoxItem item) return fallback;
        // Tag stores the stable domain value; Content is the localized UI caption.
        return item.Tag?.ToString() ?? item.Content?.ToString() ?? fallback;
    }

    private static int? ParseInt(string text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static double? ParseDouble(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private async void Search_Click(object sender, RoutedEventArgs e) => await RunSearchAsync();

    private async void Query_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) await RunSearchAsync();
    }

    private async Task RunSearchAsync()
    {
        try
        {
            var criteria = ReadCriteria();
            if (criteria.YearFrom.HasValue && criteria.YearTo.HasValue && criteria.YearFrom > criteria.YearTo)
                throw new InvalidOperationException("Year from cannot be greater than year to.");
            if (criteria.ImdbMinimum is < 0 or > 10 || criteria.TmdbMinimum is < 0 or > 10 ||
                criteria.RottenTomatoesMinimum is < 0 or > 100)
                throw new InvalidOperationException("IMDb/TMDB ratings must be 0–10 and Rotten Tomatoes must be 0–100.");

            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Searching local library...");
            var results = await _service.SearchAsync(criteria);
            ResultsGrid.ItemsSource = results;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText($"{results.Count:N0} result(s) found in your local library.");

            var term = criteria.Query;
            if (!string.IsNullOrWhiteSpace(term))
            {
                _state.History.RemoveAll(x => string.Equals(x, term, StringComparison.OrdinalIgnoreCase));
                _state.History.Insert(0, term);
                _state.History = _state.History.Take(20).ToList();
                _loadingState = true;
                HistoryBox.ItemsSource = null;
                HistoryBox.ItemsSource = _state.History;
                _loadingState = false;
            }
            await _service.SaveStateAsync(_state);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void SaveSearch_Click(object sender, RoutedEventArgs e)
    {
        var criteria = ReadCriteria();
        if (string.IsNullOrWhiteSpace(criteria.Query) && string.IsNullOrWhiteSpace(criteria.Genre) &&
            string.IsNullOrWhiteSpace(criteria.Person) && !criteria.YearFrom.HasValue && !criteria.YearTo.HasValue)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Enter a search term or at least one filter before saving.",
                "Save search", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var name = !string.IsNullOrWhiteSpace(criteria.Query)
            ? criteria.Query
            : !string.IsNullOrWhiteSpace(criteria.Genre) ? $"Genre: {criteria.Genre}"
            : !string.IsNullOrWhiteSpace(criteria.Person) ? $"Person: {criteria.Person}"
            : $"Search {DateTime.Now:g}";
        var existing = _state.Saved.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing is null) _state.Saved.Add(new SavedSearch { Name = name, Criteria = criteria });
        else existing.Criteria = criteria;
        try
        {
            await _service.SaveStateAsync(_state);
            _loadingState = true;
            SavedSearchBox.ItemsSource = null;
            SavedSearchBox.ItemsSource = _state.Saved;
            SavedSearchBox.SelectedItem = _state.Saved.FirstOrDefault(x => x.Name == name);
            _loadingState = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Search saved.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void SavedSearch_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingState || _applyingSaved || SavedSearchBox.SelectedItem is not SavedSearch saved) return;
        _applyingSaved = true;
        try
        {
            ApplyCriteria(saved.Criteria);
            await RunSearchAsync();
        }
        finally { _applyingSaved = false; }
    }

    private async void DeleteSaved_Click(object sender, RoutedEventArgs e)
    {
        if (SavedSearchBox.SelectedItem is not SavedSearch saved) return;
        _state.Saved.Remove(saved);
        try
        {
            await _service.SaveStateAsync(_state);
            _loadingState = true;
            SavedSearchBox.ItemsSource = null;
            SavedSearchBox.ItemsSource = _state.Saved;
            _loadingState = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Saved search deleted.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void History_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingState || HistoryBox.SelectedItem is not string term) return;
        QueryBox.Text = term;
        await RunSearchAsync();
    }

    private async void Similar_Click(object sender, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not AdvancedSearchResult selected ||
            !string.Equals(selected.CatalogType, "Movie", StringComparison.OrdinalIgnoreCase))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie result first.", "Find similar", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var genre = selected.Genres.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        ClearFilters();
        GenreBox.Text = genre ?? "";
        TypeBox.SelectedIndex = 1;
        await RunSearchAsync();
    }

    private void ClearFilters()
    {
        QueryBox.Clear(); PersonBox.Clear(); GenreBox.Clear(); CountryBox.Clear();
        YearFromBox.Clear(); YearToBox.Clear(); ImdbBox.Clear(); TmdbBox.Clear(); RtBox.Clear();
        CreditBox.SelectedIndex = 0; ResolutionBox.SelectedIndex = 0; AudioBox.SelectedIndex = 0;
        SubtitleBox.SelectedIndex = 0; WatchStatusBox.SelectedIndex = 0;
    }

    private void ApplyCriteria(AdvancedSearchCriteria c)
    {
        QueryBox.Text = c.Query;
        TypeBox.SelectedIndex = c.CatalogType switch { "Movies" => 1, "Series" => 2, _ => 0 };
        PersonBox.Text = c.Person; GenreBox.Text = c.Genre; CountryBox.Text = c.Country;
        CreditBox.SelectedIndex = c.CreditType switch { "Actor" => 1, "Director" => 2, _ => 0 };
        YearFromBox.Text = c.YearFrom?.ToString(CultureInfo.InvariantCulture) ?? "";
        YearToBox.Text = c.YearTo?.ToString(CultureInfo.InvariantCulture) ?? "";
        ImdbBox.Text = c.ImdbMinimum?.ToString(CultureInfo.InvariantCulture) ?? "";
        TmdbBox.Text = c.TmdbMinimum?.ToString(CultureInfo.InvariantCulture) ?? "";
        RtBox.Text = c.RottenTomatoesMinimum?.ToString(CultureInfo.InvariantCulture) ?? "";
        ResolutionBox.SelectedIndex = c.Resolution switch { "720p" => 1, "1080p" => 2, "4K" => 3, _ => 0 };
        AudioBox.SelectedIndex = c.AudioLanguage switch { "Persian" => 1, "English" => 2, _ => 0 };
        SubtitleBox.SelectedIndex = c.SubtitleLanguage switch { "Persian" => 1, "English" => 2, _ => 0 };
        WatchStatusBox.SelectedIndex = c.WatchStatus switch
        { "Watched" => 1, "PlanToWatch" => 2, "Watching" => 3, "Dropped" => 4, _ => 0 };
    }

    private void Results_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not AdvancedSearchResult selected) return;
        if (selected.CatalogType == "Movie")
        {
            var details = new MovieDetailsWindow(selected.Id) { Owner = Window.GetWindow(this) };
            details.ShowDialog();
        }
        else
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Series results are searchable here. Open the TV Series workspace to manage series details.",
                "Series result", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void ShowError(Exception ex)
    {
        StatusText.Text = ex.Message;
        MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Advanced Search", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
