using System.IO;
using System.Windows;
using Microsoft.Win32;
using MovieManager.Modules.Series.Models;
using MovieManager.Modules.Series.Services;

namespace MovieManager.Modules.Series.Views;

public partial class EpisodeFileScannerWindow : Window
{
    private readonly SeriesFileScannerService _service = new();
    private IReadOnlyList<ScannedEpisodeFile> _rows = [];

    public EpisodeFileScannerWindow()
    {
        InitializeComponent();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Select TV series folder", Multiselect = false };
        if (dialog.ShowDialog(this) == true) FolderBox.Text = dialog.FolderName;
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (!Directory.Exists(FolderBox.Text))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select an existing folder first.", "Episode scanner",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            SetBusy(true, "Scanning episode files...");
            var progress = new Progress<string>(x => StatusText.Text = x);
            _rows = await _service.ScanAsync(FolderBox.Text, progress);
            FilesGrid.ItemsSource = _rows;
            var matched = _rows.Count(x => x.MatchedEpisodeId.HasValue && !x.IsAlreadyImported);
            var imported = _rows.Count(x => x.IsAlreadyImported);
            var missing = _rows.Count(x => !x.MatchedEpisodeId.HasValue && !x.IsAlreadyImported);
            SummaryText.Text = $"{_rows.Count} files · {matched} episode matches · {missing} need review · {imported} already imported";
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Audio/subtitle streams and sidecar subtitles are detected when FFprobe is available.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Episode scanner", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scan failed.");
        }
        finally { SetBusy(false); }
    }

    private async void ImportSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = FilesGrid.SelectedItems.Cast<ScannedEpisodeFile>().ToList();
        await ImportAsync(selected);
    }

    private async void ImportAll_Click(object sender, RoutedEventArgs e) =>
        await ImportAsync(_rows.Where(x => x.MatchedEpisodeId.HasValue && !x.IsAlreadyImported).ToList());

    private async Task ImportAsync(IReadOnlyList<ScannedEpisodeFile> selected)
    {
        var matched = selected.Where(x => x.MatchedEpisodeId.HasValue && !x.IsAlreadyImported).ToList();
        if (matched.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("No new files matched to known episodes.", "Episode scanner",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MovieManager.Localization.LocalizedMessageBox.Show($"Register {matched.Count} episode file(s)? Original files will not be moved or changed.",
            "Confirm import", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        try
        {
            SetBusy(true, "Registering episode files...");
            var added = await _service.ImportAsync(matched);
            StatusText.Text = $"{added} episode file(s) registered.";
            MovieManager.Localization.LocalizedMessageBox.Show($"{added} episode file(s) registered.", "Episode scanner",
                MessageBoxButton.OK, MessageBoxImage.Information);
            await ScanAgainAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Episode import", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { SetBusy(false); }
    }

    private async Task ScanAgainAsync()
    {
        _rows = await _service.ScanAsync(FolderBox.Text);
        FilesGrid.ItemsSource = _rows;
        var matched = _rows.Count(x => x.MatchedEpisodeId.HasValue && !x.IsAlreadyImported);
        SummaryText.Text = $"{_rows.Count} files · {matched} ready to import · {_rows.Count(x => x.IsAlreadyImported)} already imported";
    }

    private void SetBusy(bool busy, string? message = null)
    {
        FolderBox.IsEnabled = !busy;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Progress.IsIndeterminate = busy;
        if (message is not null) StatusText.Text = message;
    }
}
