using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Movies.Services;
using MovieManager.Modules.Movies.Models;
using System.Windows.Media.Imaging;
using MovieManager.Modules.Media.ViewModels;
using MovieManager.Modules.Profiles.Services;
using MovieManager.Modules.Series.Models;
using MovieManager.Modules.Series.Services;
using MovieManager.Modules.Statistics.Services;
using MovieManager.Desktop.Services;
using System.IO;

namespace MovieManager.Desktop;

public partial class CinemaHubView : UserControl
{
    private readonly StatisticsService _statistics = new();
    private readonly StorageDashboardService _storage = new();
    private readonly SmartMissingMediaService _missing = new();
    private readonly SeriesCatalogService _series = new();
    private readonly CinemaPersonalizationService _personalization = new();
    private readonly MovieRecommendationService _recommendations = new();
    private bool _loading;
    private bool _refreshPending;

    private static string T(string text) => MovieManager.Localization.LocalizationService.Current.TranslateText(text);

    public event Action<string>? NavigationRequested;

    public CinemaHubView()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
        MovieManager.Localization.LocalizationService.Current.PropertyChanged += LocalizationChanged;
        ActiveProfileContext.Changed += ActiveProfileChanged;
        Unloaded += (_, _) =>
        {
            MovieManager.Localization.LocalizationService.Current.PropertyChanged -= LocalizationChanged;
            ActiveProfileContext.Changed -= ActiveProfileChanged;
        };
    }

    private async void ActiveProfileChanged(MovieManager.Core.Entities.UserProfile? profile)
    {
        if (IsLoaded) await RefreshAsync();
    }

    private async void LocalizationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MovieManager.Localization.LocalizationService.Language) or "Item[]")
            await RefreshAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_loading)
        {
            _refreshPending = true;
            return;
        }
        _loading = true;
        await ApplyDashboardPreferencesAsync();
        DashboardStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Refreshing your cinema workspace…");
        Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        try
        {
            var profileId = ActiveProfileContext.Current?.Id;
            var statsTask = _statistics.GetSnapshotAsync(profileId);
            // Storage and filesystem audits can touch many paths; keep their synchronous file checks off the UI thread.
            var storageTask = Task.Run(() => _storage.BuildReportAsync());
            var missingTask = Task.Run(() => _missing.AuditAsync());
            var airingTask = _series.GetUpcomingAiringsAsync(7, false);
            var recommendationTask = profileId.HasValue
                ? _recommendations.GetRecommendationsAsync(profileId.Value, 8)
                : Task.FromResult<IReadOnlyList<MovieRecommendationItem>>([]);
            var tasteTask = profileId.HasValue
                ? _recommendations.GetTasteProfileAsync(profileId.Value)
                : Task.FromResult(new MovieTasteProfile());

            await Task.WhenAll(statsTask, storageTask, missingTask, airingTask, recommendationTask, tasteTask);
            var stats = await statsTask;
            var storage = await storageTask;
            var missing = await missingTask;
            var airings = await airingTask;
            var recommendationItems = await recommendationTask;
            var tasteProfile = await tasteTask;
            TasteProfileText.Text = BuildTasteSummary(tasteProfile);
            RecommendationsItems.ItemsSource = recommendationItems.Select(x => new DashboardRecommendationCard
            {
                MovieId = x.MovieId, Title = x.Title, MatchLabel = x.ScoreLabel,
                Reason = FormatRecommendationReasons(x.Reasons), PosterImage = LoadDashboardPoster(x.PosterPath)
            }).ToList();
            RecommendationsStatusText.Text = recommendationItems.Count == 0
                ? T("Add a few ratings or favorites to improve your personal picks.")
                : string.Format(T("{0} suggestions based on your watch history, ratings and favorites."), recommendationItems.Count);

            MoviesValue.Text = stats.TotalMovies.ToString("N0");
            MoviesDetail.Text = string.Format(T("{0} watched · {1} unwatched"), stats.WatchedMovies.ToString("N0"), stats.UnwatchedMovies.ToString("N0"));
            SeriesValue.Text = stats.TotalSeries.ToString("N0");
            EpisodesDetail.Text = $"{stats.WatchedEpisodes:N0} / {stats.TotalEpisodes:N0} {T("episodes watched")}";
            WatchHoursValue.Text = stats.TotalWatchHours.ToString("N0");
            WatchSessionsDetail.Text = $"{stats.WatchSessions:N0} {T("watch sessions")}";
            StorageFreeValue.Text = StorageDashboardSnapshot.FormatBytes(storage.TotalFreeBytes);
            StorageDetail.Text = string.Format(T("{0} available volume(s) · {1} indexed"), storage.Volumes.Count(x => x.IsReady), StorageDashboardSnapshot.FormatBytes(storage.TotalLibraryBytes));

            StorageHealthText.Text = storage.CriticalCount > 0
                ? string.Format(T("{0} critical volume(s) · {1} low-space warning(s) · {2} missing indexed file(s)"), storage.CriticalCount, storage.WarningCount, storage.MissingFileCount)
                : storage.WarningCount > 0
                    ? string.Format(T("{0} volume(s) need attention · {1} missing indexed file(s)"), storage.WarningCount, storage.MissingFileCount)
                    : string.Format(T("{0} configured library root(s) checked · {1} missing indexed file(s)"), storage.Volumes.Count(x => x.IsReady), storage.MissingFileCount);
            StorageItems.ItemsSource = storage.Volumes.Take(6).ToList();

            MissingTotalText.Text = string.Format(T("{0} finding(s)"), missing.Findings.Count.ToString("N0"));
            MissingDetailText.Text = string.Format(T("{0} video · {1} subtitle · {2} artwork · {3} offline-storage notices"),
                missing.MissingVideoCount.ToString("N0"), missing.MissingSubtitleCount.ToString("N0"),
                missing.MissingArtworkCount.ToString("N0"), missing.OfflineRootCount.ToString("N0"));
            MissingPreviewText.Text = string.Join(Environment.NewLine,
                missing.Findings.Take(3).Select(x => $"• {T(x.Severity)}: {x.Title} — {T(x.Category)}"));

            UpcomingGrid.ItemsSource = airings.Take(8).ToList();
            UpcomingStatusText.Text = airings.Count == 0
                ? T("No upcoming episodes in the local schedule. Open the series calendar to refresh TVmaze.")
                : string.Format(T("{0} upcoming episode(s) in the next 7 days. Times are shown in your Windows time zone when supplied by TVmaze."), airings.Count.ToString("N0"));

            PersonalSummaryText.Text = string.Format(T("Average personal rating: {0}"),
                    stats.AveragePersonalRating > 0 ? stats.AveragePersonalRating.ToString("0.0") + "/10" : T("not rated yet")) + Environment.NewLine +
                    string.Format(T("Current viewing streak: {0} day(s) · Longest: {1} day(s)"), stats.CurrentStreakDays.ToString("N0"), stats.LongestStreakDays.ToString("N0")) + Environment.NewLine +
                    string.Format(T("Awards: {0} wins · {1} nominations"), stats.AwardWins.ToString("N0"), stats.AwardNominations.ToString("N0"));
            UpdatedText.Text = string.Format(T("Updated {0}"), DateTime.Now.ToString("g"));
            DashboardStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Dashboard refreshed. All checks are read-only; no media files or catalog records were changed.");
        }
        catch (Exception ex)
        {
            DashboardStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Some dashboard sections could not be refreshed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Cinema Intelligence Hub", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            _loading = false;
            if (_refreshPending)
            {
                _refreshPending = false;
                await RefreshAsync();
            }
        }
    }

    private async Task ApplyDashboardPreferencesAsync()
    {
        var profileId = ActiveProfileContext.Current?.Id;
        if (profileId is null) return;
        var preferences = await _personalization.LoadDashboardAsync(profileId.Value);
        ApplyCardSize(preferences.CardSize);
        ApplyOverviewCardLayout(preferences);
        var sections = new Dictionary<string, UIElement>
        {
            ["Overview"] = OverviewSection,
            ["Storage"] = StorageHealthSection,
            ["Upcoming"] = UpcomingSection,
            ["Recommendations"] = RecommendationsSection
        };
        var order = (preferences.SectionOrder ?? ["Overview", "Storage", "Upcoming"])
            .Where(sections.ContainsKey).Distinct().ToList();
        foreach (var key in sections.Keys)
            if (!order.Contains(key)) order.Add(key);
        for (var i = 0; i < order.Count; i++)
        {
            var element = sections[order[i]];
            DashboardSectionsPanel.Children.Remove(element);
            DashboardSectionsPanel.Children.Insert(i, element);
        }
        OverviewSection.Visibility = preferences.ShowOverview ? Visibility.Visible : Visibility.Collapsed;
        RecommendationsSection.Visibility = preferences.ShowRecommendations ? Visibility.Visible : Visibility.Collapsed;
        StorageHealthSection.Visibility = preferences.ShowStorageHealth || preferences.ShowLibraryAttention
            ? Visibility.Visible : Visibility.Collapsed;
        if (StorageHealthSection.Visibility == Visibility.Visible)
        {
            // The two cards share a row; hide only the selected card while preserving the other.
            var storageCards = StorageHealthSection.Children.OfType<Border>()
                .OrderBy(card => Grid.GetColumn(card)).Take(2).ToArray();
            if (storageCards.Length == 2)
            {
                var showBoth = preferences.ShowStorageHealth && preferences.ShowLibraryAttention;
                Grid.SetColumn(storageCards[0], 0);
                Grid.SetColumnSpan(storageCards[0], showBoth ? 1 : 2);
                Grid.SetColumn(storageCards[1], showBoth ? 1 : 0);
                Grid.SetColumnSpan(storageCards[1], showBoth ? 1 : 2);
                storageCards[0].Visibility = preferences.ShowStorageHealth ? Visibility.Visible : Visibility.Collapsed;
                storageCards[1].Visibility = preferences.ShowLibraryAttention ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        UpcomingSection.Visibility = preferences.ShowUpcoming || preferences.ShowShortcuts
            ? Visibility.Visible : Visibility.Collapsed;
        if (UpcomingSection.Visibility == Visibility.Visible)
        {
            var upcomingCards = UpcomingSection.Children.OfType<Border>()
                .OrderBy(card => Grid.GetColumn(card)).Take(2).ToArray();
            if (upcomingCards.Length == 2)
            {
                upcomingCards[0].Visibility = preferences.ShowUpcoming ? Visibility.Visible : Visibility.Collapsed;
                upcomingCards[1].Visibility = preferences.ShowShortcuts ? Visibility.Visible : Visibility.Collapsed;
                if (upcomingCards[1].Child is StackPanel shortcutPanel)
                {
                    var label = shortcutPanel.Children.OfType<TextBlock>().FirstOrDefault(x => x.Name == "PersonalSummaryLabel");
                    var summary = shortcutPanel.Children.OfType<TextBlock>().FirstOrDefault(x => x.Name == "PersonalSummaryText");
                    if (label is not null) label.Visibility = preferences.ShowPersonalSummary ? Visibility.Visible : Visibility.Collapsed;
                    if (summary is not null) summary.Visibility = preferences.ShowPersonalSummary ? Visibility.Visible : Visibility.Collapsed;
                }
            }
        }
    }

    private Point _dashboardDragStart;
    private bool _dashboardDragArmed;

    private void ApplyCardSize(string? size)
    {
        var padding = size switch { "Compact" => new Thickness(12), "Large" => new Thickness(26), _ => new Thickness(18) };
        foreach (var section in new[] { OverviewSection, StorageHealthSection, UpcomingSection })
            foreach (var border in FindVisualChildren<Border>(section))
                if (border.BorderThickness.Left > 0 || border.BorderThickness.Top > 0)
                    border.Padding = padding;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in FindVisualChildren<T>(child)) yield return nested;
        }
    }

    private void DashboardDragHandle_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dashboardDragStart = e.GetPosition(DashboardSectionsPanel);
        _dashboardDragArmed = true;
    }

    private void DashboardDragHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dashboardDragArmed || e.LeftButton != MouseButtonState.Pressed || sender is not FrameworkElement handle)
            return;
        var current = e.GetPosition(DashboardSectionsPanel);
        if (Math.Abs(current.X - _dashboardDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dashboardDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dashboardDragArmed = false;
        var section = FindAncestorSection(handle);
        if (section is null) return;
        DragDrop.DoDragDrop(handle, section.Name, DragDropEffects.Move);
    }

    private void DashboardSectionsPanel_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(string)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private async void DashboardSectionsPanel_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(string)) || e.Data.GetData(typeof(string)) is not string sourceName) return;
        var target = FindAncestorSection(e.OriginalSource as DependencyObject);
        if (target is null || target.Name == sourceName) return;
        var source = new[] { OverviewSection, StorageHealthSection, UpcomingSection }
            .FirstOrDefault(x => x.Name == sourceName);
        if (source is null) return;
        var oldIndex = DashboardSectionsPanel.Children.IndexOf(source);
        var newIndex = DashboardSectionsPanel.Children.IndexOf(target);
        if (oldIndex < 0 || newIndex < 0) return;
        DashboardSectionsPanel.Children.Remove(source);
        DashboardSectionsPanel.Children.Insert(newIndex, source);
        var profileId = ActiveProfileContext.Current?.Id;
        if (profileId.HasValue)
        {
            var preferences = await _personalization.LoadDashboardAsync(profileId.Value);
            preferences.SectionOrder = DashboardSectionsPanel.Children.OfType<FrameworkElement>()
                .Where(x => x.Name is "OverviewSection" or "StorageHealthSection" or "UpcomingSection")
                .Select(x => x.Name switch
                {
                    "OverviewSection" => "Overview",
                    "StorageHealthSection" => "Storage",
                    _ => "Upcoming"
                }).ToList();
            await _personalization.SaveDashboardAsync(profileId.Value, preferences);
        }
        e.Handled = true;
    }

    private static FrameworkElement? FindAncestorSection(DependencyObject? current)
    {
        while (current is not null)
        {
            if (current is FrameworkElement element &&
                element.Name is "OverviewSection" or "StorageHealthSection" or "UpcomingSection")
                return element;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private Point _cardDragStart;
    private bool _cardDragArmed;

    private Border[] OverviewCards => [CollectionCard, SeriesCard, WatchTimeCard, StorageCard];

    private void ApplyOverviewCardLayout(DashboardWidgetPreferences preferences)
    {
        var cards = OverviewCards.ToDictionary(x => (string)x.Tag, x => x);
        preferences.CardWidths ??= new Dictionary<string, double>();
        var order = (preferences.OverviewCardOrder ?? ["Collection", "Series", "WatchTime", "Storage"])
            .Where(cards.ContainsKey).Distinct().ToList();
        foreach (var key in cards.Keys)
            if (!order.Contains(key)) order.Add(key);
        for (var i = 0; i < order.Count; i++)
        {
            var card = cards[order[i]];
            Grid.SetColumn(card, i);
            var grip = OverviewSection.Children.OfType<System.Windows.Controls.Primitives.Thumb>()
                .FirstOrDefault(t => Equals(t.Tag, order[i]));
            if (grip is not null) Grid.SetColumn(grip, i);
            if (preferences.CardWidths is not null && preferences.CardWidths.TryGetValue(order[i], out var width) &&
                width >= 120 && width <= 900)
                card.Width = width;
            else card.Width = double.NaN;
        }
    }

    private void DashboardCard_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border) return;
        _cardDragStart = e.GetPosition(OverviewSection);
        _cardDragArmed = true;
    }

    private void DashboardCard_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_cardDragArmed || e.LeftButton != MouseButtonState.Pressed || sender is not Border card) return;
        var point = e.GetPosition(OverviewSection);
        if (Math.Abs(point.X - _cardDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - _cardDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _cardDragArmed = false;
        DragDrop.DoDragDrop(card, (string)card.Tag, DragDropEffects.Move);
    }

    private async void OverviewCard_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(string)) || e.Data.GetData(typeof(string)) is not string sourceKey) return;
        var target = FindAncestorOverviewCard(e.OriginalSource as DependencyObject);
        var source = OverviewCards.FirstOrDefault(x => (string)x.Tag == sourceKey);
        if (target is null || source is null || target == source) return;
        var sourceColumn = Grid.GetColumn(source);
        var targetColumn = Grid.GetColumn(target);
        Grid.SetColumn(source, targetColumn);
        Grid.SetColumn(target, sourceColumn);
        foreach (var grip in OverviewSection.Children.OfType<System.Windows.Controls.Primitives.Thumb>())
        {
            var card = OverviewCards.FirstOrDefault(c => Equals(c.Tag, grip.Tag));
            if (card is not null) Grid.SetColumn(grip, Grid.GetColumn(card));
        }
        await SaveOverviewCardLayoutAsync();
        e.Handled = true;
    }

    private void DashboardCard_Resize(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        if (sender is not System.Windows.Controls.Primitives.Thumb thumb) return;
        var card = OverviewCards.FirstOrDefault(x => (string)x.Tag == (string)thumb.Tag);
        if (card is null) return;
        var width = double.IsNaN(card.Width) ? card.ActualWidth : card.Width;
        card.Width = Math.Clamp(width + e.HorizontalChange, 140, 900);
    }

    private async void DashboardCard_ResizeCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        await SaveOverviewCardLayoutAsync();
    }

    private async Task SaveOverviewCardLayoutAsync()
    {
        var profileId = ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue) return;
        var preferences = await _personalization.LoadDashboardAsync(profileId.Value);
        preferences.CardWidths ??= new Dictionary<string, double>();
        preferences.OverviewCardOrder ??= ["Collection", "Series", "WatchTime", "Storage"];
        preferences.OverviewCardOrder = OverviewCards.OrderBy(Grid.GetColumn)
            .Select(x => (string)x.Tag).ToList();
        preferences.CardWidths = OverviewCards.Where(x => !double.IsNaN(x.Width))
            .ToDictionary(x => (string)x.Tag, x => x.Width);
        await _personalization.SaveDashboardAsync(profileId.Value, preferences);
    }

    private static Border? FindAncestorOverviewCard(DependencyObject? current)
    {
        while (current is not null)
        {
            if (current is Border border && border.Tag is string tag &&
                tag is "Collection" or "Series" or "WatchTime" or "Storage")
                return border;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private static string BuildTasteSummary(MovieTasteProfile profile)
    {
        var parts = new List<string>
        {
            string.Format(T("Based on {0} rated movies and {1} favorite titles"),
                profile.RatedMovieCount.ToString("N0"), profile.FavoriteMovieCount.ToString("N0"))
        };
        if (profile.TopGenres.Count > 0)
            parts.Add(T("Favorite genres") + ": " + string.Join(" · ", profile.TopGenres));
        if (profile.FavoritePeople.Count > 0)
            parts.Add(T("Favorite people") + ": " + string.Join(" · ", profile.FavoritePeople));
        if (profile.AvoidedGenres.Count > 0)
            parts.Add(T("Genres to explore less") + ": " + string.Join(" · ", profile.AvoidedGenres));
        return string.Join("  |  ", parts);
    }

    private static string FormatRecommendationReasons(string? reasons)
    {
        if (string.IsNullOrWhiteSpace(reasons)) return T("Recommended based on your taste profile");
        var output = new List<string>();
        foreach (var reason in reasons.Split(" • ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var prefixes = new[]
            {
                ("Favorite genres: ", T("Favorite genres") + ": "),
                ("Favorite people: ", T("Favorite people") + ": "),
                ("Favorite director/crew: ", T("Favorite director/crew") + ": "),
                ("Familiar cast/crew: ", T("Familiar cast/crew") + ": ")
            };
            var matched = false;
            foreach (var (source, translated) in prefixes)
            {
                if (!reason.StartsWith(source, StringComparison.OrdinalIgnoreCase)) continue;
                output.Add(translated + reason[source.Length..]);
                matched = true;
                break;
            }
            if (matched) continue;
            var exact = reason switch
            {
                "Explicitly favorited movie" => T("You added this movie to favorites"),
                "You liked this recommendation before" => T("You liked this recommendation before"),
                "Highly rated" => T("Highly rated by viewers"),
                "Well rated" => T("Well rated by viewers"),
                "Popular/high-rated discovery candidate" => T("Popular discovery candidate"),
                "Reduced because of previous negative feedback" => T("Lowered because of your previous feedback"),
                _ => T("Recommended based on your taste profile")
            };
            output.Add(exact);
        }
        return string.Join(" • ", output.Take(3));
    }

    private static System.Windows.Media.ImageSource? LoadDashboardPoster(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 180;
            image.UriSource = new Uri(Path.GetFullPath(path));
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch { return null; }
    }

    private async void RefreshRecommendations_Click(object sender, RoutedEventArgs e)
    {
        var profileId = ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue) return;
        try
        {
            var items = await _recommendations.GetRecommendationsAsync(profileId.Value, 8);
            RecommendationsItems.ItemsSource = items.Select(x => new DashboardRecommendationCard
            {
                MovieId = x.MovieId, Title = x.Title, MatchLabel = x.ScoreLabel,
                Reason = FormatRecommendationReasons(x.Reasons), PosterImage = LoadDashboardPoster(x.PosterPath)
            }).ToList();
            var taste = await _recommendations.GetTasteProfileAsync(profileId.Value);
            TasteProfileText.Text = BuildTasteSummary(taste);
            RecommendationsStatusText.Text = string.Format(T("{0} suggestions based on your watch history, ratings and favorites."), items.Count);
        }
        catch (Exception ex) { RecommendationsStatusText.Text = ex.Message; }
    }

    private async void RecommendationLike_Click(object sender, RoutedEventArgs e) =>
        await SaveRecommendationFeedbackAsync(sender, "Like");

    private async void RecommendationSkip_Click(object sender, RoutedEventArgs e) =>
        await SaveRecommendationFeedbackAsync(sender, "NotInterested");

    private async Task SaveRecommendationFeedbackAsync(object sender, string feedback)
    {
        if (sender is not Button button || !int.TryParse(button.Tag?.ToString(), out var movieId) ||
            ActiveProfileContext.Current?.Id is not int profileId) return;
        try
        {
            await _recommendations.SaveRecommendationFeedbackAsync(profileId, "Movie", movieId, feedback);
            await RefreshRecommendations_ClickAsync();
        }
        catch (Exception ex) { RecommendationsStatusText.Text = ex.Message; }
    }

    private async Task RefreshRecommendations_ClickAsync()
    {
        var profileId = ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue) return;
        var items = await _recommendations.GetRecommendationsAsync(profileId.Value, 8);
        RecommendationsItems.ItemsSource = items.Select(x => new DashboardRecommendationCard
        {
            MovieId = x.MovieId, Title = x.Title, MatchLabel = x.ScoreLabel,
            Reason = x.Reasons, PosterImage = LoadDashboardPoster(x.PosterPath)
        }).ToList();
        RecommendationsStatusText.Text = string.Format(T("{0} suggestions based on your watch history, ratings and favorites."), items.Count);
    }

    private sealed class DashboardRecommendationCard
    {
        public int MovieId { get; init; }
        public string Title { get; init; } = "";
        public string MatchLabel { get; init; } = "";
        public string Reason { get; init; } = "";
        public System.Windows.Media.ImageSource? PosterImage { get; init; }
    }

    private async void Customize_Click(object sender, RoutedEventArgs e)
    {
        var profileId = ActiveProfileContext.Current?.Id;
        if (profileId is null)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select an active profile before customizing the dashboard.",
                "Dashboard", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var current = await _personalization.LoadDashboardAsync(profileId.Value);
        var dialog = new MovieManager.Desktop.Views.DashboardCustomizationWindow(profileId.Value, current) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;
        await _personalization.SaveDashboardAsync(profileId.Value, dialog.Preferences);
        await ApplyDashboardPreferencesAsync();
    }

    private void Navigate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string destination })
            NavigationRequested?.Invoke(destination);
    }
}
