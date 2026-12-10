using System.Windows.Media;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MovieManager.Modules.People.Services;

namespace MovieManager.Modules.People.Views;

public partial class PersonArtworkGalleryWindow : Window
{
    private readonly int _personId;
    private readonly PersonArtworkService _service;
    private IReadOnlyList<PersonArtworkItem> _items = [];

    public PersonArtworkGalleryWindow(int personId, string personName)
    {
        InitializeComponent();
        _personId = personId;
        _service = new PersonArtworkService(personId);
        PersonTitle.Text = $"{personName} — Image Gallery";
        Loaded += async (_, _) =>
        {
            var advanced = MovieManager.Themes.AdvancedAppearance.Get("Gallery");
            if (advanced > 0)
            {
                LayoutBox.SelectedIndex = new[] { 0, 2, 4, 3 }[MovieManager.Themes.AdvancedAppearance.GalleryFamily(advanced)];
                var scale = MovieManager.Themes.AdvancedAppearance.GalleryScale(advanced);
                Resources["AdvancedGalleryScale"] = new ScaleTransform(scale, scale);
            }
            await RefreshAsync();
        };
    }

    private async Task RefreshAsync(int? selectId = null)
    {
        try
        {
            _items = await _service.GetAsync();
            GalleryList.ItemsSource = _items;
            var selected = selectId.HasValue ? _items.FirstOrDefault(x => x.Id == selectId.Value)
                : _items.FirstOrDefault(x => x.IsPrimary);
            GalleryList.SelectedItem = selected ?? _items.FirstOrDefault();
            StatusText.Text = $"{_items.Count} profile image(s).";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "People gallery", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SetBusy(true, "Downloading images from TMDB...");
            var progress = new Progress<string>(message => StatusText.Text = message);
            var count = await _service.DownloadFromTmdbAsync(progress);
            await RefreshAsync();
            StatusText.Text = $"{count} new profile image(s) downloaded. Duplicates were skipped.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "TMDB profile images", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { SetBusy(false); }
    }

    private async void AddLocal_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add profile images",
            Filter = "Image files|*.jpg;*.jpeg;*.png;*.webp;*.bmp",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            SetBusy(true, "Adding local images...");
            var count = await _service.AddLocalAsync(dialog.FileNames);
            await RefreshAsync();
            StatusText.Text = $"{count} local image(s) added.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Add profile images", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { SetBusy(false); }
    }

    private void Layout_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || GalleryList is null) return;
        GalleryList.ItemTemplate = (DataTemplate)FindResource(LayoutBox.SelectedIndex switch
        {
            1 => "CompactTemplate", 2 => "ListTemplate", 4 => "LargeTemplate", _ => "WallTemplate"
        });
        var horizontalCarousel = LayoutBox.SelectedIndex == 3;
        FrameworkElementFactory panel;
        if (LayoutBox.SelectedIndex == 2 || horizontalCarousel)
        {
            panel = new FrameworkElementFactory(typeof(StackPanel));
            panel.SetValue(StackPanel.OrientationProperty,
                horizontalCarousel ? Orientation.Horizontal : Orientation.Vertical);
        }
        else
        {
            panel = new FrameworkElementFactory(typeof(WrapPanel));
        }
        GalleryList.ItemsPanel = new ItemsPanelTemplate(panel);
        GalleryList.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty,
            horizontalCarousel ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
        GalleryList.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty,
            horizontalCarousel ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
    }

    private void Gallery_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GalleryList.SelectedItem is not PersonArtworkItem item)
        {
            PreviewImage.Source = null;
            SelectedInfo.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Select an image.");
            return;
        }
        PreviewImage.Source = item.Thumbnail;
        SelectedInfo.Text = $"{item.SourceProvider}\n{item.Width} × {item.Height}\n{item.LocalPath}\n" +
                            $"SHA-256: {item.Sha256 ?? "—"}" +
                            (item.IsPrimary ? "\nPrimary profile image" : "");
    }

    private async void SetPrimary_Click(object sender, RoutedEventArgs e)
    {
        if (GalleryList.SelectedItem is not PersonArtworkItem item) return;
        try
        {
            await _service.SetPrimaryAsync(item.Id);
            await RefreshAsync(item.Id);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Primary profile image updated.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Set primary image", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (GalleryList.SelectedItem is not PersonArtworkItem item) return;
        if (MovieManager.Localization.LocalizedMessageBox.Show("Remove this image from the gallery?", "Delete image",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            await _service.DeleteAsync(item.Id);
            await RefreshAsync();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Image removed.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Delete image", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SetBusy(bool busy, string? message = null)
    {
        foreach (var element in new UIElement[] { LayoutBox })
            element.IsEnabled = !busy;
        if (message is not null) StatusText.Text = message;
    }
}
