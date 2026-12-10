using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Series.Models;
using MovieManager.Modules.Media.Views;
using MovieManager.Modules.Series.Services;

using MovieManager.Modules.Settings.Services;
namespace MovieManager.Modules.Series.Views;

public partial class SeriesCatalogView : UserControl
{
    private readonly SeriesCatalogService _service = new();
    private bool _loadingSelection;
    private bool _updatingStatus;

    public SeriesCatalogView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            await ApplyDesignPresentationAsync();
            await RefreshSeriesAsync();
        };
    }

    private async Task ApplyDesignPresentationAsync()
    {
        try
        {
            var settings = await new SettingsService().LoadAsync();
            var style = settings.DesignStyle ?? "CinemaPremium";
            var compact = style is "ProfessionalStudio" or "MonochromePro" or "CyberpunkNeon";
            var rowHeight = compact ? 30.0 : style == "AppleMinimal" ? 46.0 : 38.0;
            foreach (var grid in new[] { SeriesGrid, SeasonsGrid, EpisodesGrid })
            {
                grid.RowHeight = rowHeight;
                grid.FontSize = compact ? 11 : 12;
                grid.GridLinesVisibility = style is "ProfessionalStudio" or "MonochromePro"
                    ? DataGridGridLinesVisibility.Horizontal : DataGridGridLinesVisibility.None;
                grid.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderColor");
            }
            if (style == "ModernStreaming")
            {
                SeriesGrid.RowHeight = 54;
                SeriesGrid.FontSize = 13;
            }
        }
        catch
        {
            // Keep default series table styling if settings cannot be loaded.
        }
    }

    private async Task RefreshSeriesAsync(int? selectId = null)
    {
        try
        {
            var rows = await _service.GetSeriesAsync();
            SeriesGrid.ItemsSource = rows;
            var selected = selectId.HasValue ? rows.FirstOrDefault(x => x.Id == selectId.Value) : null;
            SeriesGrid.SelectedItem = selected;
            if (selected is null)
            {
                SeasonsGrid.ItemsSource = null;
                EpisodesGrid.ItemsSource = null;
                SelectedSeriesText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Select a series");
            }
            StatusText.Text = $"{rows.Count} series in your library.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "TV Series", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void LibraryHealth_Click(object sender, RoutedEventArgs e)
    {
        var window = new SeriesLibraryHealthWindow { Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }

    private void EpisodeScanner_Click(object sender, RoutedEventArgs e)
    {
        var window = new EpisodeFileScannerWindow { Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Enter a series title first.", "TMDB search",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            SetBusy(true, "Searching TMDB...");
            var results = await _service.SearchAsync(SearchBox.Text);
            if (results.Count == 0)
            {
                StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("No TV series found.");
                return;
            }

            var selected = ShowSearchResults(results);
            if (selected is null) return;
            SetBusy(true, $"Importing {selected.Name} and syncing seasons...");
            var id = await _service.ImportOrRefreshAsync(selected.TmdbId);
            await RefreshSeriesAsync(id);
            StatusText.Text = $"Imported / updated: {selected.Name}";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "TV series search/import", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Search or import failed.");
        }
        finally { SetBusy(false); }
    }

    private static SeriesSearchResult? ShowSearchResults(IReadOnlyList<SeriesSearchResult> results)
    {
        var window = new Window
        {
            Title = "Select a TV series from TMDB",
            Width = 760,
            Height = 520,
            MinWidth = 600,
            MinHeight = 400,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        window.SetResourceReference(Control.BackgroundProperty, "AppBackground");
        window.SetResourceReference(Control.ForegroundProperty, "TextPrimary");

        var grid = new Grid { Margin = new Thickness(14) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var hint = new TextBlock
        {
            Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Choose the correct series, then click Import selected."),
            Margin = new Thickness(0, 0, 0, 10),
            Foreground = System.Windows.Media.Brushes.DimGray
        };
        Grid.SetRow(hint, 0);
        grid.Children.Add(hint);

        var list = new DataGrid
        {
            ItemsSource = results,
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            Margin = new Thickness(0, 0, 0, 12)
        };
        list.Columns.Add(new DataGridTextColumn { Header = "Title", Binding = new System.Windows.Data.Binding(nameof(SeriesSearchResult.Name)), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        list.Columns.Add(new DataGridTextColumn { Header = "Original title", Binding = new System.Windows.Data.Binding(nameof(SeriesSearchResult.OriginalName)), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        list.Columns.Add(new DataGridTextColumn { Header = "First aired", Binding = new System.Windows.Data.Binding(nameof(SeriesSearchResult.FirstAirDate)), Width = 110 });
        list.Columns.Add(new DataGridTextColumn { Header = "TMDB rating", Binding = new System.Windows.Data.Binding(nameof(SeriesSearchResult.Rating)), Width = 90 });
        list.SelectedIndex = 0;
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem is SeriesSearchResult) window.DialogResult = true; };
        Grid.SetRow(list, 1);
        grid.Children.Add(list);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var import = new Button { Content = MovieManager.Localization.LocalizationService.Current.TranslateText("Import selected"), MinWidth = 125, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "Cancel", MinWidth = 85, Padding = new Thickness(12, 7, 12, 7), IsCancel = true };
        import.Click += (_, _) => { if (list.SelectedItem is SeriesSearchResult) window.DialogResult = true; };
        buttons.Children.Add(import);
        buttons.Children.Add(cancel);
        Grid.SetRow(buttons, 2);
        grid.Children.Add(buttons);
        window.Content = grid;

        // The owner is assigned by the caller's active desktop window.
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(x => x.IsActive);
        if (owner is not null) window.Owner = owner;
        return window.ShowDialog() == true ? list.SelectedItem as SeriesSearchResult : null;
    }

    private async void Series_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSelection || SeriesGrid.SelectedItem is not SeriesRow row) return;
        _loadingSelection = true;
        try
        {
            SelectedSeriesText.Text = $"{row.Title} ({row.ReleaseYear?.ToString() ?? "—"})";
            _updatingStatus = true;
            StatusBox.SelectedItem = StatusBox.Items.Cast<ComboBoxItem>()
                .FirstOrDefault(x => string.Equals(x.Tag?.ToString(), row.WatchStatus, StringComparison.OrdinalIgnoreCase))
                ?? StatusBox.Items[0];
            _updatingStatus = false;
            var seasons = await _service.GetSeasonsAsync(row.Id);
            SeasonsGrid.ItemsSource = seasons;
            EpisodesGrid.ItemsSource = null;
            if (seasons.Count > 0) SeasonsGrid.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Series details", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _loadingSelection = false; }
    }

    private async void Season_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SeasonsGrid.SelectedItem is not SeasonRow season) return;
        try
        {
            EpisodesGrid.ItemsSource = await _service.GetEpisodesAsync(season.Id);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Episodes", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Episode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EpisodesGrid.SelectedItem is not EpisodeRow episode) return;
        var airDate = episode.AirDate?.ToString("yyyy-MM-dd") ?? "—";
        StatusText.Text = $"S{(SeasonsGrid.SelectedItem as SeasonRow)?.SeasonNumber ?? 0:00} · " +
                          $"E{episode.EpisodeNumber:00} · {airDate} · " +
                          $"{(episode.IsWatched ? "Watched" : "Not watched")}";
    }

    private async void Status_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingStatus || SeriesGrid.SelectedItem is not SeriesRow row ||
            StatusBox.SelectedItem is not ComboBoxItem item) return;
        var status = item.Tag?.ToString() ?? "PlanToWatch";
        try
        {
            await _service.SetSeriesStatusAsync(row.Id, status);
            await RefreshSeriesAsync(row.Id);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Series status", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void PlayEpisode_Click(object sender, RoutedEventArgs e)
    {
        if (EpisodesGrid.SelectedItem is not EpisodeRow episode)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select an episode first.", "Series playback",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var window = new PlaybackWindow(episode.Id, true)
        {
            Owner = Window.GetWindow(this)
        };
        window.Closed += (_, _) =>
        {
            if (SeasonsGrid.SelectedItem is SeasonRow season)
                _ = ReloadEpisodesAsync(season.Id);
        };
        window.Show();
    }

    private async Task ReloadEpisodesAsync(int seasonId)
    {
        try { EpisodesGrid.ItemsSource = await _service.GetEpisodesAsync(seasonId); }
        catch (Exception ex) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not refresh episode status: ") + ex.Message; }
    }

    private void EpisodeMediaManager_Click(object sender, RoutedEventArgs e)
    {
        if (EpisodesGrid.SelectedItem is not EpisodeRow episode)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select an episode first.", "Episode media manager",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var window = new EpisodeMediaManagerWindow(episode.Id, episode.Name)
        {
            Owner = Window.GetWindow(this)
        };
        window.ShowDialog();
    }

    private async void MarkWatched_Click(object sender, RoutedEventArgs e) => await SetEpisodeWatchedAsync(true);
    private async void MarkUnwatched_Click(object sender, RoutedEventArgs e) => await SetEpisodeWatchedAsync(false);

    private async Task SetEpisodeWatchedAsync(bool watched)
    {
        if (EpisodesGrid.SelectedItem is not EpisodeRow episode)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select an episode first.", "Episode tracking",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            await _service.SetEpisodeWatchedAsync(episode.Id, watched);
            if (SeasonsGrid.SelectedItem is SeasonRow season)
                EpisodesGrid.ItemsSource = await _service.GetEpisodesAsync(season.Id);
            StatusText.Text = watched ? "Episode marked as watched." : "Episode marked as unwatched.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Episode tracking", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        var selectedId = (SeriesGrid.SelectedItem as SeriesRow)?.Id;
        await RefreshSeriesAsync(selectedId);
    }

    private void SetBusy(bool busy, string? message = null)
    {
        SearchBox.IsEnabled = !busy;
        foreach (var button in FindVisualChildren<Button>(this)) button.IsEnabled = !busy;
        if (message is not null) StatusText.Text = message;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) yield return typed;
            foreach (var descendant in FindVisualChildren<T>(child)) yield return descendant;
        }
    }
}
