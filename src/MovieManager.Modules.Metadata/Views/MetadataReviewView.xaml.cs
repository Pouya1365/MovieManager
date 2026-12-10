using System.Windows;
using System.Windows.Controls;
using MovieManager.Modules.Metadata.Models;
using MovieManager.Modules.Metadata.Services;

namespace MovieManager.Modules.Metadata.Views;

public partial class MetadataReviewView : UserControl
{
    private readonly MetadataReviewService _service = new();
    private bool _loading;

    public MetadataReviewView()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadMoviesAsync();
    }

    private async Task LoadMoviesAsync()
    {
        try
        {
            _loading = true;
            var previousId = (MovieBox.SelectedItem as MetadataMovieChoice)?.Id;
            var movies = await _service.GetMoviesAsync();
            MovieBox.ItemsSource = movies;
            if (previousId.HasValue)
                MovieBox.SelectedItem = movies.FirstOrDefault(x => x.Id == previousId.Value);
            if (MovieBox.SelectedItem is null && MovieBox.Items.Count > 0)
                MovieBox.SelectedIndex = 0;
            await LoadSelectedMovieAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Metadata Review", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _loading = false; }
    }

    private async void Movie_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && IsLoaded)
            await LoadSelectedMovieAsync();
    }

    private async Task LoadSelectedMovieAsync()
    {
        if (MovieBox.SelectedItem is not MetadataMovieChoice movie)
        {
            ComparisonGrid.ItemsSource = null;
            HistoryGrid.ItemsSource = null;
            LockSummary.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("");
            return;
        }

        try
        {
            var rows = await _service.GetComparisonAsync(movie.Id);
            ComparisonGrid.ItemsSource = rows;
            HistoryGrid.ItemsSource = await _service.GetHistoryAsync(movie.Id);
            LockSummary.Text = $"{rows.Count(x => x.IsLocked)} protected field(s)";
            StatusText.Text = $"Loaded metadata comparison for {movie.Title}.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not load comparison.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Metadata Review", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await LoadMoviesAsync();

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (MovieBox.SelectedItem is not MetadataMovieChoice movie ||
            ComparisonGrid.SelectedItem is not MetadataReviewRow row)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie and a metadata field first.", "Metadata Review",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            ComparisonGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            ComparisonGrid.CommitEdit(DataGridEditingUnit.Row, true);
            await _service.ApplyAsync(movie.Id, row);
            await LoadSelectedMovieAsync();
            StatusText.Text = $"{row.DisplayName} updated and protected from automatic refresh.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Metadata Review", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void RestoreHistory_Click(object sender, RoutedEventArgs e)
    {
        if (MovieBox.SelectedItem is not MetadataMovieChoice movie ||
            HistoryGrid.SelectedItem is not MetadataHistoryRow history)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie and a history entry first.", "Restore history",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (string.IsNullOrWhiteSpace(history.OldValue))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("The selected history entry has no previous value to restore.",
                "Restore history", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (MovieManager.Localization.LocalizedMessageBox.Show(
            $"Restore '{history.FieldName}' to its value before this change?\\n\\n{history.OldValue}",
            "Confirm restore", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        try
        {
            await _service.RestoreHistoryEntryAsync(movie.Id, history);
            await LoadSelectedMovieAsync();
            StatusText.Text = $"{history.FieldName} restored. A new history entry was recorded.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Restore history", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ReleaseLock_Click(object sender, RoutedEventArgs e)
    {
        if (MovieBox.SelectedItem is not MetadataMovieChoice movie ||
            ComparisonGrid.SelectedItem is not MetadataReviewRow row)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a protected metadata field first.", "Metadata Review",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!row.IsLocked)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("The selected field is not protected.", "Metadata Review",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MovieManager.Localization.LocalizedMessageBox.Show($"Allow future metadata refreshes to update '{row.DisplayName}'?",
            "Release protection", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        try
        {
            await _service.ReleaseLockAsync(movie.Id, row.FieldName);
            await LoadSelectedMovieAsync();
            StatusText.Text = $"Protection released for {row.DisplayName}.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Metadata Review", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
