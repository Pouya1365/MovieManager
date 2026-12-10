using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Profiles.Services;
using MovieManager.Modules.Profiles.Models;


namespace MovieManager.Modules.Profiles.Views;

public partial class ProfilesView : UserControl
{
    private readonly ProfileManagementService _service = new();
    private readonly ProfileWatchDashboardService _watchService = new();
    private bool _loading;
    private int _editingProfileId;

    public ProfilesView()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadProfilesAsync();
    }

    private async Task LoadProfilesAsync(int? selectId = null)
    {
        try
        {
            _loading = true;
            var profiles = await _service.GetProfilesAsync();
            ProfilesList.ItemsSource = profiles;
            ProfilesList.SelectedItem = profiles.FirstOrDefault(x => x.Id == selectId)
                ?? profiles.FirstOrDefault();
            if (ProfilesList.SelectedItem is UserProfile profile)
                await ActivateProfileAsync(profile);
            else
                ClearEditor();
        }
        catch (Exception ex) { ShowError(ex); }
        finally { _loading = false; }
    }

    private void LoadEditor(UserProfile profile)
    {
        _editingProfileId = profile.Id;
        ActiveProfileContext.Set(profile);
        NameBox.Text = profile.DisplayName;
        AvatarPathBox.Text = profile.AvatarPath ?? "";
        SelectTag(LanguageBox, profile.PreferredLanguage, "fa");
        SelectTag(ThemeBox, profile.PreferredTheme, "Dark");
        _ = LoadFavoritesAsync(profile.Id);
        _ = LoadWatchDashboardAsync(profile.Id);
    }

    private void ClearEditor()
    {
        _editingProfileId = 0;
        NameBox.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("");
        AvatarPathBox.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("");
        SelectTag(LanguageBox, "fa", "fa");
        SelectTag(ThemeBox, "Dark", "Dark");
        FavoritesGrid.ItemsSource = null;
        ContinueWatchingGrid.ItemsSource = null;
        SeriesProgressGrid.ItemsSource = null;
        WatchHistoryGrid.ItemsSource = null;
        WatchSummaryText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Save or select a profile to view its watch activity.");
    }

    private static void SelectTag(ComboBox box, string value, string fallback)
    {
        box.SelectedItem = box.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(x => string.Equals(x.Tag?.ToString(), value, StringComparison.OrdinalIgnoreCase))
            ?? box.Items.Cast<ComboBoxItem>().First(x => x.Tag?.ToString() == fallback);
    }

    private async Task LoadFavoritesAsync(int profileId)
    {
        FavoritesGrid.ItemsSource = await _service.GetFavoritesAsync(profileId);
    }

    private async Task LoadWatchDashboardAsync(int profileId)
    {
        try
        {
            var dashboard = await _watchService.GetDashboardAsync(profileId);
            var summary = dashboard.Summary;
            WatchSummaryText.Text =
                $"Movies watched: {summary.MoviesWatched}   ·   Episodes watched: {summary.EpisodesWatched}   ·   " +
                $"Continue watching: {summary.InProgress}   ·   Series in progress: {summary.SeriesInProgress}   ·   " +
                $"History entries: {summary.HistoryEntries}   ·   Tracked watch time: {summary.TotalWatchHours:0.0} hours";
            ContinueWatchingGrid.ItemsSource = dashboard.ContinueWatching;
            SeriesProgressGrid.ItemsSource = dashboard.SeriesProgress;
            WatchHistoryGrid.ItemsSource = dashboard.History;
        }
        catch (Exception ex)
        {
            WatchSummaryText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not load watch dashboard: ") + ex.Message;
        }
    }

    private async void RefreshDashboard_Click(object sender, RoutedEventArgs e)
    {
        if (_editingProfileId > 0)
            await LoadWatchDashboardAsync(_editingProfileId);
    }

    private async Task SetDashboardSelectionAsync(bool watched)
    {
        if (_editingProfileId <= 0 ||
            ContinueWatchingGrid.SelectedItem is not WatchDashboardRow row) return;
        try
        {
            await _watchService.SetWatchedAsync(_editingProfileId, row.CatalogType,
                row.CatalogItemId, watched);
            await LoadWatchDashboardAsync(_editingProfileId);
            StatusText.Text = watched ? "Item marked as watched for this profile."
                : "Item marked as unwatched for this profile.";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void DashboardMarkWatched_Click(object sender, RoutedEventArgs e) =>
        await SetDashboardSelectionAsync(true);

    private async void DashboardMarkUnwatched_Click(object sender, RoutedEventArgs e) =>
        await SetDashboardSelectionAsync(false);

    private async void ClearWatchHistory_Click(object sender, RoutedEventArgs e)
    {
        if (_editingProfileId <= 0) return;
        if (MovieManager.Localization.LocalizedMessageBox.Show(
            "Clear this profile's watch history entries? Watched status and resume progress will be kept.",
            "Clear watch history", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        try
        {
            await _watchService.ClearHistoryAsync(_editingProfileId);
            await LoadWatchDashboardAsync(_editingProfileId);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Watch history entries cleared. Watch status and resume progress were kept.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Profiles_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ProfilesList.SelectedItem is not UserProfile profile) return;
        await ActivateProfileAsync(profile);
    }

    private async Task ActivateProfileAsync(UserProfile profile)
    {
        try
        {
            var access = new ProfileAccessService();
            if (!await access.IsEnabledAsync(profile.Id)) throw new UnauthorizedAccessException("This profile is disabled.");
            if (await access.HasPinAsync(profile.Id) && !ProfileUnlockContext.IsUnlocked(profile.Id))
            {
                var prompt = new ProfilePinPromptWindow(profile.Id, profile.DisplayName) { Owner = Window.GetWindow(this) };
                if (prompt.ShowDialog() != true)
                {
                    var previous = ProfilesList.Items.Cast<UserProfile>().FirstOrDefault(x => x.Id == _editingProfileId);
                    _loading = true; ProfilesList.SelectedItem = previous; _loading = false;
                    return;
                }
            }
            LoadEditor(profile);
            var isAdmin = await access.IsAdministratorAsync(profile.Id);
            NewProfileButton.IsEnabled = isAdmin;
            DeleteProfileButton.IsEnabled = isAdmin;
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Profile access", MessageBoxButton.OK, MessageBoxImage.Warning);
            var previous = ProfilesList.Items.Cast<UserProfile>().FirstOrDefault(x => x.Id == _editingProfileId);
            _loading = true; ProfilesList.SelectedItem = previous; _loading = false;
        }
    }

    private void NewProfile_Click(object sender, RoutedEventArgs e)
    {
        ProfilesList.SelectedItem = null;
        ClearEditor();
        NameBox.Focus();
        StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Enter the new profile details, then save.");
    }

    private async void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var profile = new UserProfile
            {
                Id = _editingProfileId,
                DisplayName = NameBox.Text,
                AvatarPath = string.IsNullOrWhiteSpace(AvatarPathBox.Text) ? null : AvatarPathBox.Text,
                PreferredLanguage = (LanguageBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "fa",
                PreferredTheme = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Dark"
            };
            var saved = await _service.SaveProfileAsync(profile);
            StatusText.Text = $"Saved profile: {saved.DisplayName}. Language/theme preferences are stored per profile.";
            await LoadProfilesAsync(saved.Id);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void BrowseAvatar_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose profile avatar",
            Filter = "Image files|*.png;*.jpg;*.jpeg;*.webp;*.bmp"
        };
        if (dialog.ShowDialog() != true) return;

        var folder = Path.Combine(DatabaseBootstrapper.DataDirectory, "Images", "Profiles");
        Directory.CreateDirectory(folder);
        var extension = Path.GetExtension(dialog.FileName);
        var destination = Path.Combine(folder, $"avatar-{Guid.NewGuid():N}{extension}");
        File.Copy(dialog.FileName, destination, false);
        AvatarPathBox.Text = destination;
    }

    private async void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_editingProfileId <= 0) return;
        if (MovieManager.Localization.LocalizedMessageBox.Show("Delete this profile, its watch history, collections and favorites?",
            "Delete profile", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            await _service.DeleteProfileAsync(_editingProfileId);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Profile deleted.");
            await LoadProfilesAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void AddFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (_editingProfileId <= 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Save or select a profile first.", "Favorites",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            var type = (FavoriteTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Genre";
            await _service.AddFavoriteAsync(_editingProfileId, type, FavoriteValueBox.Text);
            FavoriteValueBox.Clear();
            await LoadFavoritesAsync(_editingProfileId);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Favorite saved and available to Discover recommendations.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void RemoveFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (FavoritesGrid.SelectedItem is not ProfileFavorite favorite) return;
        try
        {
            await _service.RemoveFavoriteAsync(favorite.Id);
            await LoadFavoritesAsync(_editingProfileId);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ShowError(Exception ex)
    {
        StatusText.Text = ex.Message;
        MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Profiles", MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
