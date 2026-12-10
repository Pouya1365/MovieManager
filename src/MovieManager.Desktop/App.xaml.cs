using System.Windows;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Settings.Services;
using MovieManager.Modules.Profiles.Services;
using Microsoft.EntityFrameworkCore;
using MovieManager.Desktop.Services;
using MovieManager.Modules.Profiles.Views;
using MovieManager.Localization;

namespace MovieManager.Desktop;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var settings = await new SettingsService().LoadAsync();
            LocalizationService.Current.SetLanguage(settings.Language);
            MovieManager.Themes.AdvancedAppearance.Configure(settings.AdvancedAppearancePresets, settings.EnableAnimations);
            LocalizationRuntime.Initialize(this);
            DatabaseBootstrapper.ConfigureDataDirectory(settings.DataDirectory);
            await DatabaseBootstrapper.InitializeAsync();
            var profileSecurityRows = await new GovernanceService().GetProfilesAsync();
            var enabledProfile = profileSecurityRows.FirstOrDefault(x => x.IsEnabled && x.Role == "Administrator") ?? profileSecurityRows.FirstOrDefault(x => x.IsEnabled);
            if (enabledProfile is null) throw new InvalidOperationException("No enabled profile is available. Restore or enable a profile from a backup.");
            await using (var profileDb = DatabaseBootstrapper.CreateContext())
            {
                var initialProfile = await profileDb.UserProfiles.FirstOrDefaultAsync(x => x.Id == enabledProfile.ProfileId);
                ActiveProfileContext.Set(initialProfile);
            }
            if (ActiveProfileContext.Current is { } activeProfile && enabledProfile.HasPin)
            {
                var prompt = new ProfilePinPromptWindow(activeProfile.Id, activeProfile.DisplayName);
                if (prompt.ShowDialog() != true) { Shutdown(0); return; }
            }
            else if (ActiveProfileContext.Current is { } unlockedProfile)
            {
                ProfileUnlockContext.MarkUnlocked(unlockedProfile.Id);
            }

            if (settings.AutomaticBackupEnabled &&
                (!settings.LastAutomaticBackupUtc.HasValue ||
                 DateTime.UtcNow - settings.LastAutomaticBackupUtc.Value >= TimeSpan.FromDays(
                     Math.Clamp(settings.AutomaticBackupIntervalDays, 1, 365))))
            {
                var backupService = new MovieManager.Modules.Settings.Services.BackupService();
                await backupService.CreateBackupAsync();
                backupService.PruneOldBackups(settings.BackupRetentionCount);
                settings.LastAutomaticBackupUtc = DateTime.UtcNow;
                await new SettingsService().SaveAsync(settings);
            }

            // Weekly non-destructive maintenance audit. It only checks database integrity and
            // media path existence; it never deletes, moves, renames or rewrites media files.
            try
            {
                await using var maintenanceDb = DatabaseBootstrapper.CreateContext();
                var lastMaintenance = await maintenanceDb.MaintenanceRuns
                    .Where(x => x.JobKey == "SafeLibraryAudit")
                    .OrderByDescending(x => x.StartedUtc)
                    .Select(x => (DateTime?)x.StartedUtc)
                    .FirstOrDefaultAsync();
                if (!lastMaintenance.HasValue || DateTime.UtcNow - lastMaintenance.Value >= TimeSpan.FromDays(7))
                    await new CinemaEcosystemService().RunSafeMaintenanceAsync();
            }
            catch (Exception maintenanceError)
            {
                System.Diagnostics.Debug.WriteLine($"Scheduled maintenance skipped: {maintenanceError.Message}");
            }

            MovieManager.Modules.Metadata.Services.MoviePostSaveActions.AnalyzeMovieAsync =
                MovieAutomaticProcessingService.AnalyzeAsync;
            MovieManager.Modules.Metadata.Services.MoviePostSaveActions.CaptureBaselinesAsync =
                MovieAutomaticProcessingService.CaptureBaselinesAsync;

            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show($"Startup failed:\\n{ex.Message}", "Movie Manager",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(-1);
        }
    }
}
