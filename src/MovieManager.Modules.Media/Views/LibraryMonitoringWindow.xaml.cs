using System.IO;
using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class LibraryMonitoringWindow : Window
{
    private readonly LibraryMonitoringService _service = new();
    private readonly DuplicateAnalysisService _duplicateService = new();
    private DuplicateAnalysisReport? _duplicateReport;
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _busy;
    private bool _refreshing;
    private bool _intelligenceBusy;
    private bool _duplicateBusy;
    private bool _closing;

    public LibraryMonitoringWindow()
    {
        InitializeComponent();
        _refreshTimer.Tick += async (_, _) => await RefreshDashboardAsync();
        Loaded += Window_Loaded;
        Closed += Window_Closed;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshDashboardAsync();
        await RefreshIntelligenceAsync();
        try
        {
            if ((await new MovieManager.Modules.Settings.Services.SettingsService().LoadAsync()).LibraryMonitoringEnabled)
            {
                await _service.StartMonitoringAsync(new Progress<string>(message => FooterStatusText.Text = message));
                _refreshTimer.Start();
                await RefreshDashboardAsync();
            }
        }
        catch (Exception ex)
        {
            MonitorStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Monitoring could not resume.");
            FooterStatusText.Text = ex.Message;
        }
    }

    private async Task RefreshDashboardAsync()
    {
        if (_refreshing || _closing) return;
        _refreshing = true;
        try
        {
            var dashboard = await _service.GetDashboardAsync();
            MonitorStatusText.Text = dashboard.Status;
            LastScanText.Text = dashboard.LastScanUtc.HasValue
                ? $"Last scan: {dashboard.LastScanUtc.Value.ToLocalTime():g}"
                : "No scan has been recorded.";
            IssuesCount.Text = dashboard.IssueCount.ToString("N0");
            NewCount.Text = dashboard.NewFileCount.ToString("N0");
            MissingCount.Text = dashboard.MissingCount.ToString("N0");
            ChangedCount.Text = dashboard.ChangedCount.ToString("N0");
            SubtitleCount.Text = dashboard.SubtitleCount.ToString("N0");
            FilesGrid.ItemsSource = dashboard.Files;
            EventsGrid.ItemsSource = dashboard.Events;
            ReportsGrid.ItemsSource = dashboard.Reports;
            if (!_busy)
                FooterStatusText.Text = dashboard.IssueCount == 0
                    ? "No outstanding library issues were reported in the latest snapshot."
                    : $"{dashboard.IssueCount:N0} item(s) need review. No automatic file changes will be made.";
        }
        catch (Exception ex)
        {
            FooterStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Dashboard refresh failed: ") + ex.Message;
        }
        finally { _refreshing = false; }
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            IsEnabled = false;
            var progress = new Progress<string>(message => FooterStatusText.Text = message);
            await _service.StartMonitoringAsync(progress);
            _refreshTimer.Start();
            await RefreshDashboardAsync();
            FooterStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Monitoring is active. Reconciliation runs every 15 minutes while this window is open.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Start library monitoring", MessageBoxButton.OK, MessageBoxImage.Warning);
            FooterStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Monitoring did not start.");
        }
        finally { IsEnabled = true; _busy = false; }
    }

    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            IsEnabled = false;
            _refreshTimer.Stop();
            await _service.StopMonitoringAsync();
            await RefreshDashboardAsync();
            FooterStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Monitoring stopped. Saved reports and observations remain available.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Stop library monitoring", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsEnabled = true; _busy = false; }
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            IsEnabled = false;
            var progress = new Progress<string>(message => FooterStatusText.Text = message);
            await _service.ScanNowAsync(progress);
            await RefreshDashboardAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Library reconciliation scan", MessageBoxButton.OK, MessageBoxImage.Warning);
            FooterStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scan failed. Existing snapshots were retained.");
        }
        finally { IsEnabled = true; _busy = false; }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await RefreshDashboardAsync();
        await RefreshIntelligenceAsync();
    }

    private async Task RefreshIntelligenceAsync()
    {
        if (_intelligenceBusy || _closing) return;
        _intelligenceBusy = true;
        try
        {
            var report = await _service.GetLibraryIntelligenceAsync();
            IntelligenceScoreText.Text = $"Library health: {report.HealthScore}/100 · {report.HealthLabel}";
            IntelligenceSummaryText.Text = report.Summary;
            CriticalFindingsText.Text = report.CriticalFindings.ToString("N0");
            WarningFindingsText.Text = report.WarningFindings.ToString("N0");
            InfoFindingsText.Text = report.InfoFindings.ToString("N0");
            RootHealthGrid.ItemsSource = report.Roots;
            FindingsGrid.ItemsSource = report.Findings;
            IntelligenceLimitationsText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Important limitations: ") + string.Join(" ", report.Limitations);
        }
        catch (Exception ex)
        {
            IntelligenceSummaryText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Health analysis failed: ") + ex.Message;
        }
        finally { _intelligenceBusy = false; }
    }

    private async void AnalyzeHealth_Click(object sender, RoutedEventArgs e)
    {
        await RefreshIntelligenceAsync();
        FooterStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Library intelligence analysis refreshed. Forecasts are heuristic and require historical snapshots.");
    }

    private async void DuplicateScan_Click(object sender, RoutedEventArgs e)
    {
        if (_duplicateBusy || _closing) return;
        _duplicateBusy = true;
        try
        {
            IsEnabled = false;
            FooterStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Starting duplicate analysis…");
            var progress = new Progress<string>(message => FooterStatusText.Text = message);
            _duplicateReport = await _duplicateService.AnalyzeAsync(progress);
            DuplicateSummaryText.Text = _duplicateReport.Summary;
            DuplicateDetailText.Text =
                $"{_duplicateReport.ScanErrors:N0} scan error(s) · {_duplicateReport.HashesReused:N0} cached hash(es) reused · {_duplicateReport.UncataloguedFiles:N0} uncatalogued video(s)";
            DuplicateFilesCount.Text = _duplicateReport.FilesInspected.ToString("N0");
            ExactVideoCount.Text = _duplicateReport.ExactVideoDuplicateGroups.ToString("N0");
            AlternateVersionCount.Text = _duplicateReport.AlternateVersionGroups.ToString("N0");
            DuplicateSubtitleCount.Text = _duplicateReport.DuplicateSubtitleGroups.ToString("N0");
            PotentialRecoveryText.Text = FormatBytes(_duplicateReport.TotalReclaimableBytes);
            DuplicateGroupsGrid.ItemsSource = _duplicateReport.Groups;
            UncataloguedGrid.ItemsSource = _duplicateReport.Uncatalogued;
            DuplicateWarningsText.Text = _duplicateReport.Warnings.Count == 0
                ? "No scan warnings were reported."
                : string.Join(Environment.NewLine + Environment.NewLine, _duplicateReport.Warnings);
            DuplicateCandidatesGrid.ItemsSource = null;
            DuplicateGroupRecommendationText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Select a group to review its suggested keep-copy and candidates.");
            DuplicateKeepPathText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("");
            FooterStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Duplicate analysis complete. No files were changed.");
        }
        catch (OperationCanceledException)
        {
            FooterStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Duplicate analysis was cancelled.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Duplicate analysis", MessageBoxButton.OK, MessageBoxImage.Warning);
            FooterStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Duplicate analysis failed. No media files were changed.");
        }
        finally
        {
            IsEnabled = true;
            _duplicateBusy = false;
        }
    }

    private void DuplicateGroup_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (DuplicateGroupsGrid.SelectedItem is not DuplicateAnalysisGroup selected)
        {
            DuplicateCandidatesGrid.ItemsSource = null;
            return;
        }

        DuplicateGroupRecommendationText.Text = selected.Recommendation;
        DuplicateKeepPathText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Suggested keep: ") + selected.RecommendedKeepPath;
        DuplicateCandidatesGrid.ItemsSource = selected.Files;
    }

    private async void ExportDuplicatePreview_Click(object sender, RoutedEventArgs e)
    {
        if (_duplicateReport is null)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Run duplicate analysis before exporting a preview.", "Export cleanup preview",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var path = await _duplicateService.ExportPreviewAsync(_duplicateReport);
            MovieManager.Localization.LocalizedMessageBox.Show($"Read-only cleanup preview exported to:{Environment.NewLine}{path}",
                "Export cleanup preview", MessageBoxButton.OK, MessageBoxImage.Information);
            FooterStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Cleanup preview exported. No files were modified.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Export cleanup preview", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string FormatBytes(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024d / 1024 / 1024:0.00} GB"
        : $"{bytes / 1024d / 1024:0.0} MB";

    private async void AcknowledgeSelected_Click(object sender, RoutedEventArgs e)
    {
        if (FilesGrid.SelectedItem is not LibraryMonitorFile selected)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select an issue first.", "Mark reviewed",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            await _service.AcknowledgeIssueAsync(selected.Path);
            await RefreshDashboardAsync();
            FooterStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Selected observation marked as reviewed. New file changes will reopen it.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Mark reviewed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenSelected_Click(object sender, RoutedEventArgs e)
    {
        if (FilesGrid.SelectedItem is not LibraryMonitorFile selected)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a file or issue first.", "Open file location",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try { _service.OpenSelectedFileLocation(selected.Path); }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Open file location", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Window_Closed(object? sender, EventArgs e)
    {
        _closing = true;
        _refreshTimer.Stop();
        try { await _service.StopMonitoringAsync(); }
        catch { }
        _service.Dispose();
        _duplicateService.Dispose();
    }
}
