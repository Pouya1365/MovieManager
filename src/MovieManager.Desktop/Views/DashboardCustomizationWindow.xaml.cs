using System.Windows;
using MovieManager.Desktop.Services;

namespace MovieManager.Desktop.Views;

public partial class DashboardCustomizationWindow : Window
{
    public DashboardWidgetPreferences Preferences { get; private set; }
    private readonly int _profileId;
    private readonly CinemaPersonalizationService _personalization = new();
    private static string T(string value) => MovieManager.Localization.LocalizationService.Current.TranslateText(value);
    private static readonly string[] SectionKeys = ["Overview", "Storage", "Upcoming", "Recommendations"];
    private string DisplaySection(string key) => key switch
    {
        "Overview" => T("Overview"),
        "Storage" => T("Storage"),
        "Upcoming" => T("Upcoming"),
        _ => T("Recommendations")
    };
    private string KeyFromDisplay(string value) => SectionKeys.FirstOrDefault(x => DisplaySection(x) == value) ?? "Overview";

    public DashboardCustomizationWindow(int profileId, DashboardWidgetPreferences preferences)
    {
        InitializeComponent();
        _profileId = profileId;
        Preferences = preferences;
        Loaded += async (_, _) => await LoadPresetNamesAsync();
        OverviewBox.IsChecked = preferences.ShowOverview;
        StorageBox.IsChecked = preferences.ShowStorageHealth;
        AttentionBox.IsChecked = preferences.ShowLibraryAttention;
        UpcomingBox.IsChecked = preferences.ShowUpcoming;
        ShortcutsBox.IsChecked = preferences.ShowShortcuts;
        SummaryBox.IsChecked = preferences.ShowPersonalSummary;
        RecommendationsBox.IsChecked = preferences.ShowRecommendations;
        var order = (preferences.SectionOrder ?? ["Overview", "Storage", "Upcoming", "Recommendations"])
            .Where(SectionKeys.Contains).Distinct().ToList();
        foreach (var key in SectionKeys) if (!order.Contains(key)) order.Add(key);
        SectionOrderList.ItemsSource = order.Select(DisplaySection).ToList();
        if (SectionOrderList.Items.Count > 0) SectionOrderList.SelectedIndex = 0;
        CardSizeBox.SelectedIndex = preferences.CardSize switch { "Compact" => 0, "Large" => 2, _ => 1 };
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        Preferences = new DashboardWidgetPreferences();
        OverviewBox.IsChecked = StorageBox.IsChecked = AttentionBox.IsChecked =
            UpcomingBox.IsChecked = ShortcutsBox.IsChecked = SummaryBox.IsChecked = RecommendationsBox.IsChecked = true;
        SectionOrderList.ItemsSource = SectionKeys.Select(DisplaySection).ToList();
        SectionOrderList.SelectedIndex = 0;
        CardSizeBox.SelectedIndex = 1;
    }

    private void MoveSectionUp_Click(object sender, RoutedEventArgs e) => MoveSection(-1);
    private void MoveSectionDown_Click(object sender, RoutedEventArgs e) => MoveSection(1);

    private void MoveSection(int direction)
    {
        if (SectionOrderList.SelectedItem is not string selected) return;
        var items = SectionOrderList.Items.Cast<string>().ToList();
        var index = items.IndexOf(selected);
        var target = index + direction;
        if (target < 0 || target >= items.Count) return;
        (items[index], items[target]) = (items[target], items[index]);
        SectionOrderList.ItemsSource = items;
        SectionOrderList.SelectedItem = selected;
    }

    private async Task LoadPresetNamesAsync()
    {
        try
        {
            var presets = await _personalization.LoadDashboardPresetsAsync(_profileId);
            PresetBox.ItemsSource = presets.Keys.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Dashboard presets",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void SavePreset_Click(object sender, RoutedEventArgs e)
    {
        var name = PresetBox.Text.Trim();
        if (name.Length < 2)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Enter a preset name with at least two characters.",
                "Dashboard presets", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            await _personalization.SaveDashboardPresetAsync(_profileId, name, BuildPreferences());
            await LoadPresetNamesAsync();
            PresetBox.SelectedItem = name;
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Dashboard presets",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void LoadPreset_Click(object sender, RoutedEventArgs e)
    {
        if (PresetBox.SelectedItem is not string name) return;
        try
        {
            var presets = await _personalization.LoadDashboardPresetsAsync(_profileId);
            if (!presets.TryGetValue(name, out var preset)) return;
            Preferences = preset;
            ApplyPreferencesToControls(preset);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Dashboard presets",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ApplyPreferencesToControls(DashboardWidgetPreferences preferences)
    {
        OverviewBox.IsChecked = preferences.ShowOverview;
        StorageBox.IsChecked = preferences.ShowStorageHealth;
        AttentionBox.IsChecked = preferences.ShowLibraryAttention;
        UpcomingBox.IsChecked = preferences.ShowUpcoming;
        ShortcutsBox.IsChecked = preferences.ShowShortcuts;
        SummaryBox.IsChecked = preferences.ShowPersonalSummary;
        RecommendationsBox.IsChecked = preferences.ShowRecommendations;
        var order = (preferences.SectionOrder ?? []).Where(SectionKeys.Contains).Distinct().ToList();
        foreach (var key in SectionKeys) if (!order.Contains(key)) order.Add(key);
        SectionOrderList.ItemsSource = order.Select(DisplaySection).ToList();
        if (SectionOrderList.Items.Count > 0) SectionOrderList.SelectedIndex = 0;
        CardSizeBox.SelectedIndex = preferences.CardSize switch { "Compact" => 0, "Large" => 2, _ => 1 };
    }

    private DashboardWidgetPreferences BuildPreferences() => new()
    {
        ShowOverview = OverviewBox.IsChecked == true,
        ShowStorageHealth = StorageBox.IsChecked == true,
        ShowLibraryAttention = AttentionBox.IsChecked == true,
        ShowUpcoming = UpcomingBox.IsChecked == true,
        ShowShortcuts = ShortcutsBox.IsChecked == true,
        ShowPersonalSummary = SummaryBox.IsChecked == true,
        ShowRecommendations = RecommendationsBox.IsChecked == true,
        OverviewCardOrder = Preferences.OverviewCardOrder ?? ["Collection", "Series", "WatchTime", "Storage"],
        CardWidths = Preferences.CardWidths ?? new Dictionary<string, double>(),
        SectionOrder = SectionOrderList.Items.Cast<string>().Select(KeyFromDisplay).ToList(),
        CardSize = (CardSizeBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Normal"
    };

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        Preferences = BuildPreferences();
        DialogResult = true;
    }
}
