using System.Globalization;
using System.Windows;
using MovieManager.Desktop.Services;
using MovieManager.Modules.Profiles.Services;
using MovieManager.Modules.Series.Models;
using MovieManager.Modules.Series.Services;

namespace MovieManager.Desktop.Views;

public partial class CinemaCalendarWindow : Window
{
    private readonly CinemaWatchPlanService _planService = new();
    private readonly SeriesCatalogService _seriesService = new();
    private int _profileId;
    private List<CinemaWatchPlan> _plans = [];
    private bool _loading;

    public CinemaCalendarWindow()
    {
        InitializeComponent();
        ApplyLocalization();
        _profileId = ActiveProfileContext.Current?.Id ?? 0;
        ProfileText.Text = ActiveProfileContext.Current?.DisplayName ?? T("No active profile");
        PlanDatePicker.SelectedDate = DateTime.Today;
        ActiveProfileContext.Changed += ActiveProfileChanged;
        Closed += (_, _) => ActiveProfileContext.Changed -= ActiveProfileChanged;
        Loaded += async (_, _) =>
        {
            await LoadPlansAsync();
            await LoadAiringsAsync();
        };
    }

    private void ApplyLocalization()
    {
        Title = T("Cinema Calendar");
        EyebrowText.Text = T("Cinema Calendar").ToUpperInvariant();
        PageTitleText.Text = T("Your releases, reminders and watch plans");
        PlansTab.Header = T("My watch plan");
        EpisodesTab.Header = T("Upcoming episodes");
        RefreshEpisodesButton.Content = T("Refresh episodes");
        PlanEpisodeButton.Content = T("Plan selected episode");
        RemovePlanButton.Content = T("Remove selected plan");
        CloseButton.Content = T("Close");
    }

    private void ActiveProfileChanged(MovieManager.Core.Entities.UserProfile? profile)
    {
        _profileId = profile?.Id ?? 0;
        ProfileText.Text = profile?.DisplayName ?? T("No active profile");
        _ = LoadPlansAsync();
    }

    private static string T(string value) =>
        MovieManager.Localization.LocalizationService.Current.TranslateText(value);

    private async Task LoadPlansAsync()
    {
        if (_profileId <= 0)
        {
            StatusText.Text = T("Select an active profile to manage watch plans.");
            return;
        }
        _plans = await _planService.LoadAsync(_profileId);
        RefreshPlansGrid();
    }

    private void RefreshPlansGrid()
    {
        PlansGrid.ItemsSource = _plans.OrderBy(x => x.StartLocal).Select(x => new PlanRow
        {
            Id = x.Id,
            StartLabel = x.StartLocal.ToString("ddd, dd MMM yyyy · HH:mm", CultureInfo.CurrentCulture),
            Title = x.Title,
            DurationLabel = $"{x.DurationMinutes} min",
            ReminderLabel = x.ReminderMinutes == 0 ? T("Off") : $"{x.ReminderMinutes} min before",
            Notes = x.Notes
        }).ToList();
    }

    private async void AddPlan_Click(object sender, RoutedEventArgs e)
    {
        if (_profileId <= 0) return;
        var title = PlanTitleBox.Text.Trim();
        if (title.Length == 0 || PlanDatePicker.SelectedDate is not DateTime date ||
            !TimeSpan.TryParseExact(PlanTimeBox.Text.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out var time))
        {
            StatusText.Text = T("Enter a title, date and local time in HH:mm format.");
            return;
        }
        if (!int.TryParse(DurationBox.Text, out var duration) || duration < 1 || duration > 600)
        {
            StatusText.Text = T("Duration must be between 1 and 600 minutes.");
            return;
        }
        var start = date.Date.Add(time);
        if (start < DateTime.Now.AddMinutes(-1))
        {
            StatusText.Text = T("Choose a future date and time.");
            return;
        }
        var reminder = ReminderBox.SelectedItem is System.Windows.Controls.ComboBoxItem item &&
            int.TryParse(item.Tag?.ToString(), out var minutes) ? minutes : 15;
        _plans.Add(new CinemaWatchPlan
        {
            ProfileId = _profileId, Title = title, StartLocal = start,
            DurationMinutes = duration, ReminderMinutes = reminder, Notes = PlanNotesBox.Text.Trim()
        });
        await _planService.SaveAsync(_profileId, _plans);
        PlanTitleBox.Clear();
        PlanNotesBox.Clear();
        RefreshPlansGrid();
        StatusText.Text = T("Watch plan saved.");
    }

    private async void PlanSelectedEpisode_Click(object sender, RoutedEventArgs e)
    {
        if (AiringsGrid.SelectedItem is not SeriesAiringRow airing) return;
        PlanTitleBox.Text = $"{airing.SeriesTitle} · {airing.EpisodeCode} · {airing.EpisodeTitle}";
        PlanDatePicker.SelectedDate = airing.AirDate;
        StatusText.Text = T("Confirm the local time and reminder, then add the watch plan.");
        await Task.CompletedTask;
    }

    private async void RemovePlan_Click(object sender, RoutedEventArgs e)
    {
        if (PlansGrid.SelectedItem is not PlanRow row) return;
        _plans.RemoveAll(x => x.Id == row.Id);
        await _planService.SaveAsync(_profileId, _plans);
        RefreshPlansGrid();
        StatusText.Text = T("Watch plan removed.");
    }

    private async void RefreshAirings_Click(object sender, RoutedEventArgs e) => await LoadAiringsAsync();

    private async Task LoadAiringsAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            StatusText.Text = T("Loading upcoming episodes...");
            IReadOnlyList<SeriesAiringRow> airings = await _seriesService.GetUpcomingAiringsAsync(90, false);
            AiringsGrid.ItemsSource = airings;
            StatusText.Text = string.Format(T("{0} upcoming episodes in the next 90 days."), airings.Count);
        }
        catch (Exception ex)
        {
            StatusText.Text = T("Could not load airing schedule: ") + ex.Message;
        }
        finally { _loading = false; }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private sealed class PlanRow
    {
        public Guid Id { get; init; }
        public string StartLabel { get; init; } = "";
        public string Title { get; init; } = "";
        public string DurationLabel { get; init; } = "";
        public string ReminderLabel { get; init; } = "";
        public string Notes { get; init; } = "";
    }
}
