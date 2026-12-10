using System.Windows;
using System.Windows.Controls;
using MovieManager.Core.Entities;
using MovieManager.Modules.Movies.Services;
using MovieManager.Modules.Movies.Models;

using MovieManager.Modules.Settings.Services;
namespace MovieManager.Modules.Movies.Views;

public partial class DiscoveryView : UserControl
{
    private readonly MovieRecommendationService _service = new();
    private bool _loadingProfiles;
    private bool _loadingRecommendations;
    private IReadOnlyList<MovieRecommendationItem> _allRecommendations = [];

    public DiscoveryView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            await ApplyDesignPresentationAsync();
            await LoadProfilesAsync();
        };
    }

    private async Task ApplyDesignPresentationAsync()
    {
        try
        {
            var settings = await new SettingsService().LoadAsync();
            var style = settings.DesignStyle ?? "CinemaPremium";
            var horizontal = style == "ModernStreaming";
            var dense = style is "ProfessionalStudio" or "MonochromePro";
            if (FindResource("RecommendationTemplate") is DataTemplate template)
            {
                // The template remains shared; presentation density is applied to the host panel.
                RecommendationsList.ItemTemplate = template;
            }
            if (horizontal)
            {
                var panel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(StackPanel)));
                var factory = new FrameworkElementFactory(typeof(StackPanel));
                factory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
                panel = new ItemsPanelTemplate(factory);
                RecommendationsList.ItemsPanel = panel;
                ScrollViewer.SetHorizontalScrollBarVisibility(RecommendationsList, ScrollBarVisibility.Auto);
                ScrollViewer.SetVerticalScrollBarVisibility(RecommendationsList, ScrollBarVisibility.Disabled);
                RecommendationsList.Height = 370;
            }
            else
            {
                var factory = new FrameworkElementFactory(typeof(WrapPanel));
                RecommendationsList.ItemsPanel = new ItemsPanelTemplate(factory);
                ScrollViewer.SetHorizontalScrollBarVisibility(RecommendationsList, ScrollBarVisibility.Disabled);
                ScrollViewer.SetVerticalScrollBarVisibility(RecommendationsList, ScrollBarVisibility.Auto);
                RecommendationsList.ClearValue(HeightProperty);
            }
            RecommendationsList.Margin = dense ? new Thickness(-3) :
                style is "AppleMinimal" or "OceanGlass" or "NordicLight" ? new Thickness(5) : new Thickness(0);
        }
        catch
        {
            // Keep the default recommendation layout if settings are unavailable.
        }
    }

    private async Task LoadProfilesAsync()
    {
        try
        {
            _loadingProfiles = true;
            var profiles = await _service.GetProfilesAsync();
            ProfileBox.ItemsSource = profiles;
            ProfileBox.SelectedItem = profiles.FirstOrDefault();
            if (profiles.Count == 0)
                StatusText.Text = "پروفایلی پیدا نشد. ابتدا یک پروفایل بسازید.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "بارگذاری پروفایل‌ها ممکن نشد.";
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Discover", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _loadingProfiles = false; }

        if (ProfileBox.SelectedItem is UserProfile profile)
            await LoadRecommendationsAsync(profile.Id);
    }

    private async void Profile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingProfiles || ProfileBox.SelectedItem is not UserProfile profile) return;
        await LoadRecommendationsAsync(profile.Id);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileBox.SelectedItem is UserProfile profile)
            await LoadRecommendationsAsync(profile.Id);
    }

    private void Mood_Changed(object sender, SelectionChangedEventArgs e) => ApplyMoodFilter();

    private void ApplyMoodFilter()
    {
        if (MoodBox?.SelectedItem is not ComboBoxItem selected) return;
        var mood = selected.Tag?.ToString() ?? "Any";
        if (mood == "Any")
        {
            RecommendationsList?.ItemsSource = _allRecommendations;
            RecommendationCount?.Text = $"{_allRecommendations.Count} پیشنهاد";
            return;
        }

        var terms = mood switch
        {
            "FeelGood" => new[] { "comedy", "family", "animation", "adventure", "music" },
            "MindBending" => new[] { "science fiction", "sci-fi", "mystery", "thriller", "fantasy" },
            "Suspense" => new[] { "thriller", "mystery", "crime", "horror" },
            "Action" => new[] { "action", "adventure", "war" },
            "Romance" => new[] { "romance", "romantic" },
            "SciFi" => new[] { "science fiction", "sci-fi" },
            "Drama" => new[] { "drama", "history", "biography" },
            "Horror" => new[] { "horror", "thriller" },
            _ => Array.Empty<string>()
        };
        var filtered = _allRecommendations.Where(item =>
            terms.Any(term => (item.Genres ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase))).ToList();
        RecommendationsList.ItemsSource = filtered;
        RecommendationCount.Text = $"{filtered.Count} پیشنهاد";
        StatusText.Text = filtered.Count == 0
            ? "فیلم پیشنهادی مطابق این حال‌وهوا پیدا نشد؛ حال‌وهوای دیگری انتخاب کنید."
            : $"نمایش {filtered.Count} پیشنهاد با حال‌وهوای انتخاب‌شده.";
    }

    private async void Feedback_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileBox.SelectedItem is not UserProfile profile || sender is not Button button ||
            button.Tag is not int movieId)
            return;

        // UI captions are localized; never identify a feedback action from the button text.
        var feedbackType = button.Name switch
        {
            "LikeFeedbackButton" => "Like",
            "DislikeFeedbackButton" => "Dislike",
            "NotInterestedFeedbackButton" => "NotInterested",
            _ => null
        };
        if (feedbackType is null) return;

        try
        {
            await _service.SaveRecommendationFeedbackAsync(profile.Id, "Movie", movieId, feedbackType);
            await LoadRecommendationsAsync(profile.Id);
            StatusText.Text = feedbackType switch
            {
                "Like" => "ثبت شد؛ فیلم‌های مشابه بیشتر پیشنهاد می‌شوند.",
                "Dislike" => "ثبت شد؛ فیلم‌های مشابه کمتر پیشنهاد می‌شوند.",
                _ => "این فیلم از پیشنهادهای بعدی حذف شد."
            };
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Recommendation feedback", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task LoadRecommendationsAsync(int profileId)
    {
        if (_loadingRecommendations) return;
        try
        {
            _loadingRecommendations = true;
            StatusText.Text = "در حال یافتن فیلم‌های متناسب با این پروفایل...";
            var items = await _service.GetRecommendationsAsync(profileId);
            _allRecommendations = items;
            ApplyMoodFilter();
            StatusText.Text = items.Count == 0
                ? "فیلم تماشانشده‌ای پیدا نشد. فیلم‌های جدید اضافه کنید یا به فیلم‌های دیده‌شده امتیاز بدهید."
                : "پیشنهادها بر اساس ژانر، بازیگران و عوامل، امتیازها و فیلم‌های جدید هستند.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "دریافت پیشنهادها ناموفق بود.";
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Discover", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _loadingRecommendations = false; }
    }
}
