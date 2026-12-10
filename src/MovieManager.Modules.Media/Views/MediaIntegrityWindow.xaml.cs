using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class MediaIntegrityWindow : Window
{
    private readonly MediaIntegrityService _service = new();
    private IReadOnlyList<MediaIntegrityRow> _rows = [];
    private bool _scanning;

    public MediaIntegrityWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await ScanAsync();
    }

    private async Task ScanAsync()
    {
        if (_scanning) return;
        _scanning = true;
        try
        {
            IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scanning database records and local paths...");
            var progress = new Progress<string>(message => StatusText.Text = message);
            var report = await _service.ScanAsync(progress);
            _rows = report.Rows;
            SummaryText.Text = $"Files/assets: {report.TotalCount:N0}  ·  Healthy: {report.HealthyCount:N0}  ·  " +
                $"Missing: {report.MissingCount:N0}  ·  Changed: {report.ChangedCount:N0}  ·  " +
                $"Unavailable: {report.UnavailableCount:N0}  ·  Duplicate references: {report.DuplicatePathCount:N0}";
            ApplyFilter();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Audit complete. No files or database records were modified.");
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Audit failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Media Integrity", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; _scanning = false; }
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) ApplyFilter();
    }

    private void ApplyFilter()
    {
        var status = (StatusFilterBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        var search = SearchBox.Text.Trim();
        IntegrityGrid.ItemsSource = _rows.Where(row =>
            (string.IsNullOrWhiteSpace(status) || status == "All statuses" || row.Status == status) &&
            (string.IsNullOrWhiteSpace(search) ||
             row.Owner.Contains(search, StringComparison.OrdinalIgnoreCase) ||
             row.Kind.Contains(search, StringComparison.OrdinalIgnoreCase) ||
             row.FilePath.Contains(search, StringComparison.OrdinalIgnoreCase) ||
             row.Details.Contains(search, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Run an audit before exporting.", "Media Integrity",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "Export media integrity report", Filter = "CSV files|*.csv",
            FileName = $"movie-manager-media-integrity-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            AddExtension = true, DefaultExt = ".csv"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var builder = new StringBuilder();
            builder.AppendLine("Status,Kind,Owner,FilePath,RecordedSizeBytes,ActualSizeBytes,IndexedUtc,Details");
            foreach (var row in _rows)
                builder.AppendLine(string.Join(",", Csv(row.Status), Csv(row.Kind), Csv(row.Owner), Csv(row.FilePath),
                    Csv(row.RecordedSizeBytes?.ToString() ?? ""), Csv(row.ActualSizeBytes?.ToString() ?? ""),
                    Csv(row.IndexedUtc?.ToString("O") ?? ""), Csv(row.Details)));
            File.WriteAllText(dialog.FileName, builder.ToString(), new UTF8Encoding(true));
            StatusText.Text = $"Report exported to {dialog.FileName}";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Export report", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string Csv(string value) =>
        "\"" + value.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"";
}
