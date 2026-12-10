using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class MediaLibraryIntelligenceWindow : Window
{
    private readonly MediaLibraryIntelligenceService _service = new();
    private readonly DeepMediaIntegrityService _deepIntegrity = new();
    private IReadOnlyList<MediaLibraryIntelligenceRow> _auditRows = [];
    private IReadOnlyList<MediaLibraryIntelligenceRow> _duplicateRows = [];
    private bool _busy;

    public MediaLibraryIntelligenceWindow()
    {
        InitializeComponent();
    }

    private async void Audit_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        SetBusy(true);
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Starting read-only library audit...");
            var progress = new Progress<string>(message => StatusText.Text = message);
            var report = await _service.AuditAsync(progress);
            _auditRows = report.Rows;
            _duplicateRows = [];
            HealthScoreText.Text = $"{report.HealthScore}/100";
            HealthLabelText.Text = report.HealthLabel;
            AnalyzedText.Text = $"{report.AnalyzedFileCount:N0}";
            MediaCountText.Text = $"{report.MediaFileCount:N0} registered media files";
            HealthyText.Text = $"{report.HealthyAssetCount:N0}";
            MissingText.Text = $"Missing: {report.MissingAssetCount:N0}";
            ProblemText.Text = $"{report.ChangedAssetCount + report.UnavailableAssetCount:N0}";
            InvalidText.Text = $"Invalid media: {report.InvalidMediaCount:N0}";
            StorageText.Text = FormatBytes(report.TotalIndexedBytes);
            ExportButton.IsEnabled = true;
            ApplyFilter();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Audit complete. No catalog records or media files were modified.");
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Library audit failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Media Library Intelligence",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _busy = false;
            SetBusy(false);
        }
    }

    private async void Duplicates_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var answer = MessageBox.Show(
            MovieManager.Localization.LocalizationService.Current.TranslateText("Find byte-identical duplicate video files using SHA-256?") + "\n\n" +
            MovieManager.Localization.LocalizationService.Current.TranslateText("Every registered video file is read from beginning to end. This can take a long time for large libraries or network storage. The scan does not delete, move or modify files."),
            MovieManager.Localization.LocalizationService.Current.TranslateText("Confirm exact duplicate scan"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        _busy = true;
        SetBusy(true);
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Computing SHA-256 hashes...");
            var progress = new Progress<string>(message => StatusText.Text = message);
            var report = await _service.FindExactDuplicatesAsync(progress);
            _duplicateRows = report.Rows;
            ApplyFilter();
            ExportButton.IsEnabled = _auditRows.Count + _duplicateRows.Count > 0;
            StatusText.Text = report.GroupCount == 0
                ? "No byte-identical duplicates found. Similar encodes are not treated as exact duplicates."
                : $"Found {report.GroupCount:N0} exact duplicate group(s), {report.DuplicateFileCount:N0} entries. " +
                  $"Potential reclaimable space: {FormatBytes(report.ReclaimableBytes)}. Nothing was deleted.";
            if (report.GroupCount > 0)
                MovieManager.Localization.LocalizedMessageBox.Show(
                    $"Exact duplicate groups: {report.GroupCount:N0}\n" +
                    $"Duplicate file entries: {report.DuplicateFileCount:N0}\n" +
                    $"Potential reclaimable space: {FormatBytes(report.ReclaimableBytes)}\n\n" +
                    "Review the paths before manually removing any copy.",
                    "Exact duplicate analysis", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Exact duplicate analysis failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Exact duplicate analysis",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _busy = false;
            SetBusy(false);
        }
    }

    private void LibraryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        DeepCheckButton.IsEnabled = !_busy &&
            LibraryGrid.SelectedItem is MediaLibraryIntelligenceRow row &&
            (row.Category.Equals("Movie", StringComparison.OrdinalIgnoreCase) ||
             row.Category.Equals("Episode", StringComparison.OrdinalIgnoreCase)) &&
            File.Exists(row.FilePath);
    }

    private async void DeepCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || LibraryGrid.SelectedItem is not MediaLibraryIntelligenceRow row ||
            !(row.Category.Equals("Movie", StringComparison.OrdinalIgnoreCase) ||
              row.Category.Equals("Episode", StringComparison.OrdinalIgnoreCase)) ||
            !File.Exists(row.FilePath))
            return;

        var answer = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Decode the selected media from beginning to end?\\n\\n{row.FilePath}\\n\\n" +
            "This may take several minutes and reads the complete file. It does not modify the media.",
            "Confirm deep media check", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        _busy = true;
        SetBusy(true);
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("FFmpeg is decoding the selected file...");
            var result = await _deepIntegrity.CheckAsync(row.FilePath, TimeSpan.FromMinutes(10));
            row.Status = result.Status;
            row.Details += " · Deep decode: " + result.Details;
            LibraryGrid.Items.Refresh();
            StatusText.Text = $"Deep check finished: {result.Status}. {result.Details}";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Deep media check failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Deep media check", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _busy = false;
            SetBusy(false);
            DeepCheckButton.IsEnabled = LibraryGrid.SelectedItem is MediaLibraryIntelligenceRow selected &&
                (selected.Category.Equals("Movie", StringComparison.OrdinalIgnoreCase) ||
                 selected.Category.Equals("Episode", StringComparison.OrdinalIgnoreCase)) &&
                File.Exists(selected.FilePath);
        }
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) ApplyFilter();
    }

    private void ApplyFilter()
    {
        var category = (CategoryFilterBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        var search = SearchBox.Text.Trim();
        var rows = _auditRows.Concat(_duplicateRows).Where(row =>
            (string.IsNullOrWhiteSpace(category) || category == "All categories" ||
             row.Category.Equals(category, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrWhiteSpace(search) ||
             row.Category.Contains(search, StringComparison.OrdinalIgnoreCase) ||
             row.Status.Contains(search, StringComparison.OrdinalIgnoreCase) ||
             row.Owner.Contains(search, StringComparison.OrdinalIgnoreCase) ||
             row.FilePath.Contains(search, StringComparison.OrdinalIgnoreCase) ||
             row.Details.Contains(search, StringComparison.OrdinalIgnoreCase))).ToList();

        LibraryGrid.ItemsSource = rows;
        FilterSummaryText.Text = $"{rows.Count:N0} displayed · {_auditRows.Count + _duplicateRows.Count:N0} total rows";
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var rows = _auditRows.Concat(_duplicateRows).ToList();
        if (rows.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Run a library audit first.", "Export report",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export media library intelligence report",
            Filter = "CSV files|*.csv",
            FileName = $"movie-manager-library-intelligence-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            AddExtension = true,
            DefaultExt = ".csv"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var csv = new StringBuilder();
            csv.AppendLine("Category,Status,Owner,Quality,QualityScore,Recommendation,RecommendationReason,AlternativeSavingsBytes,SizeBytes,PotentialSavingsBytes,FilePath,Details");
            foreach (var row in rows)
                csv.AppendLine(string.Join(",",
                    Csv(row.Category), Csv(row.Status), Csv(row.Owner), Csv(row.Quality),
                    Csv(row.QualityScore?.ToString() ?? ""),
                    Csv(row.Recommendation), Csv(row.RecommendationReason),
                    Csv(row.AlternativeSavingsBytes.ToString()),
                    Csv(row.SizeBytes.ToString()),
                    Csv(row.PotentialSavingsBytes.ToString()),
                    Csv(row.FilePath), Csv(row.Details)));

            File.WriteAllText(dialog.FileName, csv.ToString(), new UTF8Encoding(true));
            StatusText.Text = $"Report exported: {dialog.FileName}";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Export report", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SetBusy(bool busy)
    {
        AuditButton.IsEnabled = !busy;
        DuplicatesButton.IsEnabled = !busy;
        DeepCheckButton.IsEnabled = !busy && LibraryGrid.SelectedItem is MediaLibraryIntelligenceRow selected &&
            (selected.Category.Equals("Movie", StringComparison.OrdinalIgnoreCase) ||
             selected.Category.Equals("Episode", StringComparison.OrdinalIgnoreCase)) &&
            File.Exists(selected.FilePath);
        ExportButton.IsEnabled = !busy && (_auditRows.Count + _duplicateRows.Count > 0);
        CategoryFilterBox.IsEnabled = !busy;
        SearchBox.IsEnabled = !busy;
        LibraryGrid.IsEnabled = !busy;
    }

    private static string Csv(string value) =>
        "\"" + value.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"";

    private static string FormatBytes(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024d / 1024 / 1024:0.00} GB"
        : bytes >= 1024L * 1024 ? $"{bytes / 1024d / 1024:0.0} MB" : $"{bytes:N0} B";
}
