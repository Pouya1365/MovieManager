using System.Windows;
using MovieManager.Modules.Media.Services;

namespace MovieManager.Modules.Media.Views;

public partial class RemoteControlWindow : Window
{
    private readonly Func<CancellationToken, Task<RemotePlaybackSnapshot>> _getSnapshot;
    private readonly Func<RemoteCommand, CancellationToken, Task> _executeCommand;
    private LanWatchPartyServer? _server;

    public RemoteControlWindow(
        Func<CancellationToken, Task<RemotePlaybackSnapshot>> getSnapshot,
        Func<RemoteCommand, CancellationToken, Task> executeCommand)
    {
        InitializeComponent();
        _getSnapshot = getSnapshot;
        _executeCommand = executeCommand;
        Loaded += Window_Loaded;
        Closed += Window_Closed;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _server = new LanWatchPartyServer(_getSnapshot, _executeCommand);
            RoomCodeText.Text = _server.RoomCode;
            PairingPinText.Text = _server.PairingPin;
            UrlsList.ItemsSource = _server.AccessUrls.Count > 0
                ? _server.AccessUrls
                : new[] { "No LAN IPv4 address was found. Connect this PC to Wi-Fi or Ethernet and reopen this window." };
            StatusText.Text = _server.AccessUrls.Count > 0
                ? "Local server is running. Windows Firewall may ask you to allow MovieManager on Private networks."
                : "Server is running, but no usable network address was detected.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not start the local remote server: ") + ex.Message;
            PairingPinText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Unavailable");
        }
    }

    private void CopyPin_Click(object sender, RoutedEventArgs e)
    {
        if (_server is null) return;
        Clipboard.SetText(_server.PairingPin);
        StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Pairing PIN copied.");
    }

    private void CopyUrl_Click(object sender, RoutedEventArgs e)
    {
        if (UrlsList.Items.Count == 0 || UrlsList.Items[0] is not string url || !url.StartsWith("http://", StringComparison.Ordinal)) return;
        Clipboard.SetText(url);
        StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("First local URL copied.");
    }

    private async void Close_Click(object sender, RoutedEventArgs e)
    {
        await StopServerAsync();
        Close();
    }

    private async void Window_Closed(object? sender, EventArgs e) => await StopServerAsync();

    private async Task StopServerAsync()
    {
        if (_server is null) return;
        var server = _server;
        _server = null;
        await server.DisposeAsync();
    }
}
