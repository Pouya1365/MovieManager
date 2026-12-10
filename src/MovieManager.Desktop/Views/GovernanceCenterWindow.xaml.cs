using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MovieManager.Desktop.Services;
using MovieManager.Modules.Profiles.Services;

namespace MovieManager.Desktop.Views;

public partial class GovernanceCenterWindow : Window
{
    private readonly GovernanceService _service = new();
    private ProfileSecurityRow? _selected;
    private List<PermissionRow> _permissions = [];

    public GovernanceCenterWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var profiles = await _service.GetProfilesAsync();
            ProfilesGrid.ItemsSource = profiles;
            ProfilesGrid.SelectedItem = profiles.FirstOrDefault(x => x.ProfileId == ActiveProfileContext.Current?.Id) ?? profiles.FirstOrDefault();
            await RefreshAuditAsync();
            await RefreshSecurityEventsAsync();
            StatusText.Text = $"Loaded {profiles.Count} profiles.";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ProfilesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProfilesGrid.SelectedItem is not ProfileSecurityRow row) return;
        _selected = row;
        RoleBox.SelectedIndex = row.Role switch { "Administrator" => 0, "ReadOnly" => 2, _ => 1 };
        EnabledBox.IsChecked = row.IsEnabled;
        PinBox.Clear();
        _permissions = await _service.GetPermissionsAsync(row.ProfileId);
        PermissionsGrid.ItemsSource = null;
        PermissionsGrid.ItemsSource = _permissions;
        var isAdmin = row.Role == "Administrator";
        PermissionsGrid.IsReadOnly = isAdmin;
        StatusText.Text = isAdmin ? "Administrator has unrestricted module access." : $"Editing permissions for {row.DisplayName}.";
    }

    private async void SaveProfileSecurity_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        try
        {
            var role = (RoleBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Standard";
            await _service.SaveProfileSecurityAsync(_selected.ProfileId, role, EnabledBox.IsChecked == true, PinBox.Password);
            PinBox.Clear(); await LoadAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Profile role and status saved.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void SetProfileSecurity_Click(object sender, RoutedEventArgs e) => await SaveProfileSecurity_ClickAsync();
    private async Task SaveProfileSecurity_ClickAsync()
    {
        if (_selected is null) return;
        try
        {
            var role = (RoleBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Standard";
            if (string.IsNullOrWhiteSpace(PinBox.Password)) throw new InvalidOperationException("Enter a PIN/password first.");
            await _service.SaveProfileSecurityAsync(_selected.ProfileId, role, EnabledBox.IsChecked == true, PinBox.Password);
            PinBox.Clear(); await LoadAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Profile PIN saved using PBKDF2-SHA256.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ClearPin_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        if (MovieManager.Localization.LocalizedMessageBox.Show("Clear this profile PIN?", "Clear PIN", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try { await _service.ClearPinAsync(_selected.ProfileId); await LoadAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Profile PIN cleared."); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void SavePermissions_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        try { await _service.SavePermissionsAsync(_selected.ProfileId, _permissions); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Module permissions saved."); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void RefreshAudit_Click(object sender, RoutedEventArgs e) => await RefreshAuditAsync();
    private async void RestoreAuditValue_Click(object sender, RoutedEventArgs e)
    {
        if (AuditGrid.SelectedItem is not MetadataAuditRow row) return;
        if (row.ChangeType == "Delete") { MovieManager.Localization.LocalizedMessageBox.Show("A deleted record cannot be recreated from a single-field history entry.", "Restore", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        if (MovieManager.Localization.LocalizedMessageBox.Show($"Restore the previous value of {row.EntityType}.{row.FieldName}? This creates a new audit event.", "Restore metadata", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try { await _service.RestoreAuditValueAsync(row.Id); await RefreshAuditAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Previous value restored and recorded as a new audit event."); }
        catch (Exception ex) { ShowError(ex); }
    }
    private async Task RefreshAuditAsync()
    {
        var filter = (AuditEntityFilter.SelectedItem as ComboBoxItem)?.Content?.ToString();
        AuditGrid.ItemsSource = await _service.GetAuditAsync(filter == "All entities" ? null : filter);
    }

    private async void RefreshSecurityEvents_Click(object sender, RoutedEventArgs e) => await RefreshSecurityEventsAsync();
    private async Task RefreshSecurityEventsAsync() => SecurityEventsGrid.ItemsSource = await _service.GetSecurityEventsAsync();

    private async void CreateEncryptedBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = await _service.CreateBackupAsync(BackupPasswordBox.Password);
            BackupPathBox.Text = path; await _service.LogEventAsync(ActiveProfileContext.Current?.Id, "EncryptedBackupCreated", "Encrypted backup created.");
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Encrypted backup created.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void VerifyBackup_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectBackup(); if (path is null) return;
        try { await _service.VerifyBackupAsync(path, BackupPasswordBox.Password); BackupPathBox.Text = path; StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Backup verified successfully."); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectBackup(); if (path is null) return;
        if (MovieManager.Localization.LocalizedMessageBox.Show("Restore replaces the current database after creating a safety backup. Continue?", "Restore MovieManager", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            await _service.RestoreBackupAsync(path, BackupPasswordBox.Password);
            await _service.LogEventAsync(ActiveProfileContext.Current?.Id, "BackupRestored", "A verified backup was restored.");
            MovieManager.Localization.LocalizedMessageBox.Show("Restore completed. Close and restart MovieManager.", "Restore", MessageBoxButton.OK, MessageBoxImage.Information);
            Close();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private static string? SelectBackup()
    {
        var dialog = new OpenFileDialog { Title = "Select MovieManager encrypted backup", Filter = "MovieManager backups|*.mmbak;*.zip" };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void ShowError(Exception ex) { StatusText.Text = ex.Message; MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Governance Center", MessageBoxButton.OK, MessageBoxImage.Error); }
}
