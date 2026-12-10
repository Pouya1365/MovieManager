using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;

namespace MovieManager.Modules.Media.Views;

public partial class SmartMissingMediaWindow : Window
{
    private readonly SmartMissingMediaService _service = new();
    private IReadOnlyList<MissingMediaFinding> _findings = [];
    private bool _busy;

    public SmartMissingMediaWindow()
    {
        InitializeComponent();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        SetBusy(true);
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Checking catalog records against available storage...");
            var report = await _service.AuditAsync();
            _findings = report.Findings;
            VideoCountText.Text = report.MissingVideoCount.ToString("N0");
            OfflineCountText.Text = report.OfflineRootCount.ToString("N0");
            SubtitleCountText.Text = report.MissingSubtitleCount.ToString("N0");
            ArtworkCountText.Text = report.MissingArtworkCount.ToString("N0");
            ExportButton.IsEnabled = _findings.Count > 0;
            ApplyFilter();
            StatusText.Text = $"Reconciliation complete · {_findings.Count:N0} findings. No files or catalog records were modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Reconciliation failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Smart Missing Media", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _busy = false;
            SetBusy(false);
        }
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) ApplyFilter();
    }

    private void ApplyFilter()
    {
        var category = (CategoryFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "All findings";
        var search = SearchBox.Text.Trim();
        var rows = _findings.Where(x =>
            (category == "All findings" ||
             (category == "Missing video" && x.Category.Contains("Missing", StringComparison.OrdinalIgnoreCase) && x.Category.Contains("video", StringComparison.OrdinalIgnoreCase)) ||
             (category == "Not indexed" && x.Category.Contains("not indexed", StringComparison.OrdinalIgnoreCase)) ||
             (category == "Subtitle" && x.Category.Contains("subtitle", StringComparison.OrdinalIgnoreCase)) ||
             (category == "Artwork" && x.Category.Contains("artwork", StringComparison.OrdinalIgnoreCase)) ||
             x.Category.Equals(category, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrWhiteSpace(search) || x.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ||
             x.Category.Contains(search, StringComparison.OrdinalIgnoreCase) || x.Details.Contains(search, StringComparison.OrdinalIgnoreCase) ||
             x.FilePath.Contains(search, StringComparison.OrdinalIgnoreCase))).ToList();
        FindingsGrid.ItemsSource = rows;
        FooterText.Text = $"{rows.Count:N0} displayed · {_findings.Count:N0} total findings. No automatic repair is performed.";
    }

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        CopyPathButton.IsEnabled = FindingsGrid.SelectedItem is MissingMediaFinding row && !string.IsNullOrWhiteSpace(row.FilePath);

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (FindingsGrid.SelectedItem is MissingMediaFinding row && !string.IsNullOrWhiteSpace(row.FilePath))
            Clipboard.SetText(row.FilePath);
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_findings.Count == 0) return;
        var dialog = new SaveFileDialog
        {
            Title = "Export Smart Missing Media report",
            Filter = "CSV files|*.csv",
            FileName = $"movie-manager-missing-media-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            DefaultExt = ".csv",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var csv = new StringBuilder();
            csv.AppendLine("Severity,Category,Title,Details,FilePath,SuggestedAction");
            foreach (var row in _findings)
                csv.AppendLine(string.Join(",", Csv(row.Severity), Csv(row.Category), Csv(row.Title),
                    Csv(row.Details), Csv(row.FilePath), Csv(row.SuggestedAction)));
            File.WriteAllText(dialog.FileName, csv.ToString(), new UTF8Encoding(true));
            StatusText.Text = $"Report exported to {dialog.FileName}";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Export report", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SetBusy(bool busy)
    {
        RefreshButton.IsEnabled = !busy;
        ExportButton.IsEnabled = !busy && _findings.Count > 0;
        CategoryFilter.IsEnabled = !busy;
        SearchBox.IsEnabled = !busy;
        FindingsGrid.IsEnabled = !busy;
    }

    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"";
}
