using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MovieManager.Modules.Statistics.Models;
using MovieManager.Modules.Statistics.Services;

namespace MovieManager.Modules.Statistics.Views;

public partial class StatisticsView : UserControl
{
    private readonly StatisticsService _service = new();
    private StatisticsSnapshot? _snapshot;
    private bool _loading;

    public StatisticsView()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadProfilesAsync();
    }

    private async Task LoadProfilesAsync()
    {
        try
        {
            _loading = true;
            ProfileBox.ItemsSource = await _service.GetProfilesAsync();
            ProfileBox.SelectedIndex = 0;
        }
        catch (Exception ex) { ShowError(ex); }
        finally { _loading = false; }
        await RefreshAsync();
    }

    private async void Profile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        await RefreshAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private void YearlyRecap_Click(object sender, RoutedEventArgs e)
    {
        var profileId = (ProfileBox.SelectedItem as StatisticsProfileOption)?.Id;
        var window = new YearlyRecapWindow(_service, profileId, DateTime.Now.Year) { Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }

    private async Task RefreshAsync()
    {
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Calculating personal cinema statistics...");
            var profileId = (ProfileBox.SelectedItem as StatisticsProfileOption)?.Id;
            _snapshot = await _service.GetSnapshotAsync(profileId);
            Render(_snapshot);
            var profileName = (ProfileBox.SelectedItem as StatisticsProfileOption)?.DisplayName ?? "All profiles";
            StatusText.Text = $"Updated for {profileName} • {_snapshot.GeneratedUtc.ToLocalTime():g}";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Render(StatisticsSnapshot s)
    {
        TotalMoviesText.Text = s.TotalMovies.ToString("N0");
        WatchedMoviesText.Text = s.WatchedMovies.ToString("N0");
        UnwatchedMoviesText.Text = s.UnwatchedMovies.ToString("N0");
        TotalSeriesText.Text = s.TotalSeries.ToString("N0");
        WatchHoursText.Text = s.TotalWatchHours.ToString("N0");
        SessionsText.Text = s.WatchSessions.ToString("N0");
        CurrentStreakText.Text = $"{s.CurrentStreakDays:N0} days";
        LongestStreakText.Text = $"{s.LongestStreakDays:N0} days";
        PersonalRatingText.Text = s.AveragePersonalRating == 0 ? "—" : s.AveragePersonalRating.ToString("0.0", CultureInfo.InvariantCulture) + "/10";
        AwardWinsText.Text = s.AwardWins.ToString("N0");
        NominationsText.Text = s.AwardNominations.ToString("N0");
        OscarMoviesText.Text = $"Oscar-winning movies watched / فیلم‌های برنده اسکار دیده‌شده: {s.OscarWinningMoviesWatched:N0}";
        ImdbAverageText.Text = FormatRating(s.AverageImdb);
        TmdbAverageText.Text = FormatRating(s.AverageTmdb);
        RtAverageText.Text = s.AverageRottenTomatoes == 0 ? "—" : s.AverageRottenTomatoes.ToString("0.0", CultureInfo.InvariantCulture) + "%";
        EpisodeProgressText.Text = $"{s.WatchedEpisodes:N0} / {s.TotalEpisodes:N0} watched";
        EpisodeProgressBar.Value = s.TotalEpisodes == 0 ? 0 : Math.Clamp(s.WatchedEpisodes * 100.0 / s.TotalEpisodes, 0, 100);
        GenresList.ItemsSource = s.Genres;
        DecadesList.ItemsSource = s.FavoriteDecades;
        YearsList.ItemsSource = s.ReleaseYears;
        ActivityList.ItemsSource = s.MonthlyActivity;
        AnnualList.ItemsSource = s.AnnualActivity;
        ActorsList.ItemsSource = s.TopActors;
        DirectorsList.ItemsSource = s.TopDirectors;
        TopRatedList.ItemsSource = s.TopRatedMovies;
        Quality720Text.Text = s.Files720p.ToString("N0");
        Quality1080Text.Text = s.Files1080p.ToString("N0");
        Quality4kText.Text = s.Files4k.ToString("N0");
        PersianTracksText.Text = (s.PersianAudioTracks + s.PersianSubtitles).ToString("N0");
        EnglishTracksText.Text = (s.EnglishAudioTracks + s.EnglishSubtitles).ToString("N0");
        DubbedCountText.Text = s.DubbedAudioTracks.ToString("N0");
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot is null) await RefreshAsync();
        if (_snapshot is null) return;
        var dialog = new SaveFileDialog
        {
            FileName = $"MovieManager-Cinema-Statistics-{DateTime.Now:yyyyMMdd}.csv",
            Filter = "CSV (Excel compatible)|*.csv",
            AddExtension = true
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var s = _snapshot;
            var lines = new List<string>
            {
                "Metric,Value",
                Csv("Total movies") + "," + s.TotalMovies,
                Csv("Watched movies") + "," + s.WatchedMovies,
                Csv("Unwatched movies") + "," + s.UnwatchedMovies,
                Csv("TV series") + "," + s.TotalSeries,
                Csv("Watched episodes") + "," + s.WatchedEpisodes,
                Csv("Total episodes") + "," + s.TotalEpisodes,
                Csv("Watch hours") + "," + s.TotalWatchHours,
                Csv("Watch sessions") + "," + s.WatchSessions,
                Csv("Current streak days") + "," + s.CurrentStreakDays,
                Csv("Longest streak days") + "," + s.LongestStreakDays,
                Csv("Average personal rating") + "," + s.AveragePersonalRating.ToString(CultureInfo.InvariantCulture),
                Csv("Award wins") + "," + s.AwardWins,
                Csv("Award nominations") + "," + s.AwardNominations,
                Csv("Oscar winning movies watched") + "," + s.OscarWinningMoviesWatched,
                Csv("Average IMDb") + "," + s.AverageImdb.ToString(CultureInfo.InvariantCulture),
                Csv("Average TMDB") + "," + s.AverageTmdb.ToString(CultureInfo.InvariantCulture),
                Csv("Average Rotten Tomatoes critics") + "," + s.AverageRottenTomatoes.ToString(CultureInfo.InvariantCulture),
                Csv("720p files") + "," + s.Files720p,
                Csv("1080p files") + "," + s.Files1080p,
                Csv("4K files") + "," + s.Files4k,
                Csv("Persian audio") + "," + s.PersianAudioTracks,
                Csv("English audio") + "," + s.EnglishAudioTracks,
                Csv("Dubbed audio") + "," + s.DubbedAudioTracks,
                Csv("Persian subtitles") + "," + s.PersianSubtitles,
                Csv("English subtitles") + "," + s.EnglishSubtitles,
                "",
                "Section,Label,Count"
            };
            AddSection(lines, "Watched genres", s.Genres);
            AddSection(lines, "Favorite decades", s.FavoriteDecades);
            AddSection(lines, "Release years", s.ReleaseYears);
            AddSection(lines, "Monthly activity", s.MonthlyActivity);
            AddSection(lines, "Annual activity", s.AnnualActivity);
            AddSection(lines, "Top actors", s.TopActors);
            AddSection(lines, "Top directors", s.TopDirectors);
            AddSection(lines, "Top rated movies", s.TopRatedMovies);
            var csv = "\uFEFF" + string.Join(Environment.NewLine, lines);
            await File.WriteAllTextAsync(dialog.FileName, csv, new UTF8Encoding(true));
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Statistics exported. You can open the CSV file in Excel.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private static string FormatRating(double value) => value == 0 ? "—" : value.ToString("0.0", CultureInfo.InvariantCulture);

    private static void AddSection(List<string> lines, string section, IEnumerable<StatisticBar> bars)
    {
        foreach (var item in bars)
            lines.Add($"{Csv(section)},{Csv(item.Label)},{item.Value.ToString(CultureInfo.InvariantCulture)}");
    }

    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";

    private void ShowError(Exception ex)
    {
        StatusText.Text = ex.Message;
        MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Statistics", MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
