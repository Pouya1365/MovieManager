using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using MovieManager.Modules.Movies.Models;
using MovieManager.Modules.Movies.Services;
using MovieManager.Modules.Settings.Services;
using System.IO;

namespace MovieManager.Modules.Movies.Views;

public partial class PosterGalleryWindow : Window
{
    private readonly PosterGalleryService _service;
    private IReadOnlyList<PosterGalleryItem> _items = [];
    private bool _changingLayout;
    private static string LayoutPresetPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MovieManager", "PosterGalleryLayout.json");

    public PosterGalleryWindow(int movieId, string movieTitle)
    {
        InitializeComponent();
        _service = new PosterGalleryService(movieId);
        MovieNameText.Text = $"{movieTitle} — Artwork Gallery";
        Loaded += async (_, _) =>
        {
            var settings = await new SettingsService().LoadAsync();
            _changingLayout = true;
            try
            {
                var savedTheme = CardThemeBox.Items.Cast<ComboBoxItem>().FirstOrDefault(x => Equals(x.Tag, settings.PosterCardTheme));
                if (savedTheme is not null) CardThemeBox.SelectedItem = savedTheme;
                LayoutBox.SelectedIndex = settings.PosterLayout switch { "Compact" or "Minimal" or "PosterWall" => 1, "List" or "Details" or "Timeline" or "Magazine" => 2, "Masonry" or "LargeGallery" or "Mosaic" or "BentoGrid" => 3, "Carousel" or "CoverFlow" or "NetflixStyle" or "Filmstrip" => 4, "Custom" => 5, _ => 0 };
                await LoadCustomLayoutAsync();
                ApplyCardTheme();
                ApplyLayout();
                var scale = LibraryLayouts.Size(settings.PosterSize);
                var advanced = MovieManager.Themes.AdvancedAppearance.Get("Gallery");
                if (advanced > 0)
                {
                    LayoutBox.SelectedIndex = new[] { 0, 2, 3, 4 }[MovieManager.Themes.AdvancedAppearance.GalleryFamily(advanced)];
                    ApplyLayout();
                    scale = MovieManager.Themes.AdvancedAppearance.GalleryScale(advanced);
                }
                Resources["AdvancedGalleryScale"] = new ScaleTransform(scale, scale);
            }
            finally { _changingLayout = false; }
            await RefreshAsync();
        };
    }

    private string SelectedAssetType =>
        (AssetTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Poster";

    private async Task RefreshAsync(int? selectId = null)
    {
        try
        {
            _items = await _service.GetAssetsAsync();
            ApplyFilters(selectId);
            StatusText.Text = $"{_items.Count} image(s) in gallery.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not load gallery.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Artwork Gallery", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void DownloadTmdb_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SetBusy(true, "Loading image list from TMDB...");
            var progress = new Progress<string>(message => StatusText.Text = message);
            var imageSize = (DownloadSizeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "original";
            var count = await _service.ImportFromTmdbAsync(SelectedAssetType, progress, imageSize);
            await RefreshAsync();
            StatusText.Text = $"{count} new image(s) downloaded from TMDB. Existing duplicates were skipped.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "TMDB artwork", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("TMDB image download failed.");
        }
        finally { SetBusy(false); }
    }

    private async void ImportProfiles_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SetBusy(true, "Importing cast profile images...");
            var count = await _service.ImportCastProfilesAsync();
            await RefreshAsync();
            StatusText.Text = $"{count} cast profile image(s) added. Existing duplicates were skipped.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Cast profiles", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Cast profile import failed.");
        }
        finally { SetBusy(false); }
    }

    private async void AddLocal_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add images to movie gallery",
            Filter = "Image files|*.jpg;*.jpeg;*.png;*.webp;*.bmp",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            SetBusy(true, "Copying selected images...");
            var count = await _service.ImportLocalFilesAsync(dialog.FileNames, SelectedAssetType);
            await RefreshAsync();
            StatusText.Text = $"{count} local image(s) added. Duplicate images were skipped.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Add images", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not add local images.");
        }
        finally { SetBusy(false); }
    }

    private void Layout_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || GalleryList is null) return;
        ApplyLayout();
        // Gallery controls are local; global catalog appearance is owned by Settings.
    }

    private void CardTheme_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        ApplyCardTheme();
        // Gallery controls are local; global catalog appearance is owned by Settings.
    }

    private void ApplyCardTheme()
    {
        var theme = CardThemeBox.SelectedIndex;
        var (background, border, accent) = theme switch
        {
            1 => (Color.FromRgb(34, 36, 40), Color.FromRgb(70, 73, 78), Color.FromRgb(220, 220, 220)),
            2 => (Color.FromRgb(48, 35, 29), Color.FromRgb(112, 76, 55), Color.FromRgb(244, 177, 111)),
            3 => (Color.FromRgb(12, 14, 20), Color.FromRgb(65, 68, 78), Color.FromRgb(235, 235, 242)),
            4 => (Color.FromRgb(17, 39, 31), Color.FromRgb(45, 96, 72), Color.FromRgb(74, 222, 128)),
            5 => (Color.FromRgb(38, 22, 48), Color.FromRgb(112, 65, 148), Color.FromRgb(244, 114, 182)),
            6 => (Color.FromRgb(37, 34, 29), Color.FromRgb(129, 112, 83), Color.FromRgb(231, 194, 133)),
            7 => (Color.FromRgb(12, 31, 45), Color.FromRgb(43, 105, 132), Color.FromRgb(57, 189, 230)),
            8 => (Color.FromRgb(48, 29, 35), Color.FromRgb(126, 74, 87), Color.FromRgb(230, 160, 168)),
            9 => (Color.FromRgb(37, 25, 57), Color.FromRgb(103, 75, 145), Color.FromRgb(181, 138, 255)),
            10 => (Color.FromRgb(40, 50, 63), Color.FromRgb(91, 112, 135), Color.FromRgb(136, 192, 208)),
            _ => (Color.FromRgb(31, 35, 46), Color.FromRgb(69, 77, 96), Color.FromRgb(167, 139, 250))
        };
        Resources["PosterCardBackground"] = new SolidColorBrush(background);
        Resources["PosterCardBorder"] = new SolidColorBrush(border);
        Resources["PosterCardAccent"] = new SolidColorBrush(accent);
    }

    private void ApplyLayout()
    {
        var index = LayoutBox.SelectedIndex;
        if (index == 5)
        {
            GalleryList.ItemTemplate = BuildCustomTemplate();
            GalleryList.ItemsPanel = (ItemsPanelTemplate)FindResource("WrapPanelTemplate");
        }
        else
        {
            GalleryList.ItemTemplate = (DataTemplate)FindResource(index switch
            {
                1 => "CompactTemplate",
                2 => "ListTemplate",
                3 => "MasonryTemplate",
                4 => "CarouselTemplate",
                _ => "WallTemplate"
            });

            GalleryList.ItemsPanel = (ItemsPanelTemplate)FindResource(index switch
            {
                2 => "ListPanelTemplate",
                4 => "CarouselPanelTemplate",
                _ => "WrapPanelTemplate"
            });
        }

        GalleryScroll.HorizontalScrollBarVisibility = index == 4
            ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        GalleryScroll.VerticalScrollBarVisibility = index == 4
            ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
    }

    private async void ApplyCustomLayout_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadCustomLayout(out var width, out var height))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Card width must be 100–420 and image height must be 100–600.",
                "Custom layout", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        LayoutBox.SelectedIndex = 5;
        GalleryList.ItemTemplate = BuildCustomTemplate(width, height);
        GalleryList.ItemsPanel = (ItemsPanelTemplate)FindResource("WrapPanelTemplate");
        GalleryScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        GalleryScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        await Task.CompletedTask;
    }

    private async void SaveCustomLayout_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadCustomLayout(out var width, out var height))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Card width must be 100–420 and image height must be 100–600.",
                "Save layout", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var preset = new PosterLayoutPreset
        {
            CardWidth = width,
            ImageHeight = height,
            ImageFit = (CustomFitBox.SelectedItem as ComboBoxItem)?.Content?.ToString() == "Fill" ? "Fill" : "Fit"
        };
        try
        {
            var directory = Path.GetDirectoryName(LayoutPresetPath)!;
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(LayoutPresetPath,
                JsonSerializer.Serialize(preset, new JsonSerializerOptions { WriteIndented = true }));
            LayoutBox.SelectedIndex = 5;
            GalleryList.ItemTemplate = BuildCustomTemplate(width, height);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Custom poster layout saved for future sessions.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Save layout", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task LoadCustomLayoutAsync()
    {
        if (!File.Exists(LayoutPresetPath)) return;
        try
        {
            var preset = JsonSerializer.Deserialize<PosterLayoutPreset>(
                await File.ReadAllTextAsync(LayoutPresetPath));
            if (preset is null) return;
            CustomWidthBox.Text = preset.CardWidth.ToString();
            CustomHeightBox.Text = preset.ImageHeight.ToString();
            CustomFitBox.SelectedIndex = preset.ImageFit == "Fill" ? 1 : 0;
        }
        catch (Exception ex) when (ex is IOException or JsonException) { }
    }

    private bool TryReadCustomLayout(out int width, out int height)
    {
        var validWidth = int.TryParse(CustomWidthBox.Text, out width) && width is >= 100 and <= 420;
        var validHeight = int.TryParse(CustomHeightBox.Text, out height) && height is >= 100 and <= 600;
        return validWidth && validHeight;
    }

    private DataTemplate BuildCustomTemplate(int? cardWidth = null, int? imageHeight = null)
    {
        TryReadCustomLayout(out var parsedWidth, out var parsedHeight);
        var width = cardWidth ?? (parsedWidth is >= 100 and <= 420 ? parsedWidth : 180);
        var height = imageHeight ?? (parsedHeight is >= 100 and <= 600 ? parsedHeight : 240);
        var fit = (CustomFitBox.SelectedItem as ComboBoxItem)?.Content?.ToString() == "Fill"
            ? Stretch.UniformToFill : Stretch.Uniform;

        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(FrameworkElement.WidthProperty, (double)width);
        border.SetValue(FrameworkElement.MarginProperty, new Thickness(7));
        border.SetValue(Border.PaddingProperty, new Thickness(7));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        border.SetResourceReference(Border.BackgroundProperty, "PosterCardBackground");
        border.SetResourceReference(Border.BorderBrushProperty, "PosterCardBorder");
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));

        var stack = new FrameworkElementFactory(typeof(StackPanel));
        var image = new FrameworkElementFactory(typeof(Image));
        image.SetBinding(Image.SourceProperty, new Binding(nameof(PosterGalleryItem.Thumbnail)));
        image.SetValue(FrameworkElement.HeightProperty, (double)height);
        image.SetValue(FrameworkElement.WidthProperty, (double)(width - 14));
        image.SetValue(Image.StretchProperty, fit);
        stack.AppendChild(image);

        var type = new FrameworkElementFactory(typeof(TextBlock));
        type.SetBinding(TextBlock.TextProperty, new Binding(nameof(PosterGalleryItem.AssetType)));
        type.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 7, 0, 2));
        type.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        stack.AppendChild(type);

        var source = new FrameworkElementFactory(typeof(TextBlock));
        source.SetBinding(TextBlock.TextProperty, new Binding(nameof(PosterGalleryItem.SourceLabel)));
        source.SetValue(TextBlock.FontSizeProperty, 10d);
        source.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        stack.AppendChild(source);

        border.AppendChild(stack);
        return new DataTemplate { VisualTree = border };
    }

    private sealed class PosterLayoutPreset
    {
        public int CardWidth { get; set; } = 180;
        public int ImageHeight { get; set; } = 240;
        public string ImageFit { get; set; } = "Fit";
    }

    private void Filter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || GalleryList is null) return;
        ApplyFilters();
    }

    private void ApplyFilters(int? selectId = null)
    {
        var language = (LanguageFilterBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "All";
        var quality = (QualityFilterBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Any";
        var assetType = (AssetFilterBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "All";
        var query = SearchBox?.Text?.Trim();
        var minWidth = quality switch { "720p" => 1280, "1080p" => 1920, "2160p" => 3840, _ => 0 };

        var filtered = _items.Where(item =>
            (language == "All" ||
             (language == "No language"
                 ? string.IsNullOrWhiteSpace(item.LanguageCode) || item.LanguageCode == "und"
                 : string.Equals(item.LanguageCode ?? "und", language, StringComparison.OrdinalIgnoreCase))) &&
            (assetType == "All" || string.Equals(item.AssetType, assetType, StringComparison.OrdinalIgnoreCase)) &&
            (minWidth == 0 || item.Width.GetValueOrDefault() >= minWidth) &&
            (string.IsNullOrWhiteSpace(query) ||
             Contains(item.AssetType, query) || Contains(item.SourceProvider, query) ||
             Contains(item.LanguageCode, query) || Contains(item.PersonName, query) ||
             Contains(Path.GetFileName(item.LocalPath), query) || Contains(item.SourceUrl, query))).ToList();

        GalleryList.ItemsSource = filtered;
        if (GalleryCountText is not null)
            GalleryCountText.Text = $"Showing {filtered.Count} of {_items.Count} images";
        var selected = selectId.HasValue
            ? filtered.FirstOrDefault(x => x.Id == selectId.Value)
            : filtered.FirstOrDefault(x => x.IsPrimary);
        GalleryList.SelectedItem = selected ?? filtered.FirstOrDefault();
    }


    private static bool Contains(string? value, string query) =>
        !string.IsNullOrWhiteSpace(value) && value.Contains(query, StringComparison.OrdinalIgnoreCase);

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || GalleryList is null) return;
        ApplyFilters();
    }

    private void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        LanguageFilterBox.SelectedIndex = 0;
        QualityFilterBox.SelectedIndex = 0;
        AssetFilterBox.SelectedIndex = 0;
        ApplyFilters();
    }

    private void Gallery_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selected = GalleryList.SelectedItems.Cast<PosterGalleryItem>().ToList();
        CompareButton.IsEnabled = selected.Count == 2 &&
            selected[0].AssetType == selected[1].AssetType &&
            selected.All(x => x.AssetType is "Poster" or "Backdrop");

        if (selected.Count == 0)
        {
            PreviewImage.Source = null;
            SelectedInfo.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Select an image to view its details.");
            SetPrimaryButton.IsEnabled = false;
            return;
        }

        var item = selected[^1];
        PreviewImage.Source = item.Thumbnail;
        SetPrimaryButton.IsEnabled = selected.Count == 1 && (item.AssetType is "Poster" or "Backdrop");
        SelectedInfo.Text = selected.Count == 1
            ? $"{item.AssetType}\n{item.SourceLabel}\n{item.LocalPath}\nSHA-256: {item.Sha256 ?? "not calculated"}" +
              (item.IsPrimary ? "\nCurrently used as primary." : "")
            : $"{selected.Count} images selected. Select exactly two posters or two backdrops to compare.";
    }

    private async void CompareSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = GalleryList.SelectedItems.Cast<PosterGalleryItem>().ToList();
        if (selected.Count != 2 || selected[0].AssetType != selected[1].AssetType ||
            selected.Any(x => x.AssetType is not ("Poster" or "Backdrop"))) return;

        var first = selected[0];
        var second = selected[1];
        var dialog = new Window
        {
            Title = $"Compare {first.AssetType} artwork",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 1040,
            Height = 720,
            MinWidth = 760,
            MinHeight = 540,
            Background = new SolidColorBrush(Color.FromRgb(24, 27, 34)),
            Foreground = Brushes.White
        };

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition());
        AddComparisonSide(root, first, 0, dialog);
        AddComparisonSide(root, second, 1, dialog);
        dialog.Content = root;
        dialog.ShowDialog();
        await RefreshAsync();
    }

    private void AddComparisonSide(Grid root, PosterGalleryItem item, int column, Window dialog)
    {
        var panel = new DockPanel { Margin = new Thickness(8) };
        var image = new Image { Source = LoadFullImage(item.LocalPath), Stretch = Stretch.Uniform, MaxHeight = 540 };
        DockPanel.SetDock(image, Dock.Top);
        panel.Children.Add(image);
        var details = new TextBlock
        {
            Text = $"{item.AssetType} · {item.LanguageCode ?? "und"} · {item.Dimensions}\n{item.SourceLabel}",
            Margin = new Thickness(4, 10, 4, 8),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.Gainsboro
        };
        DockPanel.SetDock(details, Dock.Bottom);
        panel.Children.Add(details);
        var choose = new Button
        {
            Content = item.IsPrimary ? "Currently primary" : "Use this image as primary",
            IsEnabled = !item.IsPrimary,
            Padding = new Thickness(12, 7, 12, 7),
            Margin = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        choose.Click += async (_, _) =>
        {
            try
            {
                await _service.SetPrimaryAsync(item.Id);
                MovieManager.Localization.LocalizedMessageBox.Show(dialog, $"This {item.AssetType.ToLowerInvariant()} is now the primary artwork.",
                    "Artwork updated", MessageBoxButton.OK, MessageBoxImage.Information);
                dialog.Close();
            }
            catch (Exception ex)
            {
                MovieManager.Localization.LocalizedMessageBox.Show(dialog, ex.Message, "Artwork selection", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        DockPanel.SetDock(choose, Dock.Bottom);
        panel.Children.Add(choose);
        Grid.SetColumn(panel, column);
        Grid.SetRow(panel, 0);
        root.Children.Add(panel);
    }

    private static BitmapImage LoadFullImage(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(path, UriKind.Absolute);
        image.DecodePixelWidth = 1100;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private async void SetPrimary_Click(object sender, RoutedEventArgs e)
    {
        if (GalleryList.SelectedItem is not PosterGalleryItem item) return;
        try
        {
            await _service.SetPrimaryAsync(item.Id);
            await RefreshAsync(item.Id);
            StatusText.Text = $"Selected {item.AssetType.ToLowerInvariant()} is now primary.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Set primary image", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (GalleryList.SelectedItem is not PosterGalleryItem item) return;
        if (MovieManager.Localization.LocalizedMessageBox.Show("Delete this image from the gallery? The original source file is not affected.",
            "Delete gallery image", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            await _service.DeleteAssetAsync(item.Id);
            await RefreshAsync();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Image removed from gallery.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Delete image", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SetBusy(bool busy, string? message = null)
    {
        foreach (var control in new UIElement[] { AssetTypeBox, LayoutBox, CardThemeBox, LanguageFilterBox, QualityFilterBox,
            AssetFilterBox, SearchBox, CustomWidthBox, CustomHeightBox, CustomFitBox, DownloadSizeBox })
            control.IsEnabled = !busy;
        if (message is not null) StatusText.Text = message;
    }
}
