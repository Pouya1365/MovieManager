using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using MovieManager.Modules.Metadata.Services;

namespace MovieManager.Modules.Metadata.Views;

public sealed class MetadataImagePreviewConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var raw = value as string;
        if (string.IsNullOrWhiteSpace(raw) ||
            !(raw.StartsWith("/", StringComparison.Ordinal) ||
              raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
              raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            return DependencyProperty.UnsetValue;

        var url = raw.StartsWith("/", StringComparison.Ordinal)
            ? "https://image.tmdb.org/t/p/w500" + raw
            : raw;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = MetadataImageDownloadPolicy.ForPreview(new Uri(url, UriKind.Absolute));
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 240;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return DependencyProperty.UnsetValue;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class MetadataImagePreviewVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var raw = value as string;
        return !string.IsNullOrWhiteSpace(raw) &&
               (raw.StartsWith("/", StringComparison.Ordinal) ||
                raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class MetadataImageValueTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var raw = value as string;
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        return raw.StartsWith("/", StringComparison.Ordinal) ||
               raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
               raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? string.Empty : raw;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
