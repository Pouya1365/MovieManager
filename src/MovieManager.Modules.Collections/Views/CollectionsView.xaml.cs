using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Collections.Models;
using MovieManager.Modules.Collections.Services;

namespace MovieManager.Modules.Collections.Views;

public partial class CollectionsView : UserControl
{
    private readonly CollectionManagementService _service = new();
    private bool _loading;
    private int _editingId;

    public CollectionsView()
    {
        InitializeComponent();
        // Instantiate the Movies-module control in C# rather than referencing its
        // external XAML type in a markup tag. This avoids WPF markup compiler
        // MC3074 when resolving types from a referenced project at design/build time.
        OfficialSagaHost.Content = new MovieManager.Modules.Movies.Views.OfficialSagaCollectionsBrowser();
        Loaded += async (_, _) => await LoadProfilesAsync();
    }

    private async Task LoadProfilesAsync()
    {
        try
        {
            _loading = true;
            var profiles = await _service.GetProfilesAsync();
            ProfileBox.ItemsSource = profiles;
            ProfileBox.SelectedIndex = 0;
            if (ProfileBox.SelectedItem is UserProfile profile)
                await LoadCollectionsAsync(profile.Id);
        }
        catch (Exception ex) { ShowError(ex); }
        finally { _loading = false; }
    }

    private async void Profile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ProfileBox.SelectedItem is not UserProfile profile) return;
        await LoadCollectionsAsync(profile.Id);
    }

    private async Task LoadCollectionsAsync(int profileId, int? selectId = null)
    {
        _loading = true;
        try
        {
            var items = await _service.GetCollectionsAsync(profileId);
            CollectionsList.ItemsSource = items;
            CollectionsList.SelectedItem = items.FirstOrDefault(x => x.Id == selectId)
                ?? items.FirstOrDefault();
            if (CollectionsList.SelectedItem is MovieCollection collection)
                await LoadCollectionAsync(collection);
            else
                ClearEditor();
        }
        finally { _loading = false; }
    }

    private async void Collection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CollectionsList.SelectedItem is not MovieCollection collection) return;
        await LoadCollectionAsync(collection);
    }

    private async Task LoadCollectionAsync(MovieCollection collection)
    {
        _editingId = collection.Id;
        NameBox.Text = collection.Name;
        DescriptionBox.Text = collection.Description ?? "";
        CoverBox.Text = collection.CoverPath ?? "";
        SelectFilter(collection.FilterType);
        FilterValueBox.Text = collection.FilterValue ?? "";
        var profile = ProfileBox.SelectedItem as UserProfile;
        if (profile is null) return;
        var movies = await _service.GetMoviesAsync(profile.Id, collection.Id);
        MoviesList.ItemsSource = movies;
        var manual = collection.FilterType == "Manual";
        MovieIdBox.IsEnabled = manual;
        HintText.Text = manual
            ? "Manual collection: add movie IDs, remove titles and reorder with ↑ / ↓."
            : "Smart collection: results are generated automatically from the selected filter.";
    }

    private void ClearEditor()
    {
        _editingId = 0;
        NameBox.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("");
        DescriptionBox.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("");
        CoverBox.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("");
        FilterTypeBox.SelectedIndex = 0;
        FilterValueBox.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("");
        MoviesList.ItemsSource = null;
        MovieIdBox.IsEnabled = true;
        HintText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Create a collection. Manual collections support custom ordering; smart collections update automatically.");
    }

    private static string SelectedFilter(ComboBox box) =>
        (box.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Manual";

    private void SelectFilter(string value)
    {
        FilterTypeBox.SelectedItem = FilterTypeBox.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(x => string.Equals(x.Content?.ToString(), value, StringComparison.OrdinalIgnoreCase))
            ?? FilterTypeBox.Items[0];
    }

    private void FilterType_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        var manual = SelectedFilter(FilterTypeBox) == "Manual";
        FilterValueBox.IsEnabled = !manual;
        MovieIdBox.IsEnabled = manual;
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileBox.SelectedItem is not UserProfile) return;
        CollectionsList.SelectedItem = null;
        ClearEditor();
        NameBox.Focus();
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileBox.SelectedItem is not UserProfile profile) return;
        try
        {
            var saved = await _service.SaveCollectionAsync(new MovieCollection
            {
                Id = _editingId,
                OwnerProfileId = profile.Id,
                Name = NameBox.Text,
                Description = DescriptionBox.Text,
                CoverPath = string.IsNullOrWhiteSpace(CoverBox.Text) ? null : CoverBox.Text,
                FilterType = SelectedFilter(FilterTypeBox),
                FilterValue = FilterValueBox.Text
            });
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Collection saved.");
            await LoadCollectionsAsync(profile.Id, saved.Id);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileBox.SelectedItem is not UserProfile profile || _editingId <= 0) return;
        if (MovieManager.Localization.LocalizedMessageBox.Show("Delete this collection and its membership links? Movie files will not be deleted.",
            "Delete collection", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            await _service.DeleteCollectionAsync(profile.Id, _editingId);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Collection deleted.");
            await LoadCollectionsAsync(profile.Id);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Cover_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose collection cover",
            Filter = "Image files|*.png;*.jpg;*.jpeg;*.webp;*.bmp"
        };
        if (dialog.ShowDialog() != true) return;
        var folder = Path.Combine(DatabaseBootstrapper.DataDirectory, "Images", "Collections");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, $"cover-{Guid.NewGuid():N}{Path.GetExtension(dialog.FileName)}");
        File.Copy(dialog.FileName, target);
        CoverBox.Text = target;
    }

    private async void AddMovie_Click(object sender, RoutedEventArgs e)
    {
        if (!TryContext(out var profileId, out var collectionId)) return;
        if (!int.TryParse(MovieIdBox.Text, out var movieId))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Enter a numeric Movie ID.", "Collections", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            await _service.AddMovieAsync(profileId, collectionId, movieId);
            await ReloadCurrentAsync();
            MovieIdBox.Clear();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void RemoveMovie_Click(object sender, RoutedEventArgs e)
    {
        if (!TryContext(out var profileId, out var collectionId) ||
            MoviesList.SelectedItem is not CollectionMovieItem movie) return;
        try
        {
            await _service.RemoveMovieAsync(profileId, collectionId, movie.MovieId);
            await ReloadCurrentAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void MoveUp_Click(object sender, RoutedEventArgs e) => await MoveSelectedAsync(-1);
    private async void MoveDown_Click(object sender, RoutedEventArgs e) => await MoveSelectedAsync(1);

    private async Task MoveSelectedAsync(int direction)
    {
        if (!TryContext(out var profileId, out var collectionId) ||
            MoviesList.SelectedItem is not CollectionMovieItem movie) return;
        try
        {
            await _service.MoveMovieAsync(profileId, collectionId, movie.MovieId, direction);
            await ReloadCurrentAsync(movie.MovieId);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task ReloadCurrentAsync(int? selectedMovieId = null)
    {
        if (!TryContext(out var profileId, out var collectionId)) return;
        var items = await _service.GetMoviesAsync(profileId, collectionId);
        MoviesList.ItemsSource = items;
        MoviesList.SelectedItem = items.FirstOrDefault(x => x.MovieId == selectedMovieId);
    }

    private bool TryContext(out int profileId, out int collectionId)
    {
        profileId = (ProfileBox.SelectedItem as UserProfile)?.Id ?? 0;
        collectionId = _editingId;
        if (profileId <= 0 || collectionId <= 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a profile and save/select a collection first.", "Collections",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        return true;
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (!TryContext(out var profileId, out var collectionId)) return;
        var dialog = new SaveFileDialog
        {
            FileName = "collection.json",
            Filter = "JSON collection|*.json"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var data = await _service.ExportAsync(profileId, collectionId);
            var json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(dialog.FileName, json);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Collection exported.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileBox.SelectedItem is not UserProfile profile) return;
        var dialog = new OpenFileDialog { Filter = "JSON collection|*.json" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var json = await File.ReadAllTextAsync(dialog.FileName);
            var data = JsonSerializer.Deserialize<CollectionExport>(json)
                ?? throw new InvalidOperationException("Invalid collection file.");
            var id = await _service.ImportAsync(profile.Id, data);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Collection imported. Movie links were matched against this local library.");
            await LoadCollectionsAsync(profile.Id, id);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ShowError(Exception ex)
    {
        StatusText.Text = ex.Message;
        MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Collections", MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
