using System.Windows;
using MovieManager.Modules.Media.Services;

namespace MovieManager.Desktop.Views;

public partial class CinemaCommandCenterWindow : Window
{
    public CinemaCommandCenterWindow()
    {
        InitializeComponent();
        PlaybackSessionHub.SessionChanged += PlaybackSessionChanged;
        Closed += (_, _) => PlaybackSessionHub.SessionChanged -= PlaybackSessionChanged;
        UpdatePlaybackStatus();
    }

    private void PlaybackSessionChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(UpdatePlaybackStatus));
            return;
        }
        UpdatePlaybackStatus();
    }

    private void UpdatePlaybackStatus()
    {
        var active = PlaybackSessionHub.HasActiveSession;
        PreviousButton.IsEnabled = active && PlaybackSessionHub.CanGoPrevious;
        NextButton.IsEnabled = active && PlaybackSessionHub.CanGoNext;
        PlaybackTitleText.Text = active
            ? string.Format(MovieManager.Localization.LocalizationService.Current.TranslateText("Now playing: {0}"), PlaybackSessionHub.ActiveTitle)
            : MovieManager.Localization.LocalizationService.Current.TranslateText("No active playback");
        PlaybackStatusText.Text = active
            ? (MovieManager.Localization.LocalizationService.Current.TranslateText("Global playback controls are connected.") +
               (PlaybackSessionHub.IsEpisode
                   ? " · " + MovieManager.Localization.LocalizationService.Current.TranslateText("Episode navigation is available.")
                   : " · " + MovieManager.Localization.LocalizationService.Current.TranslateText("Previous / Next episode is available for series playback only.")))
            : MovieManager.Localization.LocalizationService.Current.TranslateText("Start a movie to enable global controls.");
    }

    private void OpenCopilot_Click(object sender, RoutedEventArgs e)
    {
        var window = new CinemaCopilotWindow { Owner = this };
        window.Show();
        StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Cinema Copilot opened.");
    }

    private void OpenGlobalQueue_Click(object sender, RoutedEventArgs e)
    {
        var window = new GlobalPlaybackQueueWindow { Owner = this };
        window.Show();
        StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Global queue opened.");
    }

    private void OpenQueue_Click(object sender, RoutedEventArgs e)
    {
        var window = new CinemaPlaylistStudioWindow { Owner = this };
        window.Show();
        StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Queue studio opened.");
    }

    private void OpenDashboard_Click(object sender, RoutedEventArgs e)
    {
        if (Owner is MovieManager.Desktop.MainWindow main) main.OpenCinemaDashboard();
        Close();
    }

    private async void Pause_Click(object sender, RoutedEventArgs e)
    {
        try { await PlaybackSessionHub.TogglePauseAsync(); }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Playback controls",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Previous_Click(object sender, RoutedEventArgs e)
    {
        try { await PlaybackSessionHub.PreviousAsync(); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        try { await PlaybackSessionHub.NextAsync(); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void ClosePlayer_Click(object sender, RoutedEventArgs e) => PlaybackSessionHub.CloseActive();
}
