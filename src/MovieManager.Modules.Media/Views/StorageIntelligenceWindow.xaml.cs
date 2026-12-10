using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class StorageIntelligenceWindow : Window
{
    private readonly StorageIntelligenceService _service = new();
    private readonly MediaMigrationQueueService _queue = new();
    private StorageIntelligenceReport? _report;
    private bool _loading;

    public StorageIntelligenceWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Analyzing watch activity, storage tiers and available destinations…");
            _report = await _service.BuildReportAsync();
            RootsGrid.ItemsSource = _report.Roots;
            RecommendationsGrid.ItemsSource = _report.Recommendations;
            HotText.Text = _report.HotCount.ToString("N0");
            WarmText.Text = _report.WarmCount.ToString("N0");
            ColdText.Text = _report.ColdCount.ToString("N0");
            UnplacedText.Text = _report.UnplacedCount.ToString("N0");
            StatusText.Text = $"Analysis updated {_report.GeneratedDisplay}. " +
                $"{_report.Recommendations.Count:N0} placement suggestion(s). " +
                "Tier assignments are manual; recommendations never move files automatically.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Storage intelligence failed: ") + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Storage intelligence",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsEnabled = true;
            _loading = false;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private void Root_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RootsGrid.SelectedItem is not StorageTierRoot root) return;
        foreach (ComboBoxItem item in TierBox.Items)
        {
            if (string.Equals(item.Content?.ToString(), root.Tier, StringComparison.OrdinalIgnoreCase))
            {
                TierBox.SelectedItem = item;
                return;
            }
        }
        TierBox.SelectedIndex = 0;
    }

    private async void SaveTier_Click(object sender, RoutedEventArgs e)
    {
        if (RootsGrid.SelectedItem is not StorageTierRoot root)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a storage root first.", "Storage tiers",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var tier = (TierBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Unclassified";
        try
        {
            await _service.SaveTierAsync(root.RootPath, tier);
            StatusText.Text = $"Saved {root.DisplayName} as {tier}. Recalculating placement suggestions…";
            await RefreshAsync();
            RootsGrid.SelectedItem = _report?.Roots.FirstOrDefault(x =>
                string.Equals(x.RootPath, root.RootPath, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Save storage tier",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Benchmark_Click(object sender, RoutedEventArgs e)
    {
        if (RootsGrid.SelectedItem is not StorageTierRoot root)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a storage root first.", "Read benchmark",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            IsEnabled = false;
            BenchmarkText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Reading sample…");
            var result = await _service.BenchmarkReadAsync(root.RootPath);
            BenchmarkText.Text = $"{result.ThroughputDisplay} · {result.Classification}";
            StatusText.Text = $"{result.Note} Sample: {result.BytesRead:N0} bytes from {Path.GetFileName(result.FilePath)}.";
        }
        catch (Exception ex)
        {
            BenchmarkText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Benchmark unavailable");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Read benchmark",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsEnabled = true; }
    }

    private async void QueueSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = RecommendationsGrid.SelectedItems.Cast<StorageRecommendation>()
            .Where(x => !string.IsNullOrWhiteSpace(x.SuggestedDestinationRoot) &&
                        x.Status == "Suggested")
            .ToList();
        if (selected.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select one or more recommendations with a valid suggested destination.",
                "Migration queue", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var result = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Add {selected.Count} selected item(s) to the persistent migration queue?\n\n" +
            "This only queues the operations. No files will move until you start the queue from Storage Migration.",
            "Confirm migration queue", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes) return;

        try
        {
            var groups = selected.GroupBy(x => x.SuggestedDestinationRoot, StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups)
            {
                var candidates = group.Select(x => new MediaMigrationCandidate
                {
                    MediaKind = x.MediaKind,
                    FileId = x.FileId,
                    Title = x.Title,
                    SourcePath = x.SourcePath,
                    SizeBytes = x.SizeBytes
                }).ToList();
                await _queue.AddAsync(candidates, group.Key);
            }

            StatusText.Text = $"Queued {selected.Count} item(s) across {groups.Count()} destination root(s). " +
                "Open Storage migration to review and start the queue.";
            MovieManager.Localization.LocalizedMessageBox.Show(StatusText.Text, "Migration queue",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Add to migration queue",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
