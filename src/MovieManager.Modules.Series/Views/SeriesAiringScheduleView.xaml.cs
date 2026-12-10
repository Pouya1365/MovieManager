using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MovieManager.Modules.Series.Models;
using MovieManager.Modules.Series.Services;

namespace MovieManager.Modules.Series.Views;

public partial class SeriesAiringScheduleView : UserControl
{
    private readonly SeriesCatalogService _service = new();
    private readonly TvMazeScheduleService _tvMazeService = new();
    private IReadOnlyList<SeriesAiringRow> _allRows = [];
    private bool _loading;

    public SeriesAiringScheduleView()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Loading upcoming episodes...");
            var range = SelectedRange();
            _allRows = await _service.GetUpcomingAiringsAsync(range, IncludeWatchedBox.IsChecked == true);
            ApplyFilter();
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not load airing schedule.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Series airing schedule", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _loading = false; }
    }

    private async void RefreshView_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private async void RefreshFromTmdb_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MovieManager.Localization.LocalizedMessageBox.Show(
            "Refresh bilingual series metadata, artwork references and the season/episode catalog from TMDB? TVmaze-matched airing times will be preserved.",
            "Refresh series metadata from TMDB", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            SetBusy(true);
            var progress = new Progress<string>(message => StatusText.Text = message);
            var count = await _service.RefreshAllSeriesAiringDataAsync(progress);
            await LoadAsync();
            StatusText.Text = $"Updated metadata for {count} series. Upcoming episodes: {AiringsGrid.Items.Count}.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "TMDB metadata refresh", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("TMDB metadata refresh did not complete.");
        }
        finally { SetBusy(false); }
    }


    private async void RefreshFromTvMaze_Click(object sender, RoutedEventArgs e)
    {
        var country = TvMazeScheduleService.GetAutomaticCountryCode();
        var confirm = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Refresh episode dates, exact airing times and TV/streaming channel data from TVmaze?\n\nAutomatic country: {country}\nTMDB titles, Persian/English descriptions and artwork will remain unchanged.",
            "Refresh schedule from TVmaze", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            SetBusy(true);
            var progress = new Progress<string>(message => StatusText.Text = message);
            var count = await _tvMazeService.RefreshLibraryAsync(progress);
            await LoadAsync();
            StatusText.Text = $"TVmaze updated {count} series · country {country} · TMDB artwork and bilingual metadata preserved.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "TVmaze refresh", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("TVmaze refresh did not complete.");
        }
        finally { SetBusy(false); }
    }

    private async void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _loading) return;
        await LoadAsync();
    }

    private void ApplyFilter()
    {
        var query = SearchBox.Text?.Trim();
        var rows = string.IsNullOrWhiteSpace(query)
            ? _allRows
            : _allRows.Where(x => x.SeriesTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                  x.OriginalTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                  x.EpisodeTitle.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        AiringsGrid.ItemsSource = rows;
        StatusText.Text = rows.Count == 0
            ? "No upcoming episodes found for this range. Import your series or refresh the schedule from TVmaze."
            : $"{rows.Count} upcoming episode(s) · exact times converted to your local timezone when TVmaze provides an airing timestamp.";
    }

    private int SelectedRange()
    {
        if (RangeBox.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out var days))
            return days;
        return 30;
    }

    private void TvMazeAttribution_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }

    private void SetBusy(bool busy)
    {
        RefreshFromTmdbButtonState(busy);
        RefreshFromTvMazeButton.IsEnabled = !busy;
        Mouse.OverrideCursor = busy ? System.Windows.Input.Cursors.Wait : null;
    }

    private void RefreshFromTmdbButtonState(bool busy)
    {
        RefreshFromTmdbButton.IsEnabled = !busy;
    }
}
