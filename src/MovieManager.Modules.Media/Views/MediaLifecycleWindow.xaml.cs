using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class MediaLifecycleWindow : Window
{
    private readonly MediaLifecycleService _service = new();
    private MediaLifecyclePlan? _plan;

    public MediaLifecycleWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadSettingsAsync();
    }

    private async Task LoadSettingsAsync()
    {
        try
        {
            var policy = await _service.LoadPolicyAsync();
            var roots = await _service.GetStorageRootsAsync();
            StatusText.Text = $"Loaded policy. {roots.Count} enabled storage root(s) found. Age is based on indexed/imported time.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not load lifecycle settings: ") + ex.Message;
        }
    }

    private async void BuildPlan_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Building lifecycle plan…");
            var policy = await _service.LoadPolicyAsync();
            var progress = new Progress<string>(message => StatusText.Text = message);
            _plan = await _service.BuildPlanAsync(policy, progress);
            LifecycleGrid.ItemsSource = _plan.Rows;
            HotCountText.Text = _plan.HotCount.ToString("N0");
            WarmCountText.Text = _plan.WarmCount.ToString("N0");
            ColdCountText.Text = _plan.ColdCount.ToString("N0");
            ArchiveCountText.Text = $"{_plan.ArchiveCandidateCount:N0} · {FormatSize(_plan.ArchiveCandidateBytes)}";
            StatusText.Text = $"Plan generated at {_plan.GeneratedUtc.ToLocalTime():g}. No media files or catalog records were changed.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Build lifecycle plan",
                MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Lifecycle planning failed: ") + ex.Message;
        }
        finally { IsEnabled = true; }
    }

    private void ExportJson_Click(object sender, RoutedEventArgs e)
    {
        if (_plan is null)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Build a lifecycle plan before exporting.", "Lifecycle manager",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export media lifecycle plan",
            Filter = "JSON files|*.json",
            FileName = $"movie-manager-lifecycle-{DateTime.Now:yyyyMMdd-HHmm}.json",
            AddExtension = true,
            DefaultExt = ".json"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            File.WriteAllText(dialog.FileName,
                JsonSerializer.Serialize(_plan, new JsonSerializerOptions { WriteIndented = true }));
            StatusText.Text = $"Lifecycle plan exported to {dialog.FileName}";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Export lifecycle plan",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string FormatSize(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024d / 1024 / 1024:0.00} GB"
        : bytes >= 1024L * 1024 ? $"{bytes / 1024d / 1024:0.0} MB" : $"{bytes:N0} B";
}
