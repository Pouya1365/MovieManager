using System.IO;
using System.Windows;
using Microsoft.Win32;
using MovieManager.Modules.Movies.Models;
using MovieManager.Modules.Movies.Services;

namespace MovieManager.Modules.Movies.Views;

public partial class MovieLibraryHealthWindow : Window
{
    private readonly MovieLibraryHealthService _service = new();
    private IReadOnlyList<MovieLibraryHealthRow> _allRows = [];
    private bool _problemsOnly;

    public MovieLibraryHealthWindow()
    {
        InitializeComponent();
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SetBusy(true, "Checking file existence and calculating SHA-256 hashes...");
            var progress = new Progress<string>(x => StatusText.Text = x);
            var report = await _service.ScanAsync(progress);
            _allRows = report.Rows;
            UpdateSummary(report);
            ApplyFilter();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Movie library health scan completed.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Movie library health", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scan failed.");
        }
        finally { SetBusy(false); }
    }

    private void UpdateSummary(MovieLibraryHealthReport report)
    {
        TotalCountText.Text = report.Rows.Count.ToString("N0");
        HealthyCountText.Text = report.HealthyCount.ToString("N0");
        ProblemCountText.Text = $"{report.MissingCount:N0} / {report.DuplicateCount:N0}";
        DiskUsageText.Text = FormatBytes(report.TotalBytes);
        SummaryText.Text = $"{report.Rows.Count} files · {report.MissingCount} missing · {report.DuplicateCount} duplicate records";
    }

    private void ShowAll_Click(object sender, RoutedEventArgs e)
    {
        _problemsOnly = false;
        ApplyFilter();
    }

    private void ShowProblems_Click(object sender, RoutedEventArgs e)
    {
        _problemsOnly = true;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var rows = _problemsOnly
            ? _allRows.Where(x => x.Status is "Missing" or "Duplicate" or "Unavailable")
            : _allRows;
        HealthGrid.ItemsSource = rows.ToList();
    }

    private async void Relink_Click(object sender, RoutedEventArgs e)
    {
        if (HealthGrid.SelectedItem is not MovieLibraryHealthRow row)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie file record first.", "Relink file",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Select the replacement movie file",
            Filter = "Video files|*.mkv;*.mp4;*.m4v;*.avi;*.mov;*.wmv;*.webm;*.mpg;*.mpeg;*.ts;*.m2ts|All files|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;

        if (MovieManager.Localization.LocalizedMessageBox.Show(
            $"Relink this movie record to:\n{dialog.FileName}\n\nThe source file will not be moved or changed.",
            "Confirm relink", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        try
        {
            await _service.RelinkAsync(row.MovieFileId, dialog.FileName);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("File path updated. Run Scan & verify to refresh its health status.");
            await ScanAgainAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Relink file", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void RemoveMissing_Click(object sender, RoutedEventArgs e)
    {
        if (HealthGrid.SelectedItem is not MovieLibraryHealthRow row)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie file record first.", "Remove missing record",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (row.Status != "Missing")
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Only records marked Missing can be removed here. Duplicate files are not deleted.",
                "Remove missing record", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (MovieManager.Localization.LocalizedMessageBox.Show(
            "Remove only this database reference? No media file will be deleted.",
            "Confirm removal", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            await _service.RemoveMissingRecordAsync(row.MovieFileId);
            await ScanAgainAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Remove missing record", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task ScanAgainAsync()
    {
        SetBusy(true, "Refreshing movie library health...");
        try
        {
            var report = await _service.ScanAsync();
            _allRows = report.Rows;
            UpdateSummary(report);
            ApplyFilter();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Movie library health refreshed.");
        }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool busy, string? message = null)
    {
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (message is not null) StatusText.Text = message;
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:0.##} {units[unit]}";
    }
}
