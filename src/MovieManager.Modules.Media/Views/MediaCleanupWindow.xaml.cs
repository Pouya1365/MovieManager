using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class MediaCleanupWindow : Window
{
    private readonly MediaCleanupService _service = new();
    private IReadOnlyList<MediaCleanupCandidate> _candidates = [];
    private bool _busy;

    public MediaCleanupWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            await LoadHistoryAsync();
            await ScanAsync();
        };
    }

    private async Task ScanAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scanning enabled library roots. Registered media files are excluded…");
            var progress = new Progress<string>(message => StatusText.Text = message);
            _candidates = await _service.ScanAsync(progress);
            CandidatesGrid.ItemsSource = _candidates;
            var total = _candidates.Sum(x => x.SizeBytes);
            SummaryText.Text = $"Unregistered files: {_candidates.Count:N0} · Reviewable size: {FormatSize(total)}. " +
                "These files may be awaiting import; unregistered does not mean disposable.";
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scan complete. Nothing was moved or deleted.");
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Cleanup scan failed: ") + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Smart Media Cleanup", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; _busy = false; }
    }

    private async Task LoadHistoryAsync()
    {
        try
        {
            var history = await _service.LoadHistoryAsync();
            HistoryGrid.ItemsSource = history.OrderByDescending(x => x.CreatedUtc).ToList();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Quarantine history", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private async void Quarantine_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var selected = CandidatesGrid.SelectedItems.Cast<object>()
            .OfType<MediaCleanupCandidate>().ToList();
        if (selected.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select one or more unregistered files first.",
                "Smart Media Cleanup", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var answer = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Move {selected.Count} selected unregistered file(s) to the reversible quarantine?\n\n" +
            $"Total size: {FormatSize(selected.Sum(x => x.SizeBytes))}\n\n" +
            "Each file is copied and SHA-256 verified before its original is removed. " +
            "Registered catalog files are rejected by a second database check. " +
            "You can restore quarantined files from the history tab.",
            "Confirm quarantine", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        _busy = true;
        try
        {
            IsEnabled = false;
            var completed = 0;
            var failures = new List<string>();
            foreach (var candidate in selected)
            {
                try
                {
                    var progress = new Progress<string>(message =>
                        StatusText.Text = $"{completed + 1}/{selected.Count}: {message}");
                    await _service.QuarantineAsync(candidate, progress);
                    completed++;
                }
                catch (Exception ex)
                {
                    failures.Add($"{candidate.OriginalPath}: {ex.Message}");
                }
            }

            _busy = false;
            await LoadHistoryAsync();
            await ScanAsync();
            var summary = $"Quarantined {completed} of {selected.Count} file(s).";
            if (failures.Count > 0)
                summary += Environment.NewLine + Environment.NewLine +
                    string.Join(Environment.NewLine, failures.Take(8));
            MovieManager.Localization.LocalizedMessageBox.Show(summary, "Quarantine result", MessageBoxButton.OK,
                failures.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally
        {
            IsEnabled = true;
            _busy = false;
        }
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (HistoryGrid.SelectedItem is not MediaQuarantineEntry entry ||
            !string.Equals(entry.Status, "Quarantined", StringComparison.Ordinal))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a quarantined history entry first.",
                "Restore media", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var answer = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Restore this file to its original location?\n\n{entry.OriginalPath}\n\n" +
            "Restore will not overwrite an existing file and verifies SHA-256 before removing the quarantine copy.",
            "Confirm restore", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        _busy = true;
        try
        {
            IsEnabled = false;
            var progress = new Progress<string>(message => StatusText.Text = message);
            await _service.RestoreAsync(entry.OperationId, progress);
            _busy = false;
            await LoadHistoryAsync();
            await ScanAsync();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Restore completed. The original path has been restored and verified.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Restore media", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Restore failed. The quarantine copy was preserved where possible.");
        }
        finally
        {
            IsEnabled = true;
            _busy = false;
        }
    }

    private static string FormatSize(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024d / 1024 / 1024:0.00} GB"
        : bytes >= 1024L * 1024 ? $"{bytes / 1024d / 1024:0.0} MB" : $"{bytes:N0} B";
}
