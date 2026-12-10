using System.Windows;
using Microsoft.Win32;
using MovieManager.Desktop.Services;
using MovieManager.Localization;
using MovieManager.Modules.Settings.Services;
using MovieManager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using System.IO;

namespace MovieManager.Desktop.Views;

public partial class AdministrationDashboardWindow : Window
{
    private readonly BackupService _backups = new();
    private readonly AdministrationOperationsService _operations = new();

    public AdministrationDashboardWindow()
    {
        InitializeComponent();
        MovieManager.Localization.LocalizationRuntime.Localize(this);
        Loaded += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        try
        {
            var overview = await _operations.GetOverviewAsync();
            MoviesValue.Text = overview.Movies.ToString("N0");
            SeriesValue.Text = overview.Series.ToString("N0");
            ProfilesValue.Text = overview.Profiles.ToString("N0");
            FilesValue.Text = (overview.MovieFiles + overview.EpisodeFiles).ToString("N0");
            DatabaseValue.Text = overview.DatabaseBytes > 0
                ? $"{overview.DatabaseBytes / 1024d / 1024d:0.0} MB" : "Missing";
            BackupsGrid.ItemsSource = _backups.ListBackups();
            var schedule = await _operations.LoadScheduleAsync();
            AutoBackupCheck.IsChecked = schedule.Enabled;
            BackupTimeBox.Text = schedule.LocalTime;
            KeepCountBox.Text = schedule.KeepCount.ToString();
            BackupStatusText.Text = $"Backups: {overview.Backups} · Trusted enabled plugins: {overview.EnabledPlugins}/{overview.Plugins}\n" +
                $"Missing movie files: {overview.MissingMovieFiles} · Missing episode files: {overview.MissingEpisodeFiles}";
            FooterStatusText.Text = "Overview refreshed · " + DateTime.Now.ToString("g");
        }
        catch (Exception ex) { FooterStatusText.Text = "Could not load administration overview: " + ex.Message; }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void CreateBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var password = BackupPasswordBox.Password;
            var path = await _backups.CreateBackupAsync(string.IsNullOrWhiteSpace(password) ? null : password);
            await _backups.VerifyAsync(path, string.IsNullOrWhiteSpace(password) ? null : password);
            BackupStatusText.Text = "Backup created and SQLite integrity verified: " + Path.GetFileName(path);
            await RefreshAsync();
        }
        catch (Exception ex) { BackupStatusText.Text = "Backup failed: " + ex.Message; }
    }

    private async void VerifyBackup_Click(object sender, RoutedEventArgs e)
    {
        if (BackupsGrid.SelectedItem is not BackupInfo backup)
        { BackupStatusText.Text = "Select a backup first."; return; }
        try
        {
            var password = BackupPasswordBox.Password;
            await _backups.VerifyAsync(backup.FilePath, backup.FilePath.EndsWith(".mmbak", StringComparison.OrdinalIgnoreCase) ? password : null);
            BackupStatusText.Text = "Backup verification passed: " + backup.FileName;
        }
        catch (Exception ex) { BackupStatusText.Text = "Backup verification failed: " + ex.Message; }
    }

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (BackupsGrid.SelectedItem is not BackupInfo backup)
        { BackupStatusText.Text = "Select a backup first."; return; }
        var confirm = MessageBox.Show(this,
            "Restoring replaces the current database. A safety backup will be created first. Continue?",
            "Confirm database restore", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;
        try
        {
            var password = BackupPasswordBox.Password;
            await _backups.RestoreAsync(backup.FilePath,
                backup.FilePath.EndsWith(".mmbak", StringComparison.OrdinalIgnoreCase) ? password : null,
                restoreAssets: true, createSafetyBackup: true);
            BackupStatusText.Text = "Restore completed. Restart MovieManager before continuing.";
            FooterStatusText.Text = "Database restored; restart the application.";
        }
        catch (Exception ex) { BackupStatusText.Text = "Restore failed: " + ex.Message; }
    }

    private async void SaveSchedule_Click(object sender, RoutedEventArgs e)
    {
        if (!TimeOnly.TryParse(BackupTimeBox.Text, out var time) ||
            !int.TryParse(KeepCountBox.Text, out var keep) || keep is < 1 or > 100)
        {
            BackupStatusText.Text = "Enter a valid time (HH:mm) and retention count (1–100).";
            return;
        }
        try
        {
            var existing = await _operations.LoadScheduleAsync();
            existing.Enabled = AutoBackupCheck.IsChecked == true;
            existing.LocalTime = time.ToString("HH:mm");
            existing.KeepCount = keep;
            await _operations.SaveScheduleAsync(existing);
            BackupStatusText.Text = existing.Enabled
                ? $"Automatic daily backup enabled at {existing.LocalTime}; keeping {existing.KeepCount} backups."
                : "Automatic backup schedule disabled.";
        }
        catch (Exception ex) { BackupStatusText.Text = "Could not save backup schedule: " + ex.Message; }
    }

    private async void RunDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        DiagnosticsText.Text = "Running SQLite integrity and foreign-key checks…";
        try
        {
            DiagnosticsText.Text = await _operations.RunDatabaseDiagnosticsAsync();
            var overview = await _operations.GetOverviewAsync();
            DiagnosticsText.Text += $"\n\nFile audit:\nMissing movie files: {overview.MissingMovieFiles}\nMissing episode files: {overview.MissingEpisodeFiles}";
        }
        catch (Exception ex) { DiagnosticsText.Text = "Diagnostics failed: " + ex.Message; }
    }

    private void MovieFileHealth_Click(object sender, RoutedEventArgs e) =>
        new MovieManager.Modules.Movies.Views.MovieLibraryHealthWindow { Owner = this }.ShowDialog();

    private void SeriesFileHealth_Click(object sender, RoutedEventArgs e) =>
        new MovieManager.Modules.Series.Views.SeriesLibraryHealthWindow { Owner = this }.ShowDialog();

    private async void DiscoverPlugins_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var plugins = await new PluginCatalogService().DiscoverAsync();
            DiagnosticsText.Text = plugins.Count == 0 ? "No plugins discovered." :
                string.Join(Environment.NewLine, plugins.Select(x =>
                    $"{x.Name} · {x.Version}\nID: {x.Id}\nTrusted: {x.IsTrusted} · Enabled: {x.IsEnabled}\nSHA-256: {x.Sha256}"));
            DiagnosticsText.Text += "\n\nSecurity: plugins are discovered but never executed automatically.";
            await RefreshAsync();
        }
        catch (Exception ex) { DiagnosticsText.Text = "Plugin discovery failed: " + ex.Message; }
    }
}
