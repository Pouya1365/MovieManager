using System.Windows;
using MovieManager.Modules.Profiles.Services;
using MovieManager.Modules.Sync.Services;

namespace MovieManager.Desktop.Views;

public partial class SyncCenterWindow : Window
{
    private SyncTransportClient? _transport;
    private SyncCenterCoordinator? _coordinator;
    private SyncAutomationService? _automation;
    private bool _busy;

    public SyncCenterWindow()
    {
        InitializeComponent();
        var profile = ActiveProfileContext.Current;
        FooterText.Text = profile is null ? "No active profile." : $"Active profile: {profile.DisplayName}";
        Closed += async (_, _) =>
        {
            if (_automation is not null) await _automation.DisposeAsync();
            _transport?.Dispose();
        };
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            var uri = new Uri(ServerBox.Text.Trim(), UriKind.Absolute);
            if (uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback)
                throw new InvalidOperationException("Remote sync requires HTTPS.");
            if (string.IsNullOrWhiteSpace(TokenBox.Password))
                throw new InvalidOperationException("Enter the access token.");
            if (ActiveProfileContext.Current is null)
                throw new InvalidOperationException("An active profile is required.");
            _busy = true;
            StatusText.Text = "Connecting...";
            var transport = new SyncTransportClient(uri, TokenBox.Password,
                profileSyncKey: ActiveProfileContext.Current.SyncKey);
            if (!await transport.ProbeServerAsync())
            {
                transport.Dispose();
                throw new InvalidOperationException("The sync server health endpoint did not return a successful response.");
            }
            _transport?.Dispose();
            if (_automation is not null) await _automation.DisposeAsync();
            _transport = transport;
            _coordinator = new SyncCenterCoordinator(transport);
            _automation = new SyncAutomationService(_coordinator, transport,
                MovieManager.Infrastructure.Data.DatabaseBootstrapper.DataDirectory);
            TokenBox.Clear();
            StatusText.Text = "Connected";
            DetailsText.Text = $"Device: {transport.DeviceId}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = "Connection failed";
            MessageBox.Show(this, ex.Message, "Sync Center", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _busy = false; }
    }

    private async void SyncNow_Click(object sender, RoutedEventArgs e)
    {
        if (_coordinator is null) { StatusText.Text = "Connect to a sync server first."; return; }
        await RunAsync(async () =>
        {
            var result = await _coordinator.RunOnceAsync(Environment.MachineName);
            StatusText.Text = "Synchronization completed";
            DetailsText.Text = $"Uploaded: {result.UploadedAccepted}; downloaded: {result.DownloadedChanges}; conflicts: {result.PendingConflicts.Count}; sequence: {result.ServerSequence}";
            await RefreshAsync();
        });
    }

    private async void StartAuto_Click(object sender, RoutedEventArgs e)
    {
        if (_automation is null) { StatusText.Text = "Connect to a sync server first."; return; }
        await RunAsync(async () =>
        {
            var options = await _automation.LoadOptionsAsync();
            await _automation.SaveOptionsAsync(options with { Enabled = true, IntervalMinutes = 15, SyncOnStart = true });
            await _automation.StartAsync();
            StatusText.Text = "Automatic sync started (15-minute interval).";
        });
    }

    private void PauseAuto_Click(object sender, RoutedEventArgs e)
    {
        if (_automation is null) { StatusText.Text = "Connect to a sync server first."; return; }
        _automation.Pause();
        StatusText.Text = "Automatic sync paused.";
    }

    private async void StopAuto_Click(object sender, RoutedEventArgs e)
    {
        if (_automation is null) return;
        await _automation.StopAsync();
        StatusText.Text = "Automatic sync stopped.";
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_coordinator is null) return;
        try
        {
            DevicesGrid.ItemsSource = await _coordinator.GetDevicesAsync();
            ConflictsGrid.ItemsSource = await _coordinator.GetPendingConflictsAsync();
            var snapshot = await _coordinator.GetSnapshotAsync();
            DetailsText.Text = $"Pending: {snapshot.PendingChanges} | Applied: {snapshot.AppliedChanges} | Conflicts: {snapshot.Conflicts} | Rejected: {snapshot.RejectedChanges} | Active devices: {snapshot.ActiveDevices}";
        }
        catch (Exception ex) { StatusText.Text = $"Refresh failed: {ex.Message}"; }
    }

    private async void RevokeDevice_Click(object sender, RoutedEventArgs e)
    {
        if (_coordinator is null || DevicesGrid.SelectedItem is not SyncDeviceResult device)
        { StatusText.Text = "Select a device first."; return; }
        if (MessageBox.Show(this, $"Revoke access for {device.DisplayName}?", "Confirm device revocation",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        await RunAsync(async () =>
        {
            await _coordinator.RevokeDeviceAsync(device.DeviceId);
            await RefreshAsync();
            StatusText.Text = "Device access revoked.";
        });
    }

    private async void KeepServer_Click(object sender, RoutedEventArgs e) => await ResolveSelectedAsync(false);
    private async void AcceptDevice_Click(object sender, RoutedEventArgs e) => await ResolveSelectedAsync(true);

    private async Task ResolveSelectedAsync(bool acceptDevice)
    {
        if (_coordinator is null || ConflictsGrid.SelectedItem is not SyncConflictRecord conflict)
        { StatusText.Text = "Select a pending conflict."; return; }
        await RunAsync(async () =>
        {
            await _coordinator.ResolveConflictAsync(conflict.Id, acceptDevice);
            await RefreshAsync();
            StatusText.Text = "Conflict resolved.";
        });
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        try { await action(); }
        catch (Exception ex)
        {
            StatusText.Text = "Operation failed";
            MessageBox.Show(this, ex.Message, "Sync Center", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _busy = false; }
    }
}
