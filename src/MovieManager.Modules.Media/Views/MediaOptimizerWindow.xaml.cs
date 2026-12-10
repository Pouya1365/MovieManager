using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class MediaOptimizerWindow : Window
{
    private readonly MediaOptimizerService _service = new();
    private IReadOnlyList<MediaOptimizerRow> _rows = [];
    private bool _scanning;

    public MediaOptimizerWindow()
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
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Starting storage audit...");
            var progress = new Progress<string>(message => StatusText.Text = message);
            var report = await _service.ScanAsync(progress);
            _rows = report.Rows;
            GroupsGrid.ItemsSource = report.Groups;
            SummaryText.Text =
                $"Findings: {_rows.Count:N0} · Duplicate groups: {report.DuplicateGroups:N0} · " +
                $"Exact duplicates: {report.ExactDuplicateCount:N0} · " +
                $"Alternative versions: {report.AlternativeCount:N0} · " +
                $"Unregistered: {report.UnregisteredCount:N0} · " +
                $"Exact duplicate savings: {FormatSize(report.ExactDuplicateSavingsBytes)} · " +
                $"Alternative savings: {FormatSize(report.AlternativeSavingsBytes)}";
            ApplyFilter();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Audit complete. No files or database records were changed.");
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Storage audit failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Media Optimizer", MessageBoxButton.OK, MessageBoxImage.Error);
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
        var category = (CategoryFilterBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        OptimizerGrid.ItemsSource = _rows.Where(row =>
            string.IsNullOrWhiteSpace(category) || category == "All findings" || row.Category == category)
            .ToList();
    }


    private void ExportJson_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Run a scan before exporting.", "Media Optimizer",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export complete media library intelligence report",
            Filter = "JSON files|*.json",
            FileName = $"movie-manager-library-intelligence-{DateTime.Now:yyyyMMdd-HHmm}.json",
            AddExtension = true,
            DefaultExt = ".json"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var payload = new
            {
                GeneratedUtc = DateTime.UtcNow,
                Summary = new
                {
                    FindingCount = _rows.Count,
                    ExactDuplicateGroups = _rows.Where(x => x.Category == "Exact duplicate")
                        .Select(x => x.Sha256).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    ExactDuplicateFiles = _rows.Count(x => x.Category == "Exact duplicate"),
                    AlternativeVersions = _rows.Count(x => x.Category == "Alternative version"),
                    UnregisteredFiles = _rows.Count(x => x.Category == "Unregistered file"),
                    UnregisteredBytes = _rows.Where(x => x.Category == "Unregistered file").Sum(x => x.SizeBytes),
                    EstimatedExactDuplicateSavingsBytes = _rows.Where(x => x.Category == "Exact duplicate")
                        .Sum(x => x.PotentialSavingsBytes),
                    EstimatedAlternativeBytes = _rows.Where(x => x.Category == "Alternative version")
                        .Sum(x => x.PotentialSavingsBytes)
                },
                Groups = GroupsGrid.ItemsSource,
                Findings = _rows
            };
            var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(dialog.FileName, json, new UTF8Encoding(false));
            StatusText.Text = $"JSON intelligence report exported to {dialog.FileName}";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Export JSON", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Run a scan before exporting.", "Media Optimizer",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export media optimization report",
            Filter = "CSV files|*.csv",
            FileName = $"movie-manager-optimizer-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            AddExtension = true,
            DefaultExt = ".csv"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var builder = new StringBuilder();
            builder.AppendLine("Category,Recommendation,MediaKind,Title,FilePath,SizeBytes,PotentialSavingsBytes,SHA256,Details");
            foreach (var row in _rows)
                builder.AppendLine(string.Join(",",
                    Csv(row.Category), Csv(row.Recommendation), Csv(row.MediaKind), Csv(row.Title),
                    Csv(row.FilePath), Csv(row.SizeBytes.ToString()),
                    Csv(row.PotentialSavingsBytes.ToString()), Csv(row.Sha256), Csv(row.Details)));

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

    private static string FormatSize(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024d / 1024 / 1024:0.00} GB"
        : bytes >= 1024L * 1024
            ? $"{bytes / 1024d / 1024:0.0} MB"
            : $"{bytes:N0} B";
}
