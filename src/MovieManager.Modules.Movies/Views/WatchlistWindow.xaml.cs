using System.Windows;
using System.Windows.Controls;
using MovieManager.Modules.Movies.Models;
using MovieManager.Modules.Movies.Services;

namespace MovieManager.Modules.Movies.Views;

public partial class WatchlistWindow : Window
{
    private readonly int _profileId;
    private readonly MovieRecommendationService _service = new();
    private readonly List<WatchlistEntry> _allItems = [];
    private bool _loading;

    public WatchlistWindow(int profileId)
    {
        InitializeComponent();
        _profileId = profileId;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            _loading = true;
            _allItems.Clear();
            _allItems.AddRange(await _service.GetWatchlistAsync(_profileId));
            ApplyFilters();
            if (WatchlistGrid.Items.Count > 0)
            {
                WatchlistGrid.SelectedIndex = 0;
                UpdatePrioritySelection();
            }
        }
        catch (Exception ex)
        {
            SummaryText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not load watchlist.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Watchlist", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _loading = false; }
    }

    private void ApplyFilters()
    {
        var query = SearchBox.Text?.Trim();
        var type = (TypeFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        var priority = (PriorityFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        var filtered = _allItems.Where(item =>
            (string.IsNullOrWhiteSpace(type) || type == "All" || item.CatalogType == type) &&
            (priority == "All" || item.Priority.ToString() == priority) &&
            (string.IsNullOrWhiteSpace(query) ||
             item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             item.Year?.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) == true))
            .OrderByDescending(x => x.Priority)
            .ThenByDescending(x => x.AddedOrUpdatedUtc)
            .ToList();

        WatchlistGrid.ItemsSource = filtered;
        var movies = _allItems.Count(x => x.CatalogType == "Movie");
        var episodes = _allItems.Count(x => x.CatalogType == "Episode");
        SummaryText.Text = $"{filtered.Count} of {_allItems.Count} items · {movies} movies · {episodes} episodes · ordered by priority";
    }

    private void Filters_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && IsLoaded) ApplyFilters();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading && IsLoaded) ApplyFilters();
    }

    private void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        TypeFilter.SelectedIndex = 0;
        PriorityFilter.SelectedIndex = 0;
        ApplyFilters();
    }

    private void Watchlist_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || WatchlistGrid.SelectedItem is not WatchlistEntry) return;
        UpdatePrioritySelection();
    }

    private void UpdatePrioritySelection()
    {
        if (WatchlistGrid.SelectedItem is not WatchlistEntry item) return;
        var match = PriorityBox.Items.Cast<ComboBoxItem>().FirstOrDefault(x =>
            int.TryParse(x.Tag?.ToString(), out var value) && value == item.Priority);
        PriorityBox.SelectedItem = match ?? PriorityBox.Items[0];
    }

    private async void SavePriority_Click(object sender, RoutedEventArgs e)
    {
        if (WatchlistGrid.SelectedItem is not WatchlistEntry item) return;
        var priority = int.TryParse((PriorityBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var value)
            ? value : 0;
        try
        {
            await _service.SetWatchlistPriorityAsync(_profileId, item.CatalogType, item.CatalogItemId, priority);
            await LoadAsync();
        }
        catch (Exception ex) { MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Watchlist", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (WatchlistGrid.SelectedItem is not WatchlistEntry item) return;
        if (MovieManager.Localization.LocalizedMessageBox.Show($"Remove '{item.Title}' from this watchlist?", "Remove watchlist item",
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            await _service.RemoveFromWatchlistAsync(_profileId, item.CatalogType, item.CatalogItemId);
            await LoadAsync();
        }
        catch (Exception ex) { MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Watchlist", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
