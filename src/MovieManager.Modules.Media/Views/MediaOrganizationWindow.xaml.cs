using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class MediaOrganizationWindow : Window
{
    private readonly MediaOrganizationService _service = new();
    private IReadOnlyList<MediaOrganizationItem> _items = [];
    private readonly Dictionary<string, MediaOrganizationPlan> _plans = new(StringComparer.OrdinalIgnoreCase);
    private bool _busy;

    public MediaOrganizationWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            await ScanAsync();
            await LoadHistoryAsync();
        };
    }

    private static string Key(MediaOrganizationItem item) => $"{item.MediaKind}:{item.FileId}";

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose organized media root", Multiselect = false };
        if (dialog.ShowDialog(this) == true) RootBox.Text = dialog.FolderName;
    }

    private async Task ScanAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Loading registered movie and episode files…");
            var report = await _service.ScanAsync();
            _items = report.Items;
            _plans.Clear();
            ItemsGrid.ItemsSource = _items;
            SummaryText.Text = $"Registered files: {_items.Count:N0} · Ready: {report.ReadyCount:N0} · " +
                $"Missing: {report.MissingCount:N0} · Linked external subtitles: {_items.Sum(x => x.SubtitleCount):N0}";
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Catalog scan complete. No files were changed.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Media organization", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Catalog scan failed.");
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
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Organization history", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();
    private async void History_Click(object sender, RoutedEventArgs e) => await LoadHistoryAsync();

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (!Path.IsPathFullyQualified(RootBox.Text))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Choose an absolute destination root first.",
                "Organization preview", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var selected = ItemsGrid.SelectedItems.Cast<object>()
            .OfType<MediaOrganizationItem>().ToList();
        if (selected.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select one or more catalog files first.",
                "Organization preview", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _busy = true;
        try
        {
            IsEnabled = false;
            _plans.Clear();
            var failures = new List<string>();
            foreach (var item in selected)
            {
                try
                {
                    var plan = await _service.CreatePlanAsync(item, RootBox.Text);
                    _plans[Key(item)] = plan;
                    item.SuggestedPath = plan.DestinationPath;
                    item.Status = "Preview ready";
                }
                catch (Exception ex)
                {
                    item.SuggestedPath = "";
                    item.Status = "Review";
                    failures.Add($"{item.Title}: {ex.Message}");
                }
            }
            var destinationCollisions = _plans
                .SelectMany(pair => pair.Value.Files.Select(file => (Key: pair.Key, Path: file.DestinationPath)))
                .GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .SelectMany(group => group.Select(x => x.Key))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var sourceCollisions = _plans
                .SelectMany(pair => pair.Value.Files.Select(file => (Key: pair.Key, Path: file.OriginalPath)))
                .GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .SelectMany(group => group.Select(x => x.Key))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var key in destinationCollisions.Concat(sourceCollisions).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                _plans.Remove(key);
                var row = selected.FirstOrDefault(x => Key(x) == key);
                if (row is not null)
                {
                    row.Status = "Collision";
                    row.SuggestedPath = "Conflicts with another selected plan";
                    failures.Add($"{row.Title}: destination or linked subtitle path is shared by another selected item.");
                }
            }

            ItemsGrid.Items.Refresh();
            StatusText.Text = $"Preview created for {_plans.Count} conflict-free item(s). No files were changed.";
            if (failures.Count > 0)
                MovieManager.Localization.LocalizedMessageBox.Show(string.Join(Environment.NewLine, failures.Take(12)),
                    "Items requiring review", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsEnabled = true; _busy = false; }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var selected = ItemsGrid.SelectedItems.Cast<object>()
            .OfType<MediaOrganizationItem>()
            .Where(x => _plans.ContainsKey(Key(x))).ToList();
        if (selected.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Create a preview for selected rows before organizing them.",
                "Media organization", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var details = string.Join(Environment.NewLine, selected.Take(6).Select(x =>
            $"{x.Title}: {Path.GetFileName(x.SourcePath)} → {Path.GetFileName(x.SuggestedPath)}"));
        var answer = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Apply {selected.Count} organization plan(s)?\n\n{details}\n\n" +
            "Video and linked external subtitle files will be copied and SHA-256 verified. " +
            "Catalog paths are updated only after verification. Original files are removed only after the catalog update succeeds.",
            "Confirm media organization", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        _busy = true;
        try
        {
            IsEnabled = false;
            var completed = 0;
            var failures = new List<string>();
            foreach (var item in selected)
            {
                try
                {
                    var progress = new Progress<string>(message =>
                        StatusText.Text = $"{completed + 1}/{selected.Count}: {message}");
                    await _service.ApplyAsync(_plans[Key(item)], progress);
                    item.Status = "Organized";
                    completed++;
                }
                catch (Exception ex)
                {
                    item.Status = "Needs review";
                    failures.Add($"{item.Title}: {ex.Message}");
                }
            }

            _plans.Clear();
            ItemsGrid.Items.Refresh();
            await LoadHistoryAsync();
            var result = $"Organized {completed} of {selected.Count} selected item(s).";
            if (failures.Count > 0) result += Environment.NewLine + string.Join(Environment.NewLine, failures.Take(8));
            MovieManager.Localization.LocalizedMessageBox.Show(result, "Organization result", MessageBoxButton.OK,
                failures.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
            StatusText.Text = result;
        }
        finally { IsEnabled = true; _busy = false; }
    }

    private async void Rollback_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (HistoryGrid.SelectedItem is not MediaOrganizationHistoryEntry entry ||
            entry.Status is not ("Completed" or "NeedsReview"))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a completed or needs-review operation first.",
                "Rollback organization", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var answer = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Roll back organization for {entry.Title}?\n\n" +
            "Rollback verifies every organized file, refuses to overwrite occupied original paths, " +
            "and restores the catalog and linked subtitle paths.",
            "Confirm rollback", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        _busy = true;
        try
        {
            IsEnabled = false;
            var progress = new Progress<string>(message => StatusText.Text = message);
            var result = await _service.RollbackAsync(entry.OperationId, progress);
            await LoadHistoryAsync();
            StatusText.Text = result.Status == "RolledBack"
                ? "Rollback completed; original paths restored."
                : "Rollback requires review: " + result.Error;
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Rollback organization", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Rollback failed. Review history and both paths before retrying.");
        }
        finally { IsEnabled = true; _busy = false; }
    }
}
