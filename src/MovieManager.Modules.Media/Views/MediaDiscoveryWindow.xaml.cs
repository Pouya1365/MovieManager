using System.Windows.Controls;
using System.Windows;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class MediaDiscoveryWindow : Window
{
    private readonly MediaDiscoveryService _service = new();
    private IReadOnlyList<MediaDiscoveryRow> _rows = [];
    private bool _busy;

    public MediaDiscoveryWindow()
    {
        InitializeComponent();
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scanning enabled library roots and probing media files...");
            var progress = new Progress<string>(message => StatusText.Text = message);
            var report = await _service.DiscoverAsync((await new MovieManager.Modules.Settings.Services.SettingsService().LoadAsync()).FfprobeExecutablePath, progress);
            _rows = report.Rows;
            DiscoveryGrid.ItemsSource = _rows;
            ScannedText.Text = report.FilesScanned.ToString();
            MoviesText.Text = report.MatchedMovies.ToString();
            EpisodesText.Text = report.MatchedEpisodes.ToString();
            UnmatchedText.Text = report.Unmatched.ToString();
            StatusText.Text = $"Scan complete. {report.FilesScanned} file(s) analyzed. Review matches before importing.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Library discovery failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Library Discovery", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; _busy = false; }
    }

    private void SelectConfident_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _rows)
            row.IsSelected = row.MatchScore >= 85 && (row.MovieId.HasValue || row.EpisodeId.HasValue);
        DiscoveryGrid.Items.Refresh();
        StatusText.Text = $"{_rows.Count(x => x.IsSelected)} high-confidence match(es) selected.";
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        DiscoveryGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Cell, true);
        DiscoveryGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true);
        var selected = _rows.Where(x => x.IsSelected &&
            (x.MovieId.HasValue || x.EpisodeId.HasValue)).ToList();
        if (selected.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select at least one matched file. Unmatched files cannot be imported yet.",
                "Library Discovery", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MovieManager.Localization.LocalizedMessageBox.Show($"Import {selected.Count} selected file(s) into the matching movies/episodes?",
            "Confirm library import", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            IsEnabled = false;
            var result = await _service.ImportSelectedAsync(selected);
            StatusText.Text = $"Imported {result.Imported}; skipped {result.Skipped}.";
            MovieManager.Localization.LocalizedMessageBox.Show($"Imported: {result.Imported}\nSkipped: {result.Skipped}",
                "Library Discovery", MessageBoxButton.OK, MessageBoxImage.Information);
            await ScanAfterImportAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Library import", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; }
    }

    private async Task ScanAfterImportAsync()
    {
        var report = await _service.DiscoverAsync((await new MovieManager.Modules.Settings.Services.SettingsService().LoadAsync()).FfprobeExecutablePath);
        _rows = report.Rows;
        DiscoveryGrid.ItemsSource = _rows;
        ScannedText.Text = report.FilesScanned.ToString();
        MoviesText.Text = report.MatchedMovies.ToString();
        EpisodesText.Text = report.MatchedEpisodes.ToString();
        UnmatchedText.Text = report.Unmatched.ToString();
        StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Imported files are now registered and excluded from the next discovery scan.");
    }
}
