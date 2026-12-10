using System.Windows;
using MovieManager.Modules.Statistics.Services;

namespace MovieManager.Modules.Statistics.Views;

public partial class YearlyRecapWindow : Window
{
    private readonly StatisticsService _service;
    private readonly int? _profileId;
    private readonly int _year;

    public YearlyRecapWindow(StatisticsService service, int? profileId, int year)
    {
        InitializeComponent();
        _service = service;
        _profileId = profileId;
        _year = year;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Building your yearly cinema recap…");
            var recap = await _service.GetYearlyRecapAsync(_profileId, _year);
            YearText.Text = recap.Year.ToString();
            MoviesText.Text = recap.UniqueMovies.ToString("N0");
            HoursText.Text = $"{recap.WatchHours:N1} h";
            SessionsText.Text = recap.WatchSessions.ToString("N0");
            GenreText.Text = recap.TopGenre;
            ActorText.Text = recap.TopActor;
            DirectorText.Text = recap.TopDirector;
            BestMovieText.Text = recap.HighestRatedMovie;
            BestRatingText.Text = recap.HighestPersonalRating > 0 ? $"{recap.HighestPersonalRating:0.0} / 10" : "No personal rating recorded";
            MonthText.Text = recap.BusiestMonth;
            StatusText.Text = recap.WatchSessions == 0
                ? "No watch-history records were found for this year."
                : "Your recap is based on saved watch-history records for the selected profile.";
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(this, ex.Message, "Yearly Cinema Wrapped", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
