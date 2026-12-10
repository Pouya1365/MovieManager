using System.Windows.Controls;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using MovieManager.Core.Entities;
using MovieManager.Modules.Profiles.Services;

namespace MovieManager.Modules.Profiles.Views;

public partial class WatchSchedulerWindow : Window
{
    private readonly WatchScheduleService _service = new();
    private IReadOnlyList<UserProfile> _profiles = [];

    public WatchSchedulerWindow()
    {
        InitializeComponent();
        DateBox.SelectedDate = DateTime.Today.AddDays(1);
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            _profiles = await _service.GetProfilesAsync();
            ProfileBox.ItemsSource = _profiles;
            if (ProfileBox.SelectedIndex < 0 && _profiles.Count > 0) ProfileBox.SelectedIndex = 0;
            await RefreshAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task RefreshAsync()
    {
        if (ProfileBox.SelectedItem is not UserProfile profile)
        {
            SchedulesGrid.ItemsSource = null;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Create or select a profile first.");
            return;
        }
        var rows = await _service.GetSchedulesAsync(profile.Id, includeCompleted: true);
        SchedulesGrid.ItemsSource = rows.Select(x => new ScheduleRow
        {
            Id = x.Id, Title = x.Title, CatalogType = x.CatalogType, ProfileName = profile.DisplayName,
            PlannedStartLocal = DateTime.SpecifyKind(x.PlannedStartUtc, DateTimeKind.Utc).ToLocalTime(),
            DurationMinutes = x.DurationMinutes, Status = x.Status, Notes = x.Notes
        }).ToList();
        StatusText.Text = $"{rows.Count(x => x.Status == "Planned")} planned session(s) for {profile.DisplayName}.";
    }

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileBox.SelectedItem is not UserProfile profile) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Select a profile."); return; }
        if (DateBox.SelectedDate is not DateTime date) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Choose a date."); return; }
        if (!TimeSpan.TryParseExact(TimeBox.Text.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out var time))
        { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Time must use 24-hour HH:mm format, for example 20:30."); return; }
        if (!int.TryParse(DurationBox.Text, out var duration)) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Enter duration in minutes."); return; }
        var type = (TypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Movie";
        try
        {
            await _service.AddAsync(profile.Id, TitleBox.Text, type, date.Date.Add(time), duration, NotesBox.Text);
            TitleBox.Clear(); NotesBox.Clear();
            await RefreshAsync();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Viewing session scheduled.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Complete_Click(object sender, RoutedEventArgs e) => await SetStatusAsync("Completed");
    private async void Cancel_Click(object sender, RoutedEventArgs e) => await SetStatusAsync("Cancelled");

    private async Task SetStatusAsync(string status)
    {
        if (ProfileBox.SelectedItem is not UserProfile profile || SchedulesGrid.SelectedItem is not ScheduleRow row) return;
        try { await _service.SetStatusAsync(row.Id, profile.Id, status); await RefreshAsync(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileBox.SelectedItem is not UserProfile profile || SchedulesGrid.SelectedItem is not ScheduleRow row) return;
        if (MovieManager.Localization.LocalizedMessageBox.Show($"Delete the scheduled session '{row.Title}'?", "Delete schedule", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { await _service.DeleteAsync(row.Id, profile.Id); await RefreshAsync(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Profile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) await RefreshAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();
    private void ShowError(Exception ex) { StatusText.Text = ex.Message; MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Watch Scheduler", MessageBoxButton.OK, MessageBoxImage.Error); }

    private sealed class ScheduleRow
    {
        public int Id { get; init; }
        public string Title { get; init; } = "";
        public string CatalogType { get; init; } = "Movie";
        public string ProfileName { get; init; } = "";
        public DateTime PlannedStartLocal { get; init; }
        public int DurationMinutes { get; init; }
        public string Status { get; init; } = "Planned";
        public string? Notes { get; init; }
    }
}
