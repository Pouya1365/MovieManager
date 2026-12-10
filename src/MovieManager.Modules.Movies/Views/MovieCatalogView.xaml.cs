using System.Windows;
using System.Windows.Controls;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Repositories;
using MovieManager.Modules.Movies.ViewModels;
using MovieManager.Modules.Media.Views;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Profiles.Services;
using MovieManager.Modules.Settings.Services;
using Microsoft.EntityFrameworkCore;
using System.IO;
using System.Globalization;
using MovieManager.Modules.Metadata.Services;

namespace MovieManager.Modules.Movies.Views;

public partial class MovieCatalogView : UserControl
{
    private readonly MovieRepository _repository = new();
    private readonly ProfileWatchDashboardService _watchService = new();
    private readonly MovieCatalogViewModel _viewModel = new();
    private bool _isLoading;
    private bool _allowAdaptivePalette;

    public MovieCatalogView()
    {
        InitializeComponent();
        MoviesGrid.ItemsSource = _viewModel.Movies;
        Gallery3D.Bind(MoviesGrid, item => (item as MovieRow)?.PosterPath, item => (item as MovieRow)?.Title ?? "");
        MoviesGrid.SelectionChanged += (_,_) => { if(_allowAdaptivePalette && MoviesGrid.SelectedItem is MovieRow selected) MovieManager.Themes.AdaptiveArtworkPalette.Apply(selected.PosterPath ?? selected.BackdropPath); };
        Loaded += async (_, _) =>
        {
            await ApplySavedPresentationAsync();
            await ReloadAsync();
        };
    }

    private async Task ApplySavedPresentationAsync()
    {
        try
        {
            var settings = await new SettingsService().LoadAsync();
            _allowAdaptivePalette = !settings.UseDesignPalette;
            var layout = LibraryLayouts.Get(false, settings.PosterLayout);
            Gallery3D.Visibility = layout.Id is "CoverFlow" or "WideCoverFlow" ? Visibility.Visible : Visibility.Collapsed;
            LibraryLayouts.Apply(MoviesGrid, layout, settings, false);
            PresentationStyleText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Layout." + layout.Id);
            MoviesGrid.ClearValue(HeightProperty);
        }
        catch
        {
            // Keep the default poster gallery if a preference cannot be loaded.
        }
    }

    private async Task ReloadAsync()
    {
        if (_isLoading) return;
        _isLoading = true;
        try
        {
            var movies = await _repository.SearchAsync(SearchBox.Text);
            var profileId = ActiveProfileContext.Current?.Id;
            if (!profileId.HasValue)
            {
                await using var profileDb = DatabaseBootstrapper.CreateContext();
                profileId = await profileDb.UserProfiles.AsNoTracking().OrderBy(x => x.Id)
                    .Select(x => (int?)x.Id).FirstOrDefaultAsync();
            }
            IReadOnlyDictionary<int, string>? profileStatuses = null;
            if (profileId.HasValue)
            {
                await using var stateDb = DatabaseBootstrapper.CreateContext();
                profileStatuses = await stateDb.ProfileCatalogWatchStates.AsNoTracking()
                    .Where(x => x.ProfileId == profileId.Value && x.CatalogType == "Movie")
                    .ToDictionaryAsync(x => x.CatalogItemId, x => x.Status);
            }
            // Use the independently saved custom/Persian artwork in the catalog.
            // The original Movie.PosterPath is NEVER changed by this display override.
            var preferredPosters = new Dictionary<int, string>();
            var movieIds = movies.Select(x => x.Id).ToArray();
            if (movieIds.Length > 0)
            {
                await using var posterDb = DatabaseBootstrapper.CreateContext();
                var savedPosters = await posterDb.PosterAssets.AsNoTracking()
                    .Where(x => x.CatalogType == "Movie" && x.AssetType == "Poster" &&
                                x.LanguageCode == "fa" && movieIds.Contains(x.CatalogItemId))
                    .OrderByDescending(x => x.DownloadedUtc).ThenByDescending(x => x.Id)
                    .Select(x => new { x.CatalogItemId, x.LocalPath })
                    .ToListAsync();
                foreach (var item in savedPosters)
                    if (!preferredPosters.ContainsKey(item.CatalogItemId) && File.Exists(item.LocalPath))
                        preferredPosters[item.CatalogItemId] = item.LocalPath;
            }
            // The poster badge must reflect the latest persisted rank, not IMDb rating or popularity.
            // A later empty value explicitly clears the rank.
            var top250Ranks = new Dictionary<int, int>();
            if (movieIds.Length > 0)
            {
                await using var rankDb = DatabaseBootstrapper.CreateContext();
                var rankEntries = await rankDb.MetadataRecords.AsNoTracking()
                    .Where(x => x.CatalogType == "Movie" && x.FieldName == "ImdbTopRank"
                                && movieIds.Contains(x.CatalogItemId))
                    .Select(x => new { x.Id, x.CatalogItemId, x.FieldValue, x.RetrievedUtc })
                    .ToListAsync();
                foreach (var latest in rankEntries.GroupBy(x => x.CatalogItemId)
                    .Select(g => g.OrderByDescending(x => x.RetrievedUtc)
                                  .ThenByDescending(x => x.Id).First()))
                {
                    if (int.TryParse(latest.FieldValue, NumberStyles.Integer, CultureInfo.InvariantCulture,
                            out var rank) && rank is >= 1 and <= 250)
                        top250Ranks[latest.CatalogItemId] = rank;
                }
            }
            _viewModel.SetMovies(movies, MovieManager.Localization.LocalizationService.Current.Language, profileStatuses, preferredPosters, top250Ranks);
            MoviesGrid.ItemsSource = _viewModel.Movies;
        Gallery3D.Bind(MoviesGrid, item => (item as MovieRow)?.PosterPath, item => (item as MovieRow)?.Title ?? "");
        MoviesGrid.SelectionChanged += (_,_) => { if(_allowAdaptivePalette && MoviesGrid.SelectedItem is MovieRow selected) MovieManager.Themes.AdaptiveArtworkPalette.Apply(selected.PosterPath ?? selected.BackdropPath); };
            EmptyStateControl.Visibility = movies.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Gallery3D.Refresh();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Movie Manager", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _isLoading = false; }
    }

    private async Task SetSelectedMovieWatchedAsync(bool watched)
    {
        if (MoviesGrid.SelectedItem is not MovieRow selected)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie first.", "Watch status",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            var profileId = ActiveProfileContext.Current?.Id;
            if (!profileId.HasValue)
            {
                await using var db = DatabaseBootstrapper.CreateContext();
                profileId = await db.UserProfiles.AsNoTracking().OrderBy(x => x.Id)
                    .Select(x => (int?)x.Id).FirstOrDefaultAsync();
            }
            if (!profileId.HasValue) throw new InvalidOperationException("No profile is available.");
            await _watchService.SetWatchedAsync(profileId.Value, "Movie", selected.Id, watched);
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Watch status", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void MarkMovieWatched_Click(object sender, RoutedEventArgs e) =>
        await SetSelectedMovieWatchedAsync(true);

    private async void MarkMovieUnwatched_Click(object sender, RoutedEventArgs e) =>
        await SetSelectedMovieWatchedAsync(false);

    private void MoviesGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (MoviesGrid.SelectedItem is not MovieRow selected) return;
        var details = new MovieDetailsWindow(selected.Id) { Owner = Window.GetWindow(this) };
        details.ShowDialog();
    }

    private async void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) await ReloadAsync();
    }

    private void PlayMovie_Click(object sender, RoutedEventArgs e)
    {
        if (MoviesGrid.SelectedItem is not MovieRow selected)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie first.", "Smart Playback",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var window = new PlaybackWindow(selected.Id) { Owner = Window.GetWindow(this) };
        window.Show();
    }

    private void CompareMovies_Click(object sender, RoutedEventArgs e)
    {
        var selected = MoviesGrid.SelectedItems.Cast<MovieRow>().Take(3).ToList();
        if (selected.Count != 2)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select exactly two movies to compare.", "Movie Comparison",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var window = new MovieComparisonWindow(selected[0].Id, selected[1].Id) { Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }

    private void LibraryHealth_Click(object sender, RoutedEventArgs e)
    {
        var window = new MovieLibraryHealthWindow { Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }

    private async void AddMovie_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new MovieEditorWindow { Owner = Window.GetWindow(this), Title = "Add movie" };
        if (dialog.ShowDialog() == true && dialog.Movie is not null)
        {
            try
            {
                await _repository.AddAsync(dialog.Movie, budget: dialog.BudgetEdit, worldwideGross: dialog.WorldwideGrossEdit);
                await dialog.SaveImdbTopRankAsync();
                await dialog.SaveMovieFilePathsAsync();
                if (dialog.SpokenLanguagesWasEdited)
                    await dialog.SaveSpokenLanguagesAsync();
                if (dialog.PersianPosterWasEdited)
                    await PersianPosterEditorService.SaveAsync(dialog.Movie.Id, dialog.PersianPosterEdit);
                await ReloadAsync();
                await dialog.CaptureSelectedBaselinesAsync();
                await MoviePostSaveActions.RunAnalysisAsync(dialog.Movie.Id);
            }
            catch (Exception ex) { MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Movie Manager", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
    }

    private async void EditMovie_Click(object sender, RoutedEventArgs e)
    {
        if (MoviesGrid.SelectedItem is not MovieRow selected)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie first.", "Movie Manager", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var existing = await _repository.GetDetailsAsync(selected.Id);
        if (existing is null) { await ReloadAsync(); return; }

        var profileId = ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue)
        {
            await using var profileDb = DatabaseBootstrapper.CreateContext();
            profileId = await profileDb.UserProfiles.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync();
        }
        if (profileId.HasValue)
        {
            await using var stateDb = DatabaseBootstrapper.CreateContext();
            existing.WatchStatus = await stateDb.ProfileCatalogWatchStates.AsNoTracking()
                .Where(x => x.ProfileId == profileId.Value && x.CatalogType == "Movie" &&
                    x.CatalogItemId == selected.Id)
                .Select(x => x.Status).FirstOrDefaultAsync() ?? "PlanToWatch";
        }

        var dialog = new MovieEditorWindow(existing) { Owner = Window.GetWindow(this), Title = "Edit movie" };
        var accepted = dialog.ShowDialog() == true;
        if (!accepted || dialog.Movie is null)
        {
            if (dialog.MetadataWasRefreshed) await ReloadAsync();
            return;
        }
        try
        {
            await _repository.UpdateAsync(dialog.Movie, budget: dialog.BudgetEdit, worldwideGross: dialog.WorldwideGrossEdit);
            await dialog.SaveImdbTopRankAsync();
                await dialog.SaveMovieFilePathsAsync();
            if (dialog.RelatedMetadataWasEdited)
                await dialog.SaveRelatedMetadataAsync();
            if (dialog.SpokenLanguagesWasEdited)
                await dialog.SaveSpokenLanguagesAsync();
            if (dialog.PersianPosterWasEdited)
                await PersianPosterEditorService.SaveAsync(dialog.Movie.Id, dialog.PersianPosterEdit);
            if (profileId.HasValue)
                await _watchService.SetStatusAsync(profileId.Value, "Movie",
                    selected.Id, dialog.Movie.WatchStatus);
            await ReloadAsync();
            await dialog.CaptureSelectedBaselinesAsync();
            await MoviePostSaveActions.RunAnalysisAsync(dialog.Movie.Id, onlyIfMissing: true);
        }
        catch (Exception ex) { MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Movie Manager", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async void DeleteMovie_Click(object sender, RoutedEventArgs e)
    {
        if (MoviesGrid.SelectedItem is not MovieRow selected)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie first.", "Movie Manager", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var answer = MovieManager.Localization.LocalizedMessageBox.Show($"Delete '{selected.Title}' from your library?", "Confirm delete",
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        try { await _repository.DeleteAsync(selected.Id); await ReloadAsync(); }
        catch (Exception ex) { MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Movie Manager", MessageBoxButton.OK, MessageBoxImage.Error); }
    }
}
