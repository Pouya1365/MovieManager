using System;
using System.Linq;
using System.IO;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class MediaMigrationWindow : Window
{
    private readonly MediaMigrationService _service = new();
    private readonly MediaMigrationQueueService _queueService = new();
    private MediaMigrationPlan? _plan;
    private CancellationTokenSource? _queueRunCts;

    public MediaMigrationWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        try
        {
            CandidatesGrid.ItemsSource = await _service.GetCandidatesAsync();
            HistoryGrid.ItemsSource = await _service.LoadHistoryAsync();
            var queue = await _queueService.LoadAsync();
            QueueGrid.ItemsSource = queue.Items;
            StatusText.Text = $"Registered media loaded. Queue: {queue.Status} · {queue.Items.Count} item(s).";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not load migration data: ") + ex.Message;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (CandidatesGrid.SelectedItem is not MediaMigrationCandidate candidate)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a registered media file first.", "Migration preview",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (string.IsNullOrWhiteSpace(DestinationRootBox.Text))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Enter an absolute destination storage path.", "Migration preview",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Hashing source and preparing destination preview…");
            _plan = await _service.CreatePlanAsync(candidate, DestinationRootBox.Text.Trim());
            PreviewText.Text =
                $"Title: {_plan.Title} · Size: {_plan.SizeBytes:N0} bytes\n" +
                $"Source: {_plan.SourcePath}\nDestination: {_plan.DestinationPath}\n" +
                $"SHA-256: {_plan.SourceSha256}\nNo files have been changed.";
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Preview ready. Review both paths and hash before execution.");
        }
        catch (Exception ex)
        {
            _plan = null;
            PreviewText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Preview failed: ") + ex.Message;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Migration preview failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Migration preview", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; }
    }

    private async void Execute_Click(object sender, RoutedEventArgs e)
    {
        if (_plan is null)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Build and review a migration preview first.", "Migration",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var answer = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Migrate this media file?\n\n{_plan.SourcePath}\n\n→\n\n{_plan.DestinationPath}\n\n" +
            "The destination will be copied and SHA-256 verified. The database path will then be updated. " +
            "Only after that succeeds will the original source be deleted. Continue?",
            "Confirm storage migration", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            IsEnabled = false;
            var progress = new Progress<string>(message => StatusText.Text = message);
            var result = await _service.ExecuteAsync(_plan, progress);
            PreviewText.Text = $"Migration completed.\n{result.SourcePath}\n→ {result.DestinationPath}\nSHA-256: {result.SourceSha256}";
            _plan = null;
            await RefreshAsync();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Migration completed and journaled.");
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Migration stopped: ") + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Storage migration", MessageBoxButton.OK, MessageBoxImage.Error);
            await RefreshAsync();
        }
        finally { IsEnabled = true; }
    }


    private async void AddSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = CandidatesGrid.SelectedItems.Cast<MediaMigrationCandidate>().ToList();
        if (selected.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select one or more registered files. Use Ctrl/Shift for multi-selection.",
                "Batch migration", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (string.IsNullOrWhiteSpace(DestinationRootBox.Text))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Enter an absolute destination root first.", "Batch migration",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            await _queueService.AddAsync(selected, DestinationRootBox.Text.Trim());
            var state = await _queueService.LoadAsync();
            QueueGrid.ItemsSource = state.Items;
            StatusText.Text = $"Added selected files. Queue now contains {state.Items.Count} item(s).";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Batch migration queue",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void PriorityUp_Click(object sender, RoutedEventArgs e)
    {
        if (QueueGrid.SelectedItem is not MediaMigrationQueueItem item)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a pending queue item first.", "Queue priority",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            await _queueService.SetPriorityAsync(item.QueueId, item.Priority + 1);
            var state = await _queueService.LoadAsync();
            QueueGrid.ItemsSource = state.Items;
            QueueGrid.SelectedItem = state.Items.FirstOrDefault(x => x.QueueId == item.QueueId);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Queue priority", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void StartQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_queueRunCts is not null)
        {
            _queueService.Resume();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Queue resumed. Current file will complete safely before the next item.");
            return;
        }

        if (!double.TryParse(SpeedLimitBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var mbPerSecond) ||
            mbPerSecond < 0 || double.IsNaN(mbPerSecond) || double.IsInfinity(mbPerSecond))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Speed limit must be a non-negative number. Use 0 for unlimited.",
                "Batch migration", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var speedBytes = mbPerSecond <= 0 ? 0L :
            (long)Math.Min(long.MaxValue, mbPerSecond * 1024d * 1024d);
        _queueRunCts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<string>(message => StatusText.Text = message);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Starting batch migration queue…");
            var state = await _queueService.RunAsync(speedBytes, progress, _queueRunCts.Token);
            QueueGrid.ItemsSource = state.Items;
            StatusText.Text = $"Queue finished: {state.Status}. " +
                $"{state.Items.Count(x => x.Status == "Completed")} completed, " +
                $"{state.Items.Count(x => x.Status == "Failed")} failed, " +
                $"{state.Items.Count(x => x.Status == "NeedsReview")} need review.";
            HistoryGrid.ItemsSource = await _service.LoadHistoryAsync();
        }
        catch (OperationCanceledException)
        {
            await _queueService.MarkCancelledAsync(CancellationToken.None);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Queue cancelled. Pending items remain queued; any interrupted active item is marked for review.");
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Queue stopped: ") + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Batch migration", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _queueRunCts.Dispose();
            _queueRunCts = null;
            var state = await _queueService.LoadAsync();
            QueueGrid.ItemsSource = state.Items;
        }
    }

    private async void PauseQueue_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _queueService.PauseAsync();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Pause requested. The active file will finish before the queue pauses.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Pause queue", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CancelQueue_Click(object sender, RoutedEventArgs e)
    {
        _queueRunCts?.Cancel();
        StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Cancellation requested. The current operation is stopping safely.");
    }

    private async void Rollback_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is not MediaMigrationHistoryEntry entry)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a migration history entry first.", "Rollback",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (entry.Status != "Completed")
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Only completed migrations can be rolled back automatically.",
                "Rollback", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var answer = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Restore this file to its original location?\n\n{entry.DestinationPath}\n\n→\n\n{entry.SourcePath}\n\n" +
            "The destination will be copied back and SHA-256 verified. The catalog path will be restored before the migrated copy is removed.",
            "Confirm migration rollback", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            IsEnabled = false;
            var progress = new Progress<string>(message => StatusText.Text = message);
            await _service.RollbackAsync(entry.OperationId, progress);
            await RefreshAsync();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Rollback completed and journal updated.");
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Rollback stopped: ") + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Migration rollback", MessageBoxButton.OK, MessageBoxImage.Error);
            await RefreshAsync();
        }
        finally { IsEnabled = true; }
    }
}
