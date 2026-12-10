using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Metadata.Views;
using MovieManager.Desktop.Services;
using MovieManager.Modules.Media.Views;

namespace MovieManager.Desktop.Views;

public partial class CinemaArchiveSuiteWindow : Window
{
    private readonly CinemaArchiveSuiteService _service = new();
    private List<ChoiceItem> _movies = [];
    private List<ChoiceItem> _people = [];
    private List<ChoiceItem> _series = [];
    private List<ChoiceItem> _episodes = [];
    private List<ChoiceItem> _movieFiles = [];
    private List<ChoiceItem> _episodeFiles = [];
    private List<CharacterRow> _characters = [];
    private int? _editingCharacterId;

    public CinemaArchiveSuiteWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAllAsync();
    }

    private async Task RefreshAllAsync()
    {
        try
        {
            IsEnabled = false; StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Loading cinema archive data…");
            _movies = await _service.GetMoviesAsync(); _people = await _service.GetPeopleAsync(); _series = await _service.GetSeriesAsync();
            _movieFiles = await _service.GetMovieFilesAsync(); _episodeFiles = await _service.GetEpisodeFilesAsync(); _episodes = await _service.GetEpisodeChoicesAsync();
            EditionMovieBox.ItemsSource = _movies; AwardPersonBox.ItemsSource = _people; AwardMovieBox.ItemsSource = _movies;
            CharacterMovieBox.ItemsSource = _movies; CharacterPersonBox.ItemsSource = _people; CharacterEpisodeBox.ItemsSource = _episodes;
            LocationMovieBox.ItemsSource = _movies; LocationSeriesBox.ItemsSource = _series;
            BookmarkMovieFileBox.ItemsSource = _movieFiles; BookmarkEpisodeFileBox.ItemsSource = _episodeFiles;
            if (_movies.Count > 0) { EditionMovieBox.SelectedIndex = 0; CharacterMovieBox.SelectedIndex = 0; LocationMovieBox.SelectedIndex = 0; }
            if (_people.Count > 0) AwardPersonBox.SelectedIndex = 0;
            if (_movies.Count > 0) AwardMovieBox.SelectedIndex = 0;
            if (_series.Count > 0) LocationSeriesBox.SelectedIndex = 0;
            if (_episodes.Count > 0) CharacterEpisodeBox.SelectedIndex = 0;
            if (_movieFiles.Count > 0) BookmarkMovieFileBox.SelectedIndex = 0;
            if (_episodeFiles.Count > 0) BookmarkEpisodeFileBox.SelectedIndex = 0;
            await RefreshCharactersAsync(); await RefreshAwardsAsync(); await RefreshLocationsAsync(); await RefreshBookmarksAsync();
            await RefreshEditionChoicesAsync();
            StatusText.Text = $"Loaded {_movies.Count} movies, {_people.Count} people, {_movieFiles.Count} movie files and {_episodeFiles.Count} episode files.";
        }
        catch (Exception ex) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not load archive data: ") + ex.Message; }
        finally { IsEnabled = true; }
    }

    private async Task RefreshCharactersAsync()
    {
        _characters = await _service.GetCharactersAsync();
        CharactersGrid.ItemsSource = _characters;
        var choices = _characters.Select(x => new ChoiceItem(x.Id, x.English + (string.IsNullOrWhiteSpace(x.Persian) ? "" : " · " + x.Persian))).ToList();
        CharacterBox.ItemsSource = choices; RelationshipTargetBox.ItemsSource = choices;
        if (choices.Count > 0) { CharacterBox.SelectedIndex = 0; RelationshipTargetBox.SelectedIndex = 0; }
    }

    private async Task RefreshAwardsAsync() => AwardsGrid.ItemsSource = await _service.GetAwardsAsync();
    private async Task RefreshLocationsAsync()
    {
        var rows = await _service.GetLocationsAsync(); LocationsGrid.ItemsSource = rows;
        var choices = rows.Select(x => new ChoiceItem(x.Id, x.English + (string.IsNullOrWhiteSpace(x.City) ? "" : " · " + x.City))).ToList();
        LocationBox.ItemsSource = choices; if (choices.Count > 0) LocationBox.SelectedIndex = 0;
    }
    private async Task RefreshBookmarksAsync() => BookmarksGrid.ItemsSource = await _service.GetBookmarksAsync();
    private async Task RefreshEditionChoicesAsync()
    {
        if (EditionMovieBox.SelectedValue is not int movieId) return;
        EditionVersionBox.ItemsSource = await _service.GetMovieVersionsAsync(movieId);
        EditionFileBox.ItemsSource = await _service.GetMovieFilesForMovieAsync(movieId);
        if (EditionVersionBox.Items.Count > 0) EditionVersionBox.SelectedIndex = 0;
        if (EditionFileBox.Items.Count > 0) EditionFileBox.SelectedIndex = 0;
    }

    private async void RefreshAll_Click(object sender, RoutedEventArgs e) => await RefreshAllAsync();
    private void OpenIntegrity_Click(object sender, RoutedEventArgs e) => new MediaIntegrityWindow { Owner = this }.ShowDialog();
    private void OpenDeepIntegrity_Click(object sender, RoutedEventArgs e) => new MediaLibraryIntelligenceWindow { Owner = this }.ShowDialog();
    private void OpenRelocation_Click(object sender, RoutedEventArgs e) => new MediaMigrationWindow { Owner = this }.ShowDialog();
    private void OpenDuplicateAnalysis_Click(object sender, RoutedEventArgs e) => new MediaOptimizerWindow { Owner = this }.ShowDialog();

    private async void EditionMovie_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) await RefreshEditionChoicesAsync();
    }

    private void CompareEdition_Click(object sender, RoutedEventArgs e)
    {
        if (EditionMovieBox.SelectedValue is not int movieId) { MovieManager.Localization.LocalizedMessageBox.Show("Select a movie first."); return; }
        new MovieVersionManagerWindow(movieId) { Owner = this }.ShowDialog();
    }

    private async void AddEdition_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (EditionMovieBox.SelectedValue is not int movieId) throw new InvalidOperationException("Select a movie first.");
            int? runtime = int.TryParse(EditionRuntimeBox.Text, out var r) && r > 0 ? r : null;
            await _service.AddEditionAsync(movieId, EditionLabelBox.Text, EditionNameBox.Text, runtime,
                EditionResolutionBox.Text, EditionCodecBox.Text, EditionHdrBox.Text);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Edition saved. Existing media files were not modified.");
            EditionLabelBox.Clear(); EditionNameBox.Clear(); EditionRuntimeBox.Clear(); await RefreshEditionChoicesAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void AssignEditionFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (EditionMovieBox.SelectedValue is not int movieId || EditionFileBox.SelectedValue is not int fileId || EditionVersionBox.SelectedValue is not int versionId)
                throw new InvalidOperationException("Select a movie, file and edition.");
            await _service.AssignMovieFileToVersionAsync(movieId, fileId, versionId);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Media file assigned to the selected edition. File content was not changed.");
            await RefreshEditionChoicesAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void AddPersonAward_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AwardPersonBox.SelectedValue is not int personId) throw new InvalidOperationException("Select a person first.");
            await _service.AddPersonAwardAsync(personId, AwardOrgBox.Text, AwardOrgFaBox.Text, AwardYearBox.Text,
                AwardCategoryBox.Text, AwardWorkBox.Text, AwardWinnerBox.IsChecked == true, AwardSourceUrlBox.Text);
            await RefreshAwardsAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Person award saved without duplicating an existing record.");
        }
        catch (Exception ex) { ShowError(ex); }
    }
    private async void OpenMovieAwardsPreview_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AwardMovieBox.SelectedValue is not int movieId) throw new InvalidOperationException("Select a movie first.");
            await using var db = DatabaseBootstrapper.CreateContext();
            var imdbId = await db.Movies.AsNoTracking().Where(x => x.Id == movieId).Select(x => x.ImdbId).FirstOrDefaultAsync();
            if (string.IsNullOrWhiteSpace(imdbId)) throw new InvalidOperationException("The selected movie has no IMDb ID. Add it in Metadata first.");
            new AwardsReviewWindow(movieId, imdbId) { Owner = this }.ShowDialog();
            await RefreshAwardsAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void AddMovieAward_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AwardMovieBox.SelectedValue is not int movieId) throw new InvalidOperationException("Select a movie first.");
            bool? winner = AwardWinnerBox.IsChecked == true ? true : false;
            await _service.AddMovieAwardAsync(movieId, AwardOrgBox.Text, AwardOrgFaBox.Text, MovieAwardNameBox.Text, AwardYearBox.Text,
                AwardCategoryBox.Text, AwardWorkBox.Text, winner, MovieAwardProviderBox.Text, AwardSourceUrlBox.Text);
            await RefreshAwardsAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Movie award record saved.");
        }
        catch (Exception ex) { ShowError(ex); }
    }
    private async void RefreshAwards_Click(object sender, RoutedEventArgs e) => await RefreshAwardsAsync();

    private async void SaveCharacter_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _service.SaveCharacterAsync(_editingCharacterId, CharacterEnglishBox.Text, CharacterPersianBox.Text,
                CharacterBioEnBox.Text, CharacterBioFaBox.Text);
            await RefreshCharactersAsync(); StatusText.Text = _editingCharacterId.HasValue ? "Character updated." : "Character created.";
            _editingCharacterId = null;
            CharacterEnglishBox.Clear(); CharacterPersianBox.Clear(); CharacterBioEnBox.Clear(); CharacterBioFaBox.Clear();
        }
        catch (Exception ex) { ShowError(ex); }
    }
    private async void LoadSelectedCharacter_Click(object sender, RoutedEventArgs e)
    {
        if (CharactersGrid.SelectedItem is not CharacterRow row) { MovieManager.Localization.LocalizedMessageBox.Show("Select a character first."); return; }
        var item = await _service.GetCharacterDetailsAsync(row.Id);
        if (item is null) return;
        _editingCharacterId = item.Id;
        CharacterEnglishBox.Text = item.English; CharacterPersianBox.Text = item.Persian ?? "";
        CharacterBioEnBox.Text = item.BioEnglish ?? ""; CharacterBioFaBox.Text = item.BioPersian ?? "";
        StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Selected character loaded. Save character to update this record.");
    }
    private async void DeleteSelectedCharacter_Click(object sender, RoutedEventArgs e)
    {
        if (CharactersGrid.SelectedItem is not CharacterRow row) { MovieManager.Localization.LocalizedMessageBox.Show("Select a character first."); return; }
        if (MovieManager.Localization.LocalizedMessageBox.Show($"Delete character '{row.English}' and its appearance/relationship links?", "Delete character", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try { await _service.DeleteCharacterAsync(row.Id); await RefreshCharactersAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Character and its dependent links deleted."); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void AddAppearance_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (CharacterBox.SelectedValue is not int characterId || CharacterMovieBox.SelectedValue is not int movieId)
                throw new InvalidOperationException("Select a character and movie.");
            var type = (AppearanceTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "LiveAction";
            await _service.AddCharacterAppearanceAsync(characterId, movieId, CharacterPersonBox.SelectedValue as int?, type, null);
            await RefreshCharactersAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Character appearance linked.");
        }
        catch (Exception ex) { ShowError(ex); }
    }
    private async void AddEpisodeAppearance_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (CharacterBox.SelectedValue is not int characterId || CharacterEpisodeBox.SelectedValue is not int episodeId)
                throw new InvalidOperationException("Select a character and episode.");
            var type = (AppearanceTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "LiveAction";
            await _service.AddCharacterEpisodeAppearanceAsync(characterId, episodeId, CharacterPersonBox.SelectedValue as int?, type, null);
            await RefreshCharactersAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Character linked to episode.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void AddCharacterRelationship_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (CharacterBox.SelectedValue is not int source || RelationshipTargetBox.SelectedValue is not int target)
                throw new InvalidOperationException("Select both characters.");
            await _service.AddCharacterRelationshipAsync(source, target, string.IsNullOrWhiteSpace(RelationshipTypeBox.Text) ? "Related" : RelationshipTypeBox.Text.Trim(), null);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Character relationship saved.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void AddLocation_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            double? lat = double.TryParse(LocationLatBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var la) ? la : null;
            double? lon = double.TryParse(LocationLonBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var lo) ? lo : null;
            await _service.AddLocationAsync(LocationEnBox.Text, LocationFaBox.Text, LocationCityBox.Text,
                LocationRegionBox.Text, LocationCountryBox.Text, lat, lon);
            await RefreshLocationsAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Filming location saved.");
        }
        catch (Exception ex) { ShowError(ex); }
    }
    private async void LinkLocation_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (LocationMovieBox.SelectedValue is not int movieId || LocationBox.SelectedValue is not int locationId)
                throw new InvalidOperationException("Select a movie and a location.");
            await _service.LinkLocationToMovieAsync(movieId, locationId, null);
            await RefreshLocationsAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Location linked to movie.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void LinkLocationToSeries_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (LocationSeriesBox.SelectedValue is not int seriesId || LocationBox.SelectedValue is not int locationId)
                throw new InvalidOperationException("Select a series and location.");
            await _service.LinkLocationToSeriesAsync(seriesId, locationId, null);
            await RefreshLocationsAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Location linked to series.");
        }
        catch (Exception ex) { ShowError(ex); }
    }
    private void OpenLocationMap_Click(object sender, RoutedEventArgs e)
    {
        if (LocationsGrid.SelectedItem is not LocationRow row || row.Latitude is null || row.Longitude is null)
        { MovieManager.Localization.LocalizedMessageBox.Show("Select a location with verified coordinates first.", "Cinema Geography"); return; }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"https://www.openstreetmap.org/?mlat={row.Latitude.Value.ToString(CultureInfo.InvariantCulture)}&mlon={row.Longitude.Value.ToString(CultureInfo.InvariantCulture)}#map=14/{row.Latitude.Value.ToString(CultureInfo.InvariantCulture)}/{row.Longitude.Value.ToString(CultureInfo.InvariantCulture)}") { UseShellExecute = true }); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void RefreshGraph_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var edges = await _service.BuildKnowledgeGraphAsync(GraphSearchBox.Text);
            GraphGrid.ItemsSource = edges;
            GraphStatusText.Text = $"{edges.Count:N0} relationships · derived from catalog records (not inferred facts).";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void AddMovieBookmark_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (BookmarkMovieFileBox.SelectedValue is not int fileId) throw new InvalidOperationException("Select a movie file.");
            if (!double.TryParse(BookmarkPositionBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var position))
                throw new InvalidOperationException("Enter bookmark position in seconds using a numeric value.");
            var category = (BookmarkCategoryBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Favorite Scene";
            await _service.AddMovieBookmarkAsync(fileId, position, category, BookmarkNoteBox.Text);
            await RefreshBookmarksAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Movie scene bookmark saved to the active profile.");
        }
        catch (Exception ex) { ShowError(ex); }
    }
    private async void AddEpisodeBookmark_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (BookmarkEpisodeFileBox.SelectedValue is not int fileId) throw new InvalidOperationException("Select an episode file.");
            if (!double.TryParse(BookmarkPositionBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var position))
                throw new InvalidOperationException("Enter bookmark position in seconds using a numeric value.");
            var category = (BookmarkCategoryBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Favorite Scene";
            await _service.AddEpisodeBookmarkAsync(fileId, position, category, BookmarkNoteBox.Text);
            await RefreshBookmarksAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Episode scene bookmark saved to the active profile.");
        }
        catch (Exception ex) { ShowError(ex); }
    }
    private async void DeleteBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (BookmarksGrid.SelectedItem is not BookmarkRow row) { MovieManager.Localization.LocalizedMessageBox.Show("Select a bookmark first."); return; }
        if (MovieManager.Localization.LocalizedMessageBox.Show("Delete this profile's bookmark? The media file will not be affected.", "Delete bookmark", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try { await _service.DeleteBookmarkAsync(row.Id); await RefreshBookmarksAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Bookmark deleted."); }
        catch (Exception ex) { ShowError(ex); }
    }
    private void Bookmark_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (BookmarksGrid.SelectedItem is not BookmarkRow row) return;
        if (row.IsEpisode && row.EpisodeId is int episodeId)
        {
            var player = new PlaybackWindow(episodeId, true) { Owner = this, InitialSeekSeconds = row.PositionSeconds, InitialMediaFileId = row.MediaFileId };
            player.Show();
        }
        else if (row.MovieId is int movieId)
        {
            var player = new PlaybackWindow(movieId) { Owner = this, InitialSeekSeconds = row.PositionSeconds, InitialMediaFileId = row.MediaFileId };
            player.Show();
        }
    }
    private static void ShowError(Exception ex) => MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Cinema Archive Studio", MessageBoxButton.OK, MessageBoxImage.Error);
}
