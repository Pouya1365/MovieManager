using System.Windows;
using MovieManager.Modules.Profiles.Services;

namespace MovieManager.Modules.Profiles.Views;

public partial class ProfilePinPromptWindow : Window
{
    private readonly int _profileId;
    private int _failedAttempts;
    public bool IsVerified { get; private set; }
    public ProfilePinPromptWindow(int profileId, string displayName)
    {
        InitializeComponent(); _profileId = profileId; ProfileNameText.Text = displayName; Loaded += (_, _) => PinBox.Focus();
    }
    private async void Unlock_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            IsVerified = await new ProfileAccessService().VerifyPinAsync(_profileId, PinBox.Password);
            if (!IsVerified)
            {
                _failedAttempts++;
                MovieManager.Localization.LocalizedMessageBox.Show(_failedAttempts >= 5 ? "Too many failed attempts. Profile selection will be cancelled." : "Incorrect PIN/password.", "Unlock profile", MessageBoxButton.OK, MessageBoxImage.Warning);
                PinBox.Clear();
                if (_failedAttempts >= 5) { DialogResult = false; Close(); return; }
                PinBox.Focus(); return;
            }
            ProfileUnlockContext.MarkUnlocked(_profileId);
            DialogResult = true; Close();
        }
        catch (Exception ex) { MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Unlock profile", MessageBoxButton.OK, MessageBoxImage.Error); }
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) { DialogResult = false; Close(); }
}
