using System.Globalization;
using System.Text;
using System.Windows;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Statistics.Models;
using MovieManager.Modules.Statistics.Services;
using Microsoft.Win32;
using System.IO;

namespace MovieManager.Desktop.Views;

public partial class AdvancedWatchAnalyticsWindow : Window
{
    private readonly StatisticsService _statistics = new();
    private readonly PlaybackSessionHistoryService _history = new();
    private IReadOnlyList<StatisticsProfileOption> _profiles = [];
    private IReadOnlyList<PlaybackSessionHistoryEntry> _sessions = [];
    private bool _loading;

    public AdvancedWatchAnalyticsWindow()
    {
        InitializeComponent();
        ApplyLocalization();
        MovieManager.Modules.Profiles.Services.ActiveProfileContext.Changed += ActiveProfileChanged;
        Closed += (_, _) => MovieManager.Modules.Profiles.Services.ActiveProfileContext.Changed -= ActiveProfileChanged;
        Loaded += async (_, _) => await LoadProfilesAsync();
    }

    private void ActiveProfileChanged(MovieManager.Core.Entities.UserProfile? profile)
    {
        var selected = _profiles.FirstOrDefault(x => x.Id == profile?.Id);
        if (selected is null) return;
        ProfileBox.SelectedItem = selected;
    }

    private void ApplyLocalization()
    {
        Title = T("Advanced Watch Analytics");
        EyebrowText.Text = T("Advanced Watch Analytics").ToUpperInvariant();
        PageTitleText.Text = T("Understand your cinema habits");
        SessionsLabel.Text = T("Sessions");
        HoursLabel.Text = T("Watch hours");
        CompletedLabel.Text = T("Completed");
        CompletionRateLabel.Text = T("Completion rate");
        AverageSessionLabel.Text = T("Avg. session");
        LongestSessionLabel.Text = T("Longest session");
        MonthlyTitle.Text = T("Monthly watch hours · last 12 months");
        GenresTitle.Text = T("Favorite genres");
        WeekdaysTitle.Text = T("Most active weekdays");
        HoursTitle.Text = T("Viewing hours");
        TitlesTitle.Text = T("Most watched titles · by session time");
        OutcomesTitle.Text = T("Session outcomes");
        RefreshButton.Content = T("Refresh");
        ExportButton.Content = T("Export CSV");
        EmptyHistoryTitle.Text = L("هنوز سابقه پخش ثبت نشده است", "No playback sessions recorded yet");
        EmptyHistoryDescription.Text = L(
            "برای ثبت آمار زمان تماشا، یک فیلم را داخل پخش‌کننده MovieManager اجرا کنید و بعد پخش را متوقف کنید. علامت‌زدن «تماشا شده» به‌تنهایی جلسه پخش ایجاد نمی‌کند.",
            "To record watch time, play a film in the MovieManager player, then stop playback. Marking a film as watched alone does not create a timed session.");
        NoGenresText.Text = L("برای نمایش ژانرهای محبوب، ابتدا فیلم‌هایی را با وضعیت تماشا شده ثبت کنید.",
            "Mark some movies as watched to see favorite genres.");
    }

    private async Task LoadProfilesAsync()
    {
        try
        {
            _loading = true;
            _profiles = await _statistics.GetProfilesAsync();
            ProfileBox.ItemsSource = _profiles;
            var activeId = MovieManager.Modules.Profiles.Services.ActiveProfileContext.Current?.Id;
            ProfileBox.SelectedItem = _profiles.FirstOrDefault(x => x.Id == activeId) ?? _profiles.FirstOrDefault();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { _loading = false; }
        await RefreshAsync();
    }

    private async void Profile_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!_loading) await RefreshAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_loading) return;
        try
        {
            _loading = true;
            StatusText.Text = T("Calculating advanced watch analytics...");
            var selected = ProfileBox.SelectedItem as StatisticsProfileOption;
            if (selected?.Id is int profileId)
                _sessions = await _history.LoadRecentAsync(profileId, 500);
            else
            {
                var all = new List<PlaybackSessionHistoryEntry>();
                foreach (var profile in _profiles.Where(x => x.Id.HasValue))
                    all.AddRange(await _history.LoadRecentAsync(profile.Id!.Value, 500));
                _sessions = all.OrderByDescending(x => x.StartedUtc).Take(2000).ToList();
            }
            var snapshot = await _statistics.GetSnapshotAsync(selected?.Id);
            Render(_sessions, snapshot);
            StatusText.Text = _sessions.Count == 0
                ? L("جلسه پخشی برای این پروفایل پیدا نشد؛ از پخش‌کننده داخلی فیلم را اجرا کنید.",
                    "No playback sessions for this profile. Play a film with the built-in player to record watch time.")
                : string.Format(T("Updated from {0} recorded playback sessions."), _sessions.Count);
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { _loading = false; }
    }

    private void Render(IReadOnlyList<PlaybackSessionHistoryEntry> sessions, StatisticsSnapshot snapshot)
    {
        EmptyHistoryNotice.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var ended = sessions.Where(x => x.EndedUtc.HasValue).ToList();
        var completed = ended.Count(x => x.Status.Equals("Completed", StringComparison.OrdinalIgnoreCase));
        var durations = sessions.Select(SessionWatchedSeconds).Where(x => x > 0).ToList();
        var totalSeconds = durations.Sum();
        SessionsText.Text = sessions.Count.ToString("N0");
        HoursText.Text = (totalSeconds / 3600d).ToString("N1", CultureInfo.InvariantCulture);
        CompletedText.Text = completed.ToString("N0");
        CompletionRateText.Text = ended.Count == 0 ? "—" :
            (completed * 100d / ended.Count).ToString("0", CultureInfo.InvariantCulture) + "%";
        AverageSessionText.Text = FormatDuration(durations.Count == 0 ? 0 : durations.Average());
        LongestSessionText.Text = FormatDuration(durations.Count == 0 ? 0 : durations.Max());

        var now = DateTime.Now;
        var monthKeys = Enumerable.Range(0, 12).Select(i => new DateTime(now.Year, now.Month, 1).AddMonths(-11 + i)).ToList();
        var monthly = sessions.GroupBy(x => new DateTime(x.StartedUtc.ToLocalTime().Year, x.StartedUtc.ToLocalTime().Month, 1))
            .ToDictionary(x => x.Key, x => x.Sum(SessionWatchedSeconds) / 3600d);
        var labelCulture = MovieManager.Localization.LocalizationService.Current.Culture;
        MonthlyBars.ItemsSource = sessions.Count == 0 ? Array.Empty<AnalyticsBar>() : BuildBars(monthKeys.Select(x => new KeyValuePair<string, double>(
            x.ToString("MMM yy", labelCulture), monthly.GetValueOrDefault(x))).ToList());

        GenreBars.ItemsSource = BuildBars(snapshot.Genres.Take(8)
            .Select(x => new KeyValuePair<string, double>(x.Label, x.Value)).ToList());
        NoGenresText.Visibility = snapshot.Genres.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        WeekdayBars.ItemsSource = sessions.Count == 0 ? Array.Empty<AnalyticsBar>() : BuildBars(Enum.GetValues<DayOfWeek>()
            .OrderBy(x => ((int)x + 6) % 7)
            .Select(day => new KeyValuePair<string, double>(
                labelCulture.DateTimeFormat.GetDayName(day),
                sessions.Count(x => x.StartedUtc.ToLocalTime().DayOfWeek == day))).ToList());
        HourBars.ItemsSource = sessions.Count == 0 ? Array.Empty<AnalyticsBar>() : BuildBars(Enumerable.Range(0, 24)
            .Select(hour => new KeyValuePair<string, double>($"{hour:00}:00",
                sessions.Count(x => x.StartedUtc.ToLocalTime().Hour == hour))).ToList());

        var topTitles = sessions.GroupBy(x => string.IsNullOrWhiteSpace(x.Title) ? $"Item #{x.ItemId}" : x.Title)
            .Select(x => new KeyValuePair<string, double>(x.Key, x.Sum(SessionWatchedSeconds) / 3600d))
            .OrderByDescending(x => x.Value).Take(8).ToList();
        TitleBars.ItemsSource = BuildBars(topTitles);
        var stopped = ended.Count(x => x.Status.Equals("Stopped", StringComparison.OrdinalIgnoreCase));
        var active = sessions.Count(x => !x.EndedUtc.HasValue);
        OutcomeBars.ItemsSource = sessions.Count == 0 ? Array.Empty<AnalyticsBar>() : BuildBars(new[]
        {
            new KeyValuePair<string,double>(T("Completed"), completed),
            new KeyValuePair<string,double>(T("Stopped"), stopped),
            new KeyValuePair<string,double>(T("In progress"), active)
        });
        DataCoverageText.Text = L(
            "نمودارهای زمان تماشا از موقعیت‌های ثبت‌شده توسط پخش‌کننده ساخته می‌شوند؛ داده‌های قدیمی ممکن است تخمینی باشند. ژانرها از سابقه تماشای کتابخانه خوانده می‌شوند.",
            "Watch time charts use saved playback positions; older sessions may be estimates. Genres come from the library watch history.");
    }

    private static IReadOnlyList<AnalyticsBar> BuildBars(IReadOnlyList<KeyValuePair<string, double>> values)
    {
        var max = values.Count == 0 ? 0 : values.Max(x => x.Value);
        return values.Select(x => new AnalyticsBar
        {
            Label = x.Key,
            Value = x.Value,
            DisplayValue = x.Value >= 100 ? x.Value.ToString("N0") :
                x.Value.ToString("0.0", CultureInfo.InvariantCulture),
            Percent = max <= 0 ? 0 : Math.Clamp(x.Value * 100d / max, 0, 100)
        }).ToList();
    }

    private static double SessionWatchedSeconds(PlaybackSessionHistoryEntry session)
    {
        if (session.WatchedSeconds > 0) return session.WatchedSeconds;
        // Phase 206 sessions predate the explicit watched-seconds field; last position is a useful estimate.
        return Math.Clamp(session.LastPositionSeconds, 0, Math.Max(0, session.DurationSeconds));
    }

    private static string FormatDuration(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return "—";
        var duration = TimeSpan.FromSeconds(seconds);
        return duration.TotalHours >= 1
            ? L($"{(int)duration.TotalHours} ساعت و {duration.Minutes:D2} دقیقه", $"{(int)duration.TotalHours}h {duration.Minutes:D2}m")
            : L($"{duration.Minutes} دقیقه", $"{duration.Minutes}m");
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_sessions.Count == 0) await RefreshAsync();
        var dialog = new SaveFileDialog
        {
            FileName = $"MovieManager-Watch-Analytics-{DateTime.Now:yyyyMMdd}.csv",
            Filter = "CSV (Excel compatible)|*.csv", AddExtension = true
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var lines = new List<string> { "Title,Type,Profile ID,Started local,Ended local,Media duration seconds,Watched estimate seconds,Started position seconds,Last position seconds,Status" };
            lines.AddRange(_sessions.OrderByDescending(x => x.StartedUtc).Select(x => string.Join(",",
                Csv(x.Title), Csv(x.IsEpisode ? "Episode" : "Movie"), x.ProfileId,
                Csv(x.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")),
                Csv(x.EndedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? ""),
                x.DurationSeconds.ToString(CultureInfo.InvariantCulture),
                SessionWatchedSeconds(x).ToString(CultureInfo.InvariantCulture),
                x.StartedPositionSeconds.ToString(CultureInfo.InvariantCulture),
                x.LastPositionSeconds.ToString(CultureInfo.InvariantCulture), Csv(x.Status))));
            await File.WriteAllTextAsync(dialog.FileName, "\uFEFF" + string.Join(Environment.NewLine, lines), new UTF8Encoding(true));
            StatusText.Text = T("Analytics CSV exported.");
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
    private static string T(string value) => MovieManager.Localization.LocalizationService.Current.TranslateText(value);
    private static string L(string persian, string english) =>
        MovieManager.Localization.LocalizationService.Current.Language.Equals("fa", StringComparison.OrdinalIgnoreCase)
            ? persian : T(english);

    private sealed class AnalyticsBar
    {
        public string Label { get; init; } = "";
        public double Value { get; init; }
        public double Percent { get; init; }
        public string DisplayValue { get; init; } = "";
    }
}
