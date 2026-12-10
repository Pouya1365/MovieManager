using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using MovieManager.Modules.Media.Services;

namespace MovieManager.Modules.Media.Views;

public partial class StorageHealthWindow : Window
{
    private readonly StorageHealthService _service = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(10) };
    private bool _refreshing;
    private bool _monitoring;

    public StorageHealthWindow()
    {
        InitializeComponent();
        _timer.Tick += async (_, _) => await RefreshAsync();
        Loaded += async (_, _) => await RefreshAsync();
        Closed += (_, _) => _timer.Stop();
    }

    private async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Collecting read-only physical disk health and IO counters…");
            var snapshot = await _service.CollectAsync();
            DisksGrid.ItemsSource = snapshot.Disks;
            PerformanceGrid.ItemsSource = snapshot.Performance;

            HealthScoreText.Text = snapshot.Disks.Count == 0
                ? snapshot.ProviderStatus == "Unsupported" ? "Unsupported" : "Unknown"
                : snapshot.OverallHealthScore < 0 ? "Unknown" :
                    $"{snapshot.OverallHealthScore}/100 · {snapshot.OverallHealthLabel}";
            DiskCountText.Text = snapshot.Disks.Count.ToString("N0");
            ReadLatencyText.Text = snapshot.Performance.Count == 0
                ? "N/A" : $"{snapshot.Performance.Average(x => x.ReadLatencyMs):0.00} ms";
            WriteLatencyText.Text = snapshot.Performance.Count == 0
                ? "N/A" : $"{snapshot.Performance.Average(x => x.WriteLatencyMs):0.00} ms";

            await _service.SaveSnapshotAsync(snapshot);
            var history = await _service.LoadHistoryAsync();
            HistoryGrid.ItemsSource = history.OrderByDescending(x => x.CapturedUtc).Take(100).ToList();

            StatusText.Text = $"{snapshot.CapturedDisplay} · {snapshot.ProviderStatus}. " +
                $"{snapshot.DiagnosticsNote} " +
                (_monitoring ? "Automatic refresh every 10 seconds is enabled." : "Automatic monitoring is stopped.");
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Storage diagnostics failed: ") + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Storage health diagnostics",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _refreshing = false; }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private void Monitor_Click(object sender, RoutedEventArgs e)
    {
        _monitoring = !_monitoring;
        if (_monitoring)
        {
            _timer.Start();
            MonitorButton.Content = MovieManager.Localization.LocalizationService.Current.TranslateText("Stop monitoring");
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Automatic monitoring enabled. Samples are collected every 10 seconds.");
        }
        else
        {
            _timer.Stop();
            MonitorButton.Content = MovieManager.Localization.LocalizationService.Current.TranslateText("Start monitoring");
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Automatic monitoring stopped. Use Refresh now for a manual sample.");
        }
    }
}
