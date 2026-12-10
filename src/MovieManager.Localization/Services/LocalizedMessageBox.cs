using System.Windows;

namespace MovieManager.Localization;

/// <summary>MessageBox facade that localizes known captions and messages consistently.</summary>
public static class LocalizedMessageBox
{
    private static string T(string value) => LocalizationService.Current.TranslateText(value);

    public static MessageBoxResult Show(string message) => MessageBox.Show(T(message));
    public static MessageBoxResult Show(string message, string caption) => MessageBox.Show(T(message), T(caption));
    public static MessageBoxResult Show(string message, string caption, MessageBoxButton buttons) =>
        MessageBox.Show(T(message), T(caption), buttons);
    public static MessageBoxResult Show(string message, string caption, MessageBoxButton buttons, MessageBoxImage image) =>
        MessageBox.Show(T(message), T(caption), buttons, image);
    public static MessageBoxResult Show(string message, string caption, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult defaultResult) =>
        MessageBox.Show(T(message), T(caption), buttons, image, defaultResult);
    public static MessageBoxResult Show(Window owner, string message, string caption, MessageBoxButton buttons, MessageBoxImage image) =>
        MessageBox.Show(owner, T(message), T(caption), buttons, image);
    public static MessageBoxResult Show(Window owner, string message, string caption, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult defaultResult) =>
        MessageBox.Show(owner, T(message), T(caption), buttons, image, defaultResult);
}
