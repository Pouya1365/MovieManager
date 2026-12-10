using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class StorageDashboardWindow : Window
{
    private readonly StorageDashboardService _service = new();
    private StorageDashboardReport? _report;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public StorageDashboardWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        try
        {
            IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Reading storage roots, file catalog and volume capacity…");
            _report = await _service.BuildReportAsync();
            VolumesGrid.ItemsSource = _report.Volumes;
            ForecastGrid.ItemsSource = _report.Forecasts;

            CapacityText.Text = StorageDashboardSnapshot.FormatBytes(_report.TotalCapacityBytes);
            FreeText.Text = StorageDashboardSnapshot.FormatBytes(_report.TotalFreeBytes);
            LibraryText.Text = StorageDashboardSnapshot.FormatBytes(_report.TotalLibraryBytes);
            MediaSplitText.Text =
                $"{StorageDashboardSnapshot.FormatBytes(_report.MovieBytes)} / " +
                $"{StorageDashboardSnapshot.FormatBytes(_report.EpisodeBytes)}";
            AlertsText.Text = $"{_report.WarningCount + _report.CriticalCount} / {_report.MissingFileCount:N0}";

            StatusText.Text = _report.Volumes.Count == 0
                ? "No enabled library roots were found. Add a storage root and refresh."
                : $"Updated {_report.GeneratedDisplay}. " +
                  $"{_report.Volumes.Count} root(s), {_report.WarningCount} low-space warning(s), " +
                  $"{_report.CriticalCount} critical/unavailable root(s). " +
                  "Growth forecasts require at least two daily snapshots.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Storage dashboard failed: ") + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Storage dashboard",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private void Intelligence_Click(object sender, RoutedEventArgs e)
    {
        var window = new StorageIntelligenceWindow { Owner = this };
        window.ShowDialog();
    }

    private void HealthDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var window = new StorageHealthWindow { Owner = this };
        window.ShowDialog();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_report is null)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Refresh the dashboard before exporting.", "Storage dashboard",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export storage dashboard report",
            Filter = "JSON files|*.json",
            FileName = $"movie-manager-storage-report-{DateTime.Now:yyyyMMdd-HHmm}.json",
            AddExtension = true,
            DefaultExt = ".json"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(_report, JsonOptions));
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Storage report exported to ") + dialog.FileName;
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Export storage report",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
