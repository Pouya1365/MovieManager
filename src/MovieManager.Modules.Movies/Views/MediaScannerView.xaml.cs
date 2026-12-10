using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MovieManager.Modules.Movies.Models;
using MovieManager.Modules.Movies.Services;

namespace MovieManager.Modules.Movies.Views;

public partial class MediaScannerView : UserControl
{
    private readonly MediaScannerService _service = new();
    private IReadOnlyList<ScannedMediaFile> _scannedFiles = [];
    public MediaScannerView()
    {
        InitializeComponent();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select a folder containing movie files",
            Multiselect = false
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            FolderBox.Text = dialog.FolderName;
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (!Directory.Exists(FolderBox.Text))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select an existing folder first.", "Media Scanner",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            ScanProgress.Visibility = Visibility.Visible;
            ScanProgress.IsIndeterminate = true;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scanning files...");
            var progress = new Progress<string>(message => StatusText.Text = message);
            _scannedFiles = await _service.ScanFolderAsync(FolderBox.Text, progress);
            FilesGrid.ItemsSource = _scannedFiles;
            var newCount = _scannedFiles.Count(x => !x.IsAlreadyImported);
            var importedCount = _scannedFiles.Count - newCount;
            var matchedCount = _scannedFiles.Count(x => !x.IsAlreadyImported && x.MatchedMovieId.HasValue);
            var duplicateCount = _scannedFiles.Count(x => !string.IsNullOrWhiteSpace(x.DuplicateWarning));
            SummaryText.Text = $"{_scannedFiles.Count} found · {newCount} new · {matchedCount} matched · {duplicateCount} possible duplicates · {importedCount} registered";
            StatusText.Text = _scannedFiles.Count == 0
                ? "No supported video files were found."
                : "Review each suggested match. Low-confidence or unmatched files are not imported automatically.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Media Scanner", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scan failed.");
        }
        finally
        {
            ScanProgress.IsIndeterminate = false;
            ScanProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _scannedFiles = [];
        FilesGrid.ItemsSource = null;
        SummaryText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Choose a folder and scan to find video files.");
        StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("");
    }

    private async void ImportSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = FilesGrid.SelectedItems.Cast<ScannedMediaFile>().ToList();
        await ImportAsync(selected);
    }


    private async void ImportUnmatched_Click(object sender, RoutedEventArgs e)
    {
        var selected = FilesGrid.SelectedItems.Count > 0
            ? FilesGrid.SelectedItems.Cast<ScannedMediaFile>().ToList()
            : _scannedFiles.Where(x => !x.IsAlreadyImported && !x.MatchedMovieId.HasValue).ToList();

        var eligible = selected.Where(x => !x.IsAlreadyImported && !x.MatchedMovieId.HasValue &&
            !string.IsNullOrWhiteSpace(x.ParsedTitle)).ToList();
        if (eligible.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("No unmatched files with a recognizable title are available.",
                "Smart Importer", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var answer = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Create local movie entries for {eligible.Count} unmatched file(s)?\n\n" +
            "Titles and years will be parsed from filenames. Metadata such as synopsis, cast, ratings and posters " +
            "will remain empty until you run metadata matching. Existing files will not be moved or changed.",
            "Confirm smart import", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            var added = await _service.ImportAsNewMoviesAsync(eligible);
            StatusText.Text = $"{added} unmatched file(s) added as new local movie entries.";
            MovieManager.Localization.LocalizedMessageBox.Show($"{added} movie file(s) imported. Review metadata for the new entries.",
                "Smart Importer", MessageBoxButton.OK, MessageBoxImage.Information);
            if (FolderBox.Text.Length > 0 && Directory.Exists(FolderBox.Text))
                await RefreshScanAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Smart Importer", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ImportAll_Click(object sender, RoutedEventArgs e) =>
        await ImportAsync(_scannedFiles.Where(x => !x.IsAlreadyImported).ToList());

    private async Task ImportAsync(IReadOnlyList<ScannedMediaFile> files)
    {
        if (files.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("There are no new files to import.", "Media Scanner",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var matched = files.Where(x => x.MatchedMovieId.HasValue).ToList();
        if (matched.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("No movie matches are selected. Choose a suggested movie in the table first.",
                "Media Scanner", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var unmatchedCount = files.Count - matched.Count;
        var confirm = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Import {matched.Count} file(s) linked to their selected movie matches?\n" +
            (unmatchedCount > 0 ? $"{unmatchedCount} file(s) without a match will be skipped." : ""),
            "Confirm media import", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            var added = await _service.ImportMatchedFilesAsync(matched);
            StatusText.Text = $"{added} file(s) linked to matched movies.";
            MovieManager.Localization.LocalizedMessageBox.Show($"{added} file(s) added to their matched movies.",
                "Media Scanner", MessageBoxButton.OK, MessageBoxImage.Information);
            if (FolderBox.Text.Length > 0 && Directory.Exists(FolderBox.Text))
                await RefreshScanAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Media Scanner", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task RefreshScanAsync()
    {
        _scannedFiles = await _service.ScanFolderAsync(FolderBox.Text);
        FilesGrid.ItemsSource = _scannedFiles;
        var newCount = _scannedFiles.Count(x => !x.IsAlreadyImported);
        var matchedCount = _scannedFiles.Count(x => !x.IsAlreadyImported && x.MatchedMovieId.HasValue);
        var duplicateCount = _scannedFiles.Count(x => !string.IsNullOrWhiteSpace(x.DuplicateWarning));
        SummaryText.Text = $"{_scannedFiles.Count} found · {newCount} new · {matchedCount} matched · {duplicateCount} possible duplicates · {_scannedFiles.Count - newCount} registered";
    }
}
