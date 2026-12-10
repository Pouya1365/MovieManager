using MovieManager.Themes;
using System.Windows.Threading;
using System.IO;
using System.Windows.Media;
using System.Windows;
using MovieManager.Modules.Movies.Views;
using MovieManager.Modules.People.Views;
using MovieManager.Modules.Media.Views;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Metadata.Views;
using MovieManager.Modules.Series.Views;
using MovieManager.Modules.Profiles.Views;
using MovieManager.Modules.Profiles.Services;
using MovieManager.Localization;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Collections.Views;
using MovieManager.Modules.Statistics.Views;
using MovieManager.Modules.Settings.Views;
using MovieManager.Desktop.Views;
using MovieManager.Desktop.Services;
using System.Windows.Controls;

namespace MovieManager.Desktop;

public partial class MainWindow : Window
{
    private readonly SettingsView _settingsView = new();
    private readonly CinemaHubView _cinemaHubView = new();
    private readonly StatisticsView _statisticsView = new();
    private readonly CollectionsView _collectionsView = new();
    private readonly ProfilesView _profilesView = new();
    private readonly DiscoveryView _discoveryView = new();
    private readonly AdvancedSearchView _advancedSearchView = new();
    private readonly MovieCatalogView _moviesView = new();
    private readonly PeopleView _peopleView = new();
    private readonly MediaGalleryView _mediaView = new();
    private readonly MetadataView _metadataView = new();
    private readonly ImdbTop250View _imdbTop250View = new();
    private readonly MetadataReviewView _metadataReviewView = new();
    private readonly MediaScannerView _mediaScannerView = new();
    private readonly LibraryManagerView _libraryManagerView = new();
    private readonly SeriesCatalogView _seriesView = new();
    private readonly SeriesAiringScheduleView _seriesAiringView = new();
    private readonly CinemaWatchReminderMonitor _watchReminderMonitor = new();
    private readonly DispatcherTimer _automaticBackupTimer = new() { Interval = TimeSpan.FromMinutes(15) };
    private readonly AdministrationOperationsService _administrationOperations = new();

    private void NormalizeNavigationButtons()
    {
        foreach (var button in FindVisualButtons(this))
        {
            if (button.Content is string label)
            {
                button.Content = new System.Windows.Controls.TextBlock
                {
                    Text = label, TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.None
                };
            }
            button.MinHeight = 40;
            button.Height = double.NaN;
            button.Margin = new Thickness(0, 2, 0, 2);
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.VerticalContentAlignment = VerticalAlignment.Center;
        }
    }

    private static IEnumerable<System.Windows.Controls.Button> FindVisualButtons(DependencyObject parent)
    {
        if (parent is not System.Windows.Media.Visual) yield break;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is System.Windows.Controls.Button button) yield return button;
            foreach (var nested in FindVisualButtons(child)) yield return nested;
        }
    }

    public MainWindow()
    {
        InitializeComponent();
        NormalizeNavigationButtons();
        PlaybackSessionHub.SessionChanged += PlaybackSessionChanged;
        Closed += (_, _) => PlaybackSessionHub.SessionChanged -= PlaybackSessionChanged;
        UpdateGlobalPlaybackBar();
        _watchReminderMonitor.Start();
        Closed += (_, _) => _watchReminderMonitor.Dispose();
        _automaticBackupTimer.Tick += async (_, _) => await RunAutomaticBackupCheckAsync();
        _automaticBackupTimer.Start();
        _ = RunAutomaticBackupCheckAsync();
        Closed += (_, _) => _automaticBackupTimer.Stop();
        ActiveProfileContext.Changed += ApplyProfilePreferences;
        _cinemaHubView.NavigationRequested += CinemaHub_NavigationRequested;
        _ = ApplyStartupSettingsAsync();
        ShowModule(_cinemaHubView, CinemaHubNavButton);
    }

    private async Task RunAutomaticBackupCheckAsync()
    {
        try { await _administrationOperations.RunScheduledBackupIfDueAsync(DateTime.Now); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Automatic backup check failed: {ex}"); }
    }


    private async void BackupCenterNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Settings")) return;
        new BackupCenterWindow { Owner = this }.ShowDialog();
    }

    private async void SyncCenterNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Settings")) return;
        new SyncCenterWindow { Owner = this }.ShowDialog();
    }

    private async void AdministrationDashboardNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Security")) return;
        new AdministrationDashboardWindow { Owner = this }.ShowDialog();
    }

    private void PlaybackSessionChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(UpdateGlobalPlaybackBar));
            return;
        }
        UpdateGlobalPlaybackBar();
    }

    private void UpdateGlobalPlaybackBar()
    {
        var active = PlaybackSessionHub.HasActiveSession;
        GlobalPlaybackBar.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        GlobalPlaybackPreviousButton.IsEnabled = active && PlaybackSessionHub.CanGoPrevious;
        GlobalPlaybackNextButton.IsEnabled = active && PlaybackSessionHub.CanGoNext;
        GlobalPlaybackTitle.Text = active
            ? string.Format(LocalizationService.Current.TranslateText("Now playing: {0}"), PlaybackSessionHub.ActiveTitle)
            : LocalizationService.Current.TranslateText("No active playback");
    }

    private async void GlobalPlaybackPause_Click(object sender, RoutedEventArgs e)
    {
        try { await PlaybackSessionHub.TogglePauseAsync(); }
        catch (Exception ex)
        {
            LocalizedMessageBox.Show(ex.Message, "Playback controls", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void GlobalPlaybackPrevious_Click(object sender, RoutedEventArgs e)
    {
        try { await PlaybackSessionHub.PreviousAsync(); }
        catch (Exception ex) { LocalizedMessageBox.Show(ex.Message, "Playback controls", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async void GlobalPlaybackNext_Click(object sender, RoutedEventArgs e)
    {
        try { await PlaybackSessionHub.NextAsync(); }
        catch (Exception ex) { LocalizedMessageBox.Show(ex.Message, "Playback controls", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void GlobalPlaybackClose_Click(object sender, RoutedEventArgs e) =>
        PlaybackSessionHub.CloseActive();

    public void ApplyUserLayout(string layout, string density = "Standard")
    {
        AdvancedAppearance.BeforeShellLayout(this);
        var sidebarOnRight = string.Equals(layout, "SidebarRight", StringComparison.OrdinalIgnoreCase);
        if (sidebarOnRight)
        {
            SidebarColumn.Width = new GridLength(1, GridUnitType.Star);
            WorkspaceColumn.Width = new GridLength(230);
            Grid.SetColumn(WorkspaceBorder, 0);
            Grid.SetColumn(SidebarBorder, 1);
        }
        else
        {
            SidebarColumn.Width = new GridLength(230);
            WorkspaceColumn.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(SidebarBorder, 0);
            Grid.SetColumn(WorkspaceBorder, 1);
        }

        var (height, verticalMargin, sidebarWidth) = density switch
        {
            "Compact" => (34d, 1d, 210d),
            "Comfortable" => (48d, 4d, 250d),
            _ => (40d, 2d, 230d)
        };
        var sidebarWidthValue = new GridLength(sidebarWidth);
        if (sidebarOnRight) WorkspaceColumn.Width = sidebarWidthValue;
        else SidebarColumn.Width = sidebarWidthValue;

        foreach (var button in FindVisualButtons(SidebarBorder))
        {
            button.MinHeight = height;
            button.Margin = new Thickness(0, verticalMargin, 0, verticalMargin);
            button.Padding = density == "Compact" ? new Thickness(9, 5, 9, 5)
                : density == "Comfortable" ? new Thickness(14, 11, 14, 11)
                : new Thickness(12, 8, 12, 8);
        }
        AdvancedAppearance.RefreshShell(this);
    }

    private async Task ApplyStartupSettingsAsync()
    {
        var settings = await new MovieManager.Modules.Settings.Services.SettingsService().LoadAsync();
        var requestedFont = settings.FontFamily;
        var installedFont = System.Windows.Media.Fonts.SystemFontFamilies.Any(font =>
            string.Equals(font.Source, requestedFont, StringComparison.OrdinalIgnoreCase));
        FontFamily = new System.Windows.Media.FontFamily(installedFont ? requestedFont : "Tahoma");
        FontSize = settings.FontSize;
        Application.Current.Resources["AppFontFamily"] = FontFamily;
        ApplyUserLayout(settings.AppLayout, settings.AppDensity);
        if (settings.StartMaximized) WindowState = WindowState.Maximized;
        var themeDictionary = Application.Current.Resources.MergedDictionaries
            .FirstOrDefault(x => x.Contains("AppBackground"));
        if (themeDictionary is not null)
        {
            if (settings.Theme == "Custom")
            {
                var safeName = string.Concat(settings.CustomThemeName.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));
                var customPath = Path.Combine(DatabaseBootstrapper.DataDirectory, "Themes", safeName + ".xaml");
                if (File.Exists(customPath)) themeDictionary.Source = new Uri(customPath, UriKind.Absolute);
            }
            else
            {
                var safeTheme = ThemeCatalog.ResolveId(settings.Theme);
                themeDictionary.Source = new Uri($"/MovieManager.Themes;component/Themes/{safeTheme}.xaml", UriKind.Relative);
            }
        }
        ThemeCatalog.ClearDesignPalette();
        if (settings.UseDesignPalette) ApplyDesignStyleResources(settings.DesignStyle);
        LocalizationService.Current.SetLanguage(settings.Language);
    }

    private static void ApplyDesignStyleResources(string style)
    {
        var palette = style switch
        {
            "RetroCinema" => new[] { "#1A1410", "#261B14", "#34261B", "#493528", "#6A4A35", "#F7E9D2", "#CDB89A", "#D99A4E", "#D99A4E" },
            "CyberpunkNeon" => new[] { "#090B18", "#11162B", "#1A2240", "#26345C", "#3E5285", "#F0F4FF", "#A8B5D8", "#FF3EA5", "#FF3EA5" },
            "OceanGlass" => new[] { "#071722", "#0B2433", "#103347", "#19465C", "#2D657C", "#E8F8FF", "#A9C9D8", "#43D9C5", "#43D9C5" },
            "NordicLight" => new[] { "#E9EEF2", "#F5F7F9", "#FFFFFF", "#E8EDF2", "#C5D0D9", "#202A33", "#657481", "#477D91", "#477D91" },
            "WarmPaper" => new[] { "#F2EBDD", "#FAF5EA", "#FFFDF7", "#EFE6D6", "#D7C8B2", "#30271F", "#76695B", "#A85E3D", "#A85E3D" },
            "ForestNight" => new[] { "#0D1713", "#13231B", "#1B3025", "#294333", "#3B5C48", "#EDF7EF", "#B2C9B8", "#77C58A", "#77C58A" },
            "MonochromePro" => new[] { "#111315", "#191C1F", "#24282C", "#30363B", "#485158", "#F4F6F7", "#ADB6BC", "#DCE3E7", "#DCE3E7" },
            "SunsetCinema" => new[] { "#1B1118", "#291923", "#392331", "#513040", "#714253", "#FFF0E8", "#D8B9B2", "#FF946B", "#FF946B" },
            "ModernStreaming" => new[] { "#101014", "#17171E", "#22222B", "#30303B", "#41414E", "#F7F7FA", "#B9BAC5", "#E50914", "#E50914" },
            "AppleMinimal" => new[] { "#101114", "#17191E", "#202329", "#2B3038", "#3B424C", "#F5F6F8", "#B9C0CA", "#8FA9FF", "#8FA9FF" },
            "ProfessionalStudio" => new[] { "#151B22", "#1B2530", "#222F3B", "#2B3A48", "#435363", "#F0F4F8", "#AAB8C5", "#42A5F5", "#42A5F5" },
            _ => new[] { "#111014", "#1A171D", "#25212A", "#342B38", "#514253", "#F8F3FA", "#C5B8C9", "#D6AE65", "#D6AE65" }
        };
        var keys = new[] { "AppBackground", "SidebarBackground", "Surface", "SurfaceHover", "BorderColor", "TextPrimary", "TextSecondary", "AccentBrush", "AccentSoftBrush" };
        for (var i = 0; i < keys.Length; i++)
        {
            var color = (Color)ColorConverter.ConvertFromString(palette[i]);
            Application.Current.Resources[keys[i]] =
                new SolidColorBrush(color) { Opacity = i == 8 ? 0.18 : 1.0 };
        }
    }

    private void CinemaHubNav_Click(object sender, RoutedEventArgs e) =>
        ShowModule(_cinemaHubView, CinemaHubNavButton);

    public void OpenCinemaDashboard() => ShowModule(_cinemaHubView, CinemaHubNavButton);

    private async void OpenGlobalQueue_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Discover")) return;
        var window = new GlobalPlaybackQueueWindow { Owner = this };
        window.Show();
    }

    private async void OpenCinemaCalendar_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Series")) return;
        var window = new CinemaCalendarWindow { Owner = this };
        window.Show();
    }

    private async void OpenWatchAnalytics_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Statistics")) return;
        var window = new AdvancedWatchAnalyticsWindow { Owner = this };
        window.Show();
    }

    private async void OpenCinemaRecommendations_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Discover")) return;
        var window = new CinemaRecommendationStudioWindow { Owner = this };
        window.Show();
    }

    private async void CinemaCommandCenterNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Discover")) return;
        var window = new CinemaCommandCenterWindow { Owner = this };
        window.ShowDialog();
    }

    private async void CinemaCopilotNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Discover")) return;
        var window = new CinemaCopilotWindow { Owner = this };
        window.ShowDialog();
    }

    private async void CinemaHub_NavigationRequested(string destination)
    {
        switch (destination)
        {
            case "Movies": if (await EnsurePermissionAsync("Movies")) ShowModule(_moviesView, MoviesNavButton); break;
            case "Discover": if (await EnsurePermissionAsync("Discover")) ShowModule(_discoveryView, DiscoverNavButton); break;
            case "Statistics": if (await EnsurePermissionAsync("Statistics")) ShowModule(_statisticsView, StatisticsNavButton); break;
            case "Airing": if (await EnsurePermissionAsync("Series")) ShowModule(_seriesAiringView, SeriesAiringNavButton); break;
            case "Missing": if (await EnsurePermissionAsync("PersonalArchive")) new SmartMissingMediaWindow { Owner = this }.ShowDialog(); break;
            case "MultiDrive": if (await EnsurePermissionAsync("PersonalArchive")) new MultiDriveIntelligenceWindow { Owner = this }.ShowDialog(); break;
            case "Storage": if (await EnsurePermissionAsync("PersonalArchive")) new StorageDashboardWindow { Owner = this }.ShowDialog(); break;
            case "Quality": if (await EnsurePermissionAsync("PersonalArchive")) new MediaQualityWindow { Owner = this }.ShowDialog(); break;
            case "Subtitles": if (await EnsurePermissionAsync("PersonalArchive")) new SubtitleManagerWindow { Owner = this }.ShowDialog(); break;
        }
    }

    private async void SettingsNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Settings")) return;
        ShowModule(_settingsView, SettingsNavButton);
    }

    private async void StatisticsNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Statistics")) return;
        ShowModule(_statisticsView, StatisticsNavButton);
    }

    private async void PlaylistStudioNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Collections")) return;
        var window = new CinemaPlaylistStudioWindow { Owner = this };
        window.ShowDialog();
    }

    private async void WatchSchedulerNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("PersonalArchive")) return;
        var window = new WatchSchedulerWindow { Owner = this };
        window.ShowDialog();
    }

    private async void CollectionsNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Collections")) return;
        ShowModule(_collectionsView, CollectionsNavButton);
    }

    private async void ProfilesNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Profiles")) return;
        ShowModule(_profilesView, ProfilesNavButton);
    }

    private async void DiscoverNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Discover")) return;
        ShowModule(_discoveryView, DiscoverNavButton);
    }

    private async void CinemaIntelligenceNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("CinemaArchive")) return;
        var window = new CinemaIntelligenceWindow { Owner = this };
        window.ShowDialog();
    }

    private async void CinemaUniverseExplorerNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("CinemaArchive")) return;
        var window = new CinemaUniverseExplorerWindow { Owner = this };
        window.ShowDialog();
    }

    private async void CinemaArchiveSuiteNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("CinemaArchive")) return;
        var window = new CinemaArchiveSuiteWindow { Owner = this };
        window.ShowDialog();
    }

    private async void PersonalArchiveNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("PersonalArchive")) return;
        var window = new PersonalArchiveWindow { Owner = this };
        window.ShowDialog();
    }

    private async void CinemaOperationsNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("PersonalArchive")) return;
        var window = new CinemaOperationsWindow { Owner = this };
        window.ShowDialog();
    }

    private async void SecurityCenterNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Security")) return;
        var window = new GovernanceCenterWindow { Owner = this };
        window.ShowDialog();
    }

    private async void CinemaEcosystemNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("CinemaEcosystem")) return;
        var window = new CinemaEcosystemWindow { Owner = this };
        window.ShowDialog();
    }

    private async Task<bool> EnsurePermissionAsync(string moduleKey, string action = "View")
    {
        var profileId = ActiveProfileContext.Current?.Id;
        var allowed = await new GovernanceService().CanAsync(profileId, moduleKey, action);
        if (!allowed)
            MovieManager.Localization.LocalizedMessageBox.Show("Your active profile does not have permission to open this section.", "Access denied", MessageBoxButton.OK, MessageBoxImage.Warning);
        return allowed;
    }

    private async void CinemaSemanticSearchNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Discover")) return;
        var window = new CinemaSemanticSearchWindow { Owner = this };
        window.ShowDialog();
    }

    private async void AdvancedSearchNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Movies")) return;
        ShowModule(_advancedSearchView, AdvancedSearchNavButton);
    }

    private async void MoviesNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Movies")) return;
        ShowModule(_moviesView, MoviesNavButton);
    }

    private async void PeopleNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("People")) return;
        ShowModule(_peopleView, PeopleNavButton);
    }

    private async void MediaNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("PersonalArchive")) return;
        ShowModule(_mediaView, MediaNavButton);
    }

    private async void MultiDriveNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("PersonalArchive")) return;
        var window = new MultiDriveIntelligenceWindow { Owner = this };
        window.ShowDialog();
    }

    private async void MissingMediaNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("PersonalArchive")) return;
        var window = new SmartMissingMediaWindow { Owner = this };
        window.ShowDialog();
    }

    private async void MediaQualityNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("PersonalArchive")) return;
        var window = new MediaQualityWindow { Owner = this };
        window.ShowDialog();
    }

    private async void MetadataNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Metadata")) return;
        ShowModule(_metadataView, MetadataNavButton);
    }

    private async void ImdbTop250Nav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Movies")) return;
        ShowModule(_imdbTop250View, ImdbTop250NavButton);
        await _imdbTop250View.LoadLibraryRanksAsync();
    }

    private async void MetadataReviewNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Metadata")) return;
        ShowModule(_metadataReviewView, MetadataReviewNavButton);
    }

    private async void MediaScannerNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("PersonalArchive")) return;
        ShowModule(_mediaScannerView, MediaScannerNavButton);
    }

    private async void LibraryManagerNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("PersonalArchive")) return;
        ShowModule(_libraryManagerView, LibraryManagerNavButton);
    }

    private async void SubtitleManagerNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("PersonalArchive")) return;
        var window = new SubtitleManagerWindow { Owner = this };
        window.ShowDialog();
    }

    private async void SubtitleAutomationNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("PersonalArchive")) return;
        var window = new SubtitleAutomationWindow { Owner = this };
        window.ShowDialog();
    }

    private async void SeriesNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Series")) return;
        ShowModule(_seriesView, SeriesNavButton);
    }

    private async void SeriesAiringNav_Click(object sender, RoutedEventArgs e)
    {
        if (!await EnsurePermissionAsync("Series")) return;
        ShowModule(_seriesAiringView, SeriesAiringNavButton);
    }

    private void ApplyProfilePreferences(MovieManager.Core.Entities.UserProfile? profile)
    {
        if (profile is null) return;
        _ = _watchReminderMonitor.CheckNowAsync();
        LocalizationService.Current.SetLanguage(profile.PreferredLanguage);
        var profileTheme = profile.PreferredTheme ?? "CinemaNoir";
        var themeDictionary = Application.Current.Resources.MergedDictionaries
            .FirstOrDefault(x => x.Contains("AppBackground"));
        if (themeDictionary is null) return;

        var safeProfileTheme = ThemeCatalog.ResolveId(profileTheme, "CinemaNoir");
        ThemeCatalog.ClearDesignPalette();
        themeDictionary.Source = new Uri($"/MovieManager.Themes;component/Themes/{safeProfileTheme}.xaml", UriKind.Relative);
    }

    private void ShowModule(object view, System.Windows.Controls.Button activeButton)
    {
        ModuleHost.Content = view;
        AdvancedAppearance.AnimateModule(view as FrameworkElement);
        foreach (var button in new[] { CinemaHubNavButton, CinemaCopilotNavButton, CinemaCommandCenterNavButton, GlobalQueueNavButton, CinemaCalendarNavButton, WatchAnalyticsNavButton, CinemaRecommendationsNavButton, SettingsNavButton, StatisticsNavButton, CollectionsNavButton, PlaylistStudioNavButton, ProfilesNavButton, DiscoverNavButton, CinemaIntelligenceNavButton, CinemaUniverseExplorerNavButton, CinemaArchiveSuiteNavButton, PersonalArchiveNavButton, SecurityCenterNavButton, CinemaSemanticSearchNavButton, AdvancedSearchNavButton, MoviesNavButton, PeopleNavButton, MediaNavButton, MetadataNavButton, ImdbTop250NavButton, MetadataReviewNavButton, MediaScannerNavButton, LibraryManagerNavButton, MultiDriveNavButton, MissingMediaNavButton, MediaQualityNavButton, SeriesNavButton, SeriesAiringNavButton, WatchSchedulerNavButton, SubtitleManagerNavButton, SubtitleAutomationNavButton })
        {
            if (ReferenceEquals(button, activeButton)) button.SetResourceReference(Control.BackgroundProperty, "Surface");
            else button.Background = System.Windows.Media.Brushes.Transparent;
            button.SetResourceReference(Control.ForegroundProperty, ReferenceEquals(button, activeButton) ? "TextPrimary" : "TextSecondary");
        }
    }
}
