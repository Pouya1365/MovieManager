using System.Windows;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class MovieVersionManagerWindow : Window
{
    private readonly int _movieId;
    private readonly MovieVersionManagerService _service = new();
    private IReadOnlyList<MovieVersionCompareRow> _rows = [];

    public MovieVersionManagerWindow(int movieId)
    {
        InitializeComponent();
        _movieId = movieId;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Loading versions and track information...");
            var result = await _service.GetComparisonAsync(_movieId);
            MovieTitleText.Text = $"{result.MovieTitle} · Version Manager / مدیریت نسخه‌ها";
            ProfileText.Text = $"Preferred version is stored separately for profile: {result.ProfileName}";
            _rows = result.Files;
            VersionsGrid.ItemsSource = _rows;
            StatusText.Text = _rows.Count == 0
                ? "No media files are registered for this movie."
                : $"{_rows.Count} file version(s) found. Technical score is a heuristic, not a subjective picture-quality measurement.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not load movie versions.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Version Manager", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void SetPreferred_Click(object sender, RoutedEventArgs e)
    {
        if (VersionsGrid.SelectedItem is not MovieVersionCompareRow selected)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a file first.", "Version Manager",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MovieManager.Localization.LocalizedMessageBox.Show(
            $"Set '{selected.FileName}' as the preferred version for the active profile?",
            "Confirm preferred version", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        try
        {
            IsEnabled = false;
            await _service.SetPreferredAsync(_movieId, selected.FileId);
            await LoadAsync();
            StatusText.Text = $"Preferred version updated for the current profile: {selected.FileName}";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Version Manager", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; }
    }
}
