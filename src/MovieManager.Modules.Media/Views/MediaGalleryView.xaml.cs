using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Repositories;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class MediaGalleryView : UserControl
{
    private readonly MediaRepository _repository = new();
    private bool _loading;

    public MediaGalleryView()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadCatalogItemsAsync();
    }

    private async Task LoadCatalogItemsAsync()
    {
        try
        {
            var catalogType = SelectedCatalogType;
            CatalogItemBox.ItemsSource = null;
            if (catalogType == "Movie")
            {
                var movies = await _repository.GetMoviesAsync();
                CatalogItemBox.ItemsSource = movies.Select(x => new CatalogChoice(
                    x.Id, string.IsNullOrWhiteSpace(x.TitleLocalized) ? x.TitleOriginal : x.TitleLocalized)).ToList();
            }
            else
            {
                var people = await _repository.GetPeopleAsync();
                CatalogItemBox.ItemsSource = people.Select(x => new CatalogChoice(
                    x.Id, string.IsNullOrWhiteSpace(x.NameLocalized) ? x.Name : x.NameLocalized)).ToList();
            }

            if (CatalogItemBox.Items.Count > 0)
                CatalogItemBox.SelectedIndex = 0;
            else
                await ReloadGalleryAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Media Gallery", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string SelectedCatalogType =>
        (CatalogTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Movie";

    private string SelectedAssetType =>
        (AssetTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Poster";

    private async void CatalogType_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) await LoadCatalogItemsAsync();
    }

    private async void CatalogItem_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) await ReloadGalleryAsync();
    }

    private async Task ReloadGalleryAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            if (CatalogItemBox.SelectedItem is not CatalogChoice choice)
            {
                SetAssets([]);
                return;
            }

            var assets = await _repository.GetAssetsAsync(SelectedCatalogType, choice.Id);
            var rows = assets.Select(MediaAssetRow.From).ToList();
            SetAssets(rows);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Media Gallery", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _loading = false; }
    }

    private void SetAssets(IReadOnlyList<MediaAssetRow> rows)
    {
        GridGallery.ItemsSource = rows;
        ListGallery.ItemsSource = rows;
        CarouselGallery.ItemsSource = rows;
        CountText.Text = $"{rows.Count} image(s)";
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Layout_Changed(object sender, RoutedEventArgs e)
    {
        if (GridScroll is null) return;
        GridScroll.Visibility = GridLayoutRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ListGallery.Visibility = ListLayoutRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        CarouselScroll.Visibility = CarouselLayoutRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCatalogType != "Movie" || CatalogItemBox.SelectedItem is not CatalogChoice choice)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie before starting playback.",
                "Smart Playback", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var window = new PlaybackWindow(choice.Id) { Owner = Window.GetWindow(this) };
        window.Show();
    }

    private void Versions_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCatalogType != "Movie" || CatalogItemBox.SelectedItem is not CatalogChoice choice)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie to manage its versions.",
                "Version Manager", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var window = new MovieVersionManagerWindow(choice.Id) { Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }

    private void Discover_Click(object sender, RoutedEventArgs e)
    {
        var window = new MediaDiscoveryWindow { Owner = Window.GetWindow(this) };
        window.ShowDialog();
        _ = ReloadGalleryAsync();
    }

    private void Repair_Click(object sender, RoutedEventArgs e)
    {
        var window = new MediaRepairWindow { Owner = Window.GetWindow(this) };
        window.ShowDialog();
        _ = ReloadGalleryAsync();
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (CatalogItemBox.SelectedItem is not CatalogChoice choice)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie or person first.", "Media Gallery",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var assetType = SelectedAssetType;
        var catalogType = SelectedCatalogType;
        if ((catalogType == "Person" && assetType != "Profile") ||
            (catalogType == "Movie" && assetType == "Profile"))
        {
            MovieManager.Localization.LocalizedMessageBox.Show(catalogType == "Person"
                    ? "For a person, select Profile as the image type."
                    : "For a movie, select Poster or Backdrop as the image type.",
                "Media Gallery", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Select image",
            Filter = "Image files|*.jpg;*.jpeg;*.png;*.webp;*.bmp",
            Multiselect = true
        };
        if (dialog.ShowDialog() != true) return;

        var language = (LanguageBox.SelectedItem as ComboBoxItem)?.Content?.ToString() switch
        {
            "فارسی (fa)" => "fa",
            "English (en)" => "en",
            _ => null
        };

        var imported = 0;
        foreach (var file in dialog.FileNames)
        {
            try
            {
                await _repository.ImportAsync(catalogType, choice.Id, assetType, file, language);
                imported++;
            }
            catch (Exception ex)
            {
                MovieManager.Localization.LocalizedMessageBox.Show($"Could not import '{System.IO.Path.GetFileName(file)}':\n{ex.Message}",
                    "Media Gallery", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        await ReloadGalleryAsync();
        if (imported > 0)
            MovieManager.Localization.LocalizedMessageBox.Show($"{imported} image(s) imported successfully.", "Media Gallery",
                MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        MediaAssetRow? selected = GridGallery.SelectedItem as MediaAssetRow;
        selected ??= ListGallery.SelectedItem as MediaAssetRow;
        selected ??= CarouselGallery.SelectedItem as MediaAssetRow;
        if (selected is null)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select an image first.", "Media Gallery",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MovieManager.Localization.LocalizedMessageBox.Show("Delete the selected image from the library and local storage?",
            "Confirm delete", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            await _repository.DeleteAsync(selected.Id);
            await ReloadGalleryAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Media Gallery", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private sealed record CatalogChoice(int Id, string DisplayName);
}
