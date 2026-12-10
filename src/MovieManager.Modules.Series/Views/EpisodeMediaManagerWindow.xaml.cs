using System.Windows;
using System.Windows.Controls;
using MovieManager.Modules.Series.Models;
using MovieManager.Modules.Series.Services;

namespace MovieManager.Modules.Series.Views;

public partial class EpisodeMediaManagerWindow : Window
{
    private readonly int _episodeId;
    private readonly string _episodeTitle;
    private readonly EpisodeMediaManagerService _service = new();
    private bool _loading;

    public EpisodeMediaManagerWindow(int episodeId, string episodeTitle)
    {
        InitializeComponent();
        _episodeId = episodeId;
        _episodeTitle = episodeTitle;
        HeaderText.Text = $"Media manager · {_episodeTitle}";
        Loaded += async (_, _) => await LoadFilesAsync();
    }

    private async Task LoadFilesAsync(int? selectedFileId = null)
    {
        _loading = true;
        try
        {
            var files = await _service.GetFilesAsync(_episodeId);
            FilesGrid.ItemsSource = files;
            var selected = selectedFileId.HasValue
                ? files.FirstOrDefault(x => x.Id == selectedFileId.Value)
                : files.FirstOrDefault(x => x.IsPreferred) ?? files.FirstOrDefault();
            FilesGrid.SelectedItem = selected;
            if (selected is not null) await LoadTracksAsync(selected.Id);
            else
            {
                SubtitlesGrid.ItemsSource = null;
                AudioGrid.ItemsSource = null;
            }
            StatusText.Text = $"{files.Count} version(s) registered for this episode.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Episode media manager", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _loading = false; }
    }

    private async Task LoadTracksAsync(int fileId)
    {
        var tracks = await _service.GetTracksAsync(fileId);
        SubtitlesGrid.ItemsSource = tracks.Subtitles;
        AudioGrid.ItemsSource = tracks.Audio;
        StatusText.Text = $"{tracks.Subtitles.Count} subtitle track(s) · {tracks.Audio.Count} audio track(s)";
    }

    private async void File_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FilesGrid.SelectedItem is not EpisodeMediaFileRow row) return;
        try { await LoadTracksAsync(row.Id); }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Track loading", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void SetPreferred_Click(object sender, RoutedEventArgs e)
    {
        if (FilesGrid.SelectedItem is not EpisodeMediaFileRow row)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a version first.", "Preferred version",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            await _service.SetPreferredAsync(_episodeId, row.Id);
            await LoadFilesAsync(row.Id);
            StatusText.Text = $"'{row.VersionLabel}' is now the preferred version.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Preferred version", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void SaveVersion_Click(object sender, RoutedEventArgs e)
    {
        if (FilesGrid.SelectedItem is not EpisodeMediaFileRow row) return;
        try
        {
            FilesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            FilesGrid.CommitEdit(DataGridEditingUnit.Row, true);
            await _service.SaveVersionLabelAsync(_episodeId, row.Id, row.VersionLabel);
            await LoadFilesAsync(row.Id);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Version label saved.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Version label", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void SaveTracks_Click(object sender, RoutedEventArgs e)
    {
        if (FilesGrid.SelectedItem is not EpisodeMediaFileRow file) return;
        try
        {
            SubtitlesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            SubtitlesGrid.CommitEdit(DataGridEditingUnit.Row, true);
            AudioGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            AudioGrid.CommitEdit(DataGridEditingUnit.Row, true);
            var subtitles = SubtitlesGrid.Items.Cast<EpisodeSubtitleTrackRow>().ToList();
            var audio = AudioGrid.Items.Cast<EpisodeAudioTrackRow>().ToList();
            await _service.SaveTracksAsync(file.Id, subtitles, audio);
            await LoadTracksAsync(file.Id);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Track settings saved. Only one default per track type is allowed.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Track settings", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
