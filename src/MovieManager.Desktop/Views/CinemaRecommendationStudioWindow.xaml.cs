using System.Windows;
using System.Windows.Controls;
using MovieManager.Desktop.Services;
using MovieManager.Localization;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Movies.Models;
using MovieManager.Modules.Movies.Services;
using MovieManager.Modules.Profiles.Services;

namespace MovieManager.Desktop.Views;

public partial class CinemaRecommendationStudioWindow : Window
{
    private readonly MovieRecommendationService _recommendations = new();
    private readonly GlobalPlaybackQueueService _queueService = new();
    private readonly CinemaWatchPlanService _calendarService = new();
    private IReadOnlyList<MovieManager.Core.Entities.UserProfile> _profiles = [];
    private IReadOnlyList<CinemaRecommendationCandidate> _items = [];
    private int _profileId;
    private bool _loading;

    public CinemaRecommendationStudioWindow()
    {
        InitializeComponent();
        MovieManager.Localization.LocalizationRuntime.Localize(this);
        Loaded += async (_, _) =>
        {
            MovieManager.Localization.LocalizationRuntime.Localize(this);
            await LoadProfilesAsync();
        };
        ActiveProfileContext.Changed += ActiveProfileChanged;
        Closed += (_, _) => ActiveProfileContext.Changed -= ActiveProfileChanged;
    }

    private async Task LoadProfilesAsync()
    {
        try
        {
            _loading = true;
            _profiles = await _recommendations.GetProfilesAsync();
            ProfileBox.ItemsSource = _profiles;
            var activeId = ActiveProfileContext.Current?.Id;
            ProfileBox.SelectedItem = _profiles.FirstOrDefault(x => x.Id == activeId)
                ?? _profiles.FirstOrDefault();
            if (ProfileBox.SelectedItem is MovieManager.Core.Entities.UserProfile selected)
                _profileId = selected.Id;
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { _loading = false; }
        await RefreshAsync();
    }

    private void ActiveProfileChanged(MovieManager.Core.Entities.UserProfile? profile)
    {
        if (profile is null) return;
        var match = _profiles.FirstOrDefault(x => x.Id == profile.Id);
        if (match is not null) ProfileBox.SelectedItem = match;
    }

    private async void Profile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ProfileBox.SelectedItem is not MovieManager.Core.Entities.UserProfile profile) return;
        _profileId = profile.Id;
        await RefreshAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_loading || _profileId <= 0) return;
        try
        {
            _loading = true;
            StatusText.Text = T("Learning your preferences from your profile...");
            var taste = await _recommendations.GetTasteProfileAsync(_profileId);
            var movieItems = (await _recommendations.GetRecommendationsAsync(_profileId, 80))
                .Select(x => new CinemaRecommendationCandidate
                {
                    CatalogType = "Movie", CatalogItemId = x.MovieId, QueueItemId = x.MovieId,
                    QueueIsEpisode = false, Title = x.Title, Year = x.Year, Score = x.Score,
                    Reasons = x.Reasons, Genres = x.Genres ?? "", Rating = x.Rating,
                    FeedbackType = x.FeedbackType
                });
            var seriesItems = await _recommendations.GetSeriesRecommendationsAsync(_profileId, 50);
            _items = movieItems.Concat(seriesItems).OrderByDescending(x => x.Score)
                .ThenBy(x => x.Title).Take(100).ToList();
            RecommendationsGrid.ItemsSource = _items;
            RatedCountText.Text = taste.RatedMovieCount.ToString("N0");
            FavoriteCountText.Text = taste.FavoriteMovieCount.ToString("N0");
            var evidence = taste.RatedMovieCount + taste.FavoriteMovieCount;
            ConfidenceText.Text = evidence >= 20 ? T("High") : evidence >= 7 ? T("Medium") : T("Building");
            GenresText.Text = taste.TopGenres.Count == 0 ? T("Not enough data yet") : string.Join(" · ", taste.TopGenres);
            PeopleText.Text = taste.FavoritePeople.Count == 0 ? T("No favorite people saved") : string.Join(" · ", taste.FavoritePeople);
            AvoidText.Text = taste.AvoidedGenres.Count == 0 ? T("No clear avoid pattern") : string.Join(" · ", taste.AvoidedGenres);
            TasteSummaryText.Text = string.Format(T("Taste profile based on {0} rated movies and {1} favorite titles."),
                taste.RatedMovieCount, taste.FavoriteMovieCount);
            RecommendationCountText.Text = string.Format(T("{0} personalized candidates from your unwatched library."), _items.Count);

            var plans = await _calendarService.LoadAsync(_profileId);
            var upcoming = plans.Where(x => x.StartLocal >= DateTime.Now).OrderBy(x => x.StartLocal).ToList();
            NextPlanText.Text = upcoming.Count == 0 ? T("No upcoming session") :
                upcoming[0].StartLocal.ToString("ddd, dd MMM · HH:mm");
            CalendarSummaryText.Text = upcoming.Count == 0
                ? T("No planned sessions yet. Add a watch plan in Cinema Calendar to coordinate your next viewing.")
                : string.Format(T("{0} upcoming sessions. Your next planned viewing is {1}. Recommendations are ready to add to your queue when a slot suits you."),
                    upcoming.Count, upcoming[0].StartLocal.ToString("ddd, dd MMM HH:mm"));

            var queue = await _queueService.LoadAsync(_profileId);
            QueueSummaryText.Text = string.Format(T("{0} titles in your global queue. Smart ordering ranks only items already in the queue and does not add or remove titles."),
                queue.Items.Count);
            StatusText.Text = T("Recommendations refreshed. Select a title to give feedback or add it to your queue.");
        }
        catch (Exception ex)
        {
            StatusText.Text = T("Could not refresh recommendations: ") + ex.Message;
        }
        finally { _loading = false; }
    }

    private async Task SaveFeedbackAsync(string feedback)
    {
        if (RecommendationsGrid.SelectedItem is not CinemaRecommendationCandidate item || _profileId <= 0) return;
        try
        {
            await _recommendations.SaveRecommendationFeedbackAsync(_profileId, item.CatalogType, item.CatalogItemId, feedback);
            StatusText.Text = T("Feedback saved. Your future recommendations will adapt.");
            await RefreshAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void Like_Click(object sender, RoutedEventArgs e) => await SaveFeedbackAsync("Like");
    private async void Dislike_Click(object sender, RoutedEventArgs e) => await SaveFeedbackAsync("Dislike");
    private async void Hide_Click(object sender, RoutedEventArgs e) => await SaveFeedbackAsync("NotInterested");

    private async void AddQueue_Click(object sender, RoutedEventArgs e)
    {
        if (RecommendationsGrid.SelectedItem is not CinemaRecommendationCandidate item || _profileId <= 0) return;
        try
        {
            var queue = await _queueService.LoadAsync(_profileId);
            if (queue.Items.Any(x => x.IsEpisode == item.QueueIsEpisode && x.ItemId == item.QueueItemId))
            {
                StatusText.Text = T("This title is already in your global queue.");
                return;
            }
            await _queueService.AddAsync(queue, item.QueueItemId, item.QueueIsEpisode, item.Title);
            QueueSummaryText.Text = string.Format(T("{0} titles in your global queue. Smart ordering ranks only items already in the queue and does not add or remove titles."),
                queue.Items.Count);
            StatusText.Text = T("Added to global playback queue.");
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void OptimizeQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_profileId <= 0) return;
        try
        {
            var queue = await _queueService.LoadAsync(_profileId);
            if (queue.Items.Count < 2)
            {
                StatusText.Text = T("Add at least two titles to the queue before optimizing.");
                return;
            }
            var rankedMovies = (await _recommendations.GetRecommendationsAsync(_profileId, 100))
                .ToDictionary(x => (false, x.MovieId), x => x.Score);
            var rankedSeries = await _recommendations.GetSeriesRecommendationsAsync(_profileId, 100);
            var scoreByQueueTarget = rankedMovies;
            foreach (var recommendation in rankedSeries)
                scoreByQueueTarget[(recommendation.QueueIsEpisode, recommendation.QueueItemId)] = recommendation.Score;
            var originalCurrent = queue.Items[queue.CurrentIndex];
            var reordered = queue.Items
                .Select((entry, index) => new { Entry = entry, Index = index })
                .OrderByDescending(x => scoreByQueueTarget.ContainsKey((x.Entry.IsEpisode, x.Entry.ItemId)))
                .ThenByDescending(x => scoreByQueueTarget.GetValueOrDefault((x.Entry.IsEpisode, x.Entry.ItemId)))
                .ThenBy(x => x.Index)
                .Select(x => x.Entry).ToList();
            queue.Items = reordered;
            queue.CurrentIndex = Math.Max(0, queue.Items.FindIndex(x => x.Id == originalCurrent.Id));
            await _queueService.SaveAsync(queue);
            QueueSummaryText.Text = string.Format(T("{0} titles in your global queue. Smart ordering ranks only items already in the queue and does not add or remove titles."),
                queue.Items.Count);
            StatusText.Text = T("Queue reordered using your taste profile. The currently selected item was preserved.");
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private static string T(string value) => LocalizationService.Current.TranslateText(value);
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
