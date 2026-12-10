using System.Windows;
using System.Windows.Controls;
using MovieManager.Modules.Settings.Services;

namespace MovieManager.Desktop.Views;

public partial class BackupCenterWindow : Window
{
    private readonly BackupService _backup = new();
    private readonly BackupAutomationService _automation;
    private bool _busy;

    public BackupCenterWindow()
    {
        InitializeComponent();
        BackupPathText.Text = _backup.BackupDirectory;
        _automation = new BackupAutomationService(_backup,
            MovieManager.Infrastructure.Data.DatabaseBootstrapper.DataDirectory,
            ct => Task.FromResult(PromptPassword("Scheduled backup password", "Enter a password for this encrypted backup.")));
        Loaded += async (_, _) =>
        {
            await RefreshAsync();
            var options = await _automation.LoadOptionsAsync();
            AutoBackupCheck.IsChecked = options.Enabled;
            IntervalBox.Text = options.IntervalHours.ToString();
            RetentionBox.Text = options.RetentionCount.ToString();
            EncryptAutoCheck.IsChecked = options.EncryptBackups;
        };
        Closed += async (_, _) => await _automation.DisposeAsync();
    }

    private BackupInfo? Selected => BackupsGrid.SelectedItem as BackupInfo;

    private async Task RunBusyAsync(string message, Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        StatusText.Text = message;
        try { await action(); }
        catch (OperationCanceledException) { StatusText.Text = "Operation cancelled."; }
        catch (Exception ex)
        {
            StatusText.Text = "Operation failed.";
            MessageBox.Show(this, ex.Message, "Backup Center", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _busy = false; }
    }

    private Task RefreshAsync()
    {
        BackupsGrid.ItemsSource = _backup.ListBackups();
        FooterText.Text = $"{_backup.ListBackups().Count} backup(s) found.";
        return Task.CompletedTask;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        var password = PromptPassword("Optional backup password", "Leave blank for an unencrypted ZIP backup.");
        if (password is null) return;
        await RunBusyAsync("Creating and verifying backup...", async () =>
        {
            var path = await _backup.CreateBackupAsync(string.IsNullOrWhiteSpace(password) ? null : password);
            await _backup.VerifyAsync(path, string.IsNullOrWhiteSpace(password) ? null : password);
            await RefreshAsync();
            StatusText.Text = "Backup created and verified.";
            FooterText.Text = path;
        });
    }

    private async void Verify_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } item) { StatusText.Text = "Select a backup first."; return; }
        var password = item.FilePath.EndsWith(".mmbak", StringComparison.OrdinalIgnoreCase)
            ? PromptPassword("Backup password", "Enter the password used when this backup was created.") : null;
        if (password is null && item.FilePath.EndsWith(".mmbak", StringComparison.OrdinalIgnoreCase)) return;
        await RunBusyAsync("Verifying backup...", async () =>
        {
            await _backup.VerifyAsync(item.FilePath, password);
            StatusText.Text = "Backup integrity verified successfully.";
        });
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } item) { StatusText.Text = "Select a backup first."; return; }
        var encrypted = item.FilePath.EndsWith(".mmbak", StringComparison.OrdinalIgnoreCase);
        var password = encrypted ? PromptPassword("Backup password", "Enter the password used when this backup was created.") : null;
        if (encrypted && password is null) return;
        var answer = MessageBox.Show(this,
            "Restoring replaces the current database. A safety backup will be created first. Close other MovieManager windows before continuing. Restore now?",
            "Confirm restore", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;
        await RunBusyAsync("Restoring backup...", async () =>
        {
            await _backup.RestoreAsync(item.FilePath, password, restoreAssets: true, createSafetyBackup: true);
            StatusText.Text = "Restore completed. Restart MovieManager to reload all data.";
            MessageBox.Show(this, "Restore completed. Close and restart MovieManager before continuing.",
                "Backup Center", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

    private async void SaveSchedule_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(IntervalBox.Text, out var hours) ||
            !int.TryParse(RetentionBox.Text, out var retention))
        {
            MessageBox.Show(this, "Enter a valid interval in hours.", "Backup Center",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        await RunBusyAsync("Saving backup schedule...", async () =>
        {
            await _automation.SaveOptionsAsync(new BackupAutomationOptions
            {
                Enabled = AutoBackupCheck.IsChecked == true,
                IntervalHours = hours,
                RetentionCount = retention,
                EncryptBackups = EncryptAutoCheck.IsChecked == true,
                BackupOnStart = true
            });
            StatusText.Text = "Backup schedule saved.";
        });
    }

    private async void StartScheduler_Click(object sender, RoutedEventArgs e)
    {
        await RunBusyAsync("Starting backup scheduler...", async () =>
        {
            await SaveScheduleAsync();
            await _automation.StartAsync();
            StatusText.Text = "Automatic backup scheduler started.";
        });
    }

    private async Task SaveScheduleAsync()
    {
        if (!int.TryParse(IntervalBox.Text, out var hours) ||
            !int.TryParse(RetentionBox.Text, out var retention))
            throw new InvalidOperationException("Enter a valid backup interval and retention count.");
        await _automation.SaveOptionsAsync(new BackupAutomationOptions
        {
            Enabled = AutoBackupCheck.IsChecked == true,
            IntervalHours = hours,
            RetentionCount = retention,
            EncryptBackups = EncryptAutoCheck.IsChecked == true,
            BackupOnStart = true
        });
    }

    private async void StopScheduler_Click(object sender, RoutedEventArgs e)
    {
        await RunBusyAsync("Stopping backup scheduler...", async () =>
        {
            await _automation.StopAsync();
            StatusText.Text = "Automatic backup scheduler stopped.";
        });
    }

    private string? PromptPassword(string title, string hint)
    {
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var box = new PasswordBox { MinWidth = 320 };
        panel.Children.Add(box);
        var dialog = new Window
        {
            Title = title, Owner = this, Width = 430, Height = 180,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel, ResizeMode = ResizeMode.NoResize,
            Background = TryFindResource("Surface") as System.Windows.Media.Brush
                ?? SystemColors.WindowBrush
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var ok = new Button { Content = "Continue", IsDefault = true, MinWidth = 90, Margin = new Thickness(4) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, Margin = new Thickness(4) };
        ok.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(ok); buttons.Children.Add(cancel); panel.Children.Add(buttons);
        return dialog.ShowDialog() == true ? box.Password : null;
    }
}
