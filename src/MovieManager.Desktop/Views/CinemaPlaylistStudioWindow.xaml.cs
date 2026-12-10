using System.Windows;
using MovieManager.Desktop.Services;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.Views;
using MovieManager.Modules.Profiles.Services;

namespace MovieManager.Desktop.Views;

public partial class CinemaPlaylistStudioWindow : Window
{
    private readonly CinemaPersonalizationService _service = new();
    private readonly int _profileId;
    private List<CinemaPlaylist> _playlists = [];
    private bool _loading;
    private bool _queueRunning;
    private int _pendingQueueMove;
    private static string T(string value) => MovieManager.Localization.LocalizationService.Current.TranslateText(value);

    public CinemaPlaylistStudioWindow()
    {
        InitializeComponent();
        _profileId = ActiveProfileContext.Current?.Id ?? 0;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_profileId <= 0)
        {
            StatusText.Text = T("Select an active profile first.");
            return;
        }
        _loading = true;
        try
        {
            _playlists = await _service.LoadPlaylistsAsync(_profileId);
            if (_playlists.Count == 0)
                _playlists.Add(new CinemaPlaylist { Name = "Movie night" });
            PlaylistList.ItemsSource = null;
            PlaylistList.ItemsSource = _playlists;
            PlaylistList.SelectedIndex = 0;
        }
        finally { _loading = false; }
        await PersistAsync();
    }

    private void Playlist_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading || PlaylistList.SelectedItem is not CinemaPlaylist playlist) return;
        PlaylistNameBox.Text = playlist.Name;
        EntriesGrid.ItemsSource = null;
        EntriesGrid.ItemsSource = playlist.Entries.OrderBy(x => x.SortOrder).ToList();
    }

    private CinemaPlaylist? Current => PlaylistList.SelectedItem as CinemaPlaylist;

    private async Task PersistAsync()
    {
        if (_profileId > 0) await _service.SavePlaylistsAsync(_profileId, _playlists);
    }

    private async void NewPlaylist_Click(object sender, RoutedEventArgs e)
    {
        var playlist = new CinemaPlaylist { Name = $"Playlist {_playlists.Count + 1}" };
        _playlists.Add(playlist);
        PlaylistList.ItemsSource = null;
        PlaylistList.ItemsSource = _playlists;
        PlaylistList.SelectedItem = playlist;
        await PersistAsync();
    }

    private async void SaveName_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } playlist) return;
        var name = PlaylistNameBox.Text.Trim();
        if (name.Length == 0)
        {
            StatusText.Text = T("Playlist name cannot be empty.");
            return;
        }
        if (_playlists.Any(x => x.Id != playlist.Id && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText.Text = T("A playlist with this name already exists.");
            return;
        }
        playlist.Name = name;
        var selected = playlist.Id;
        PlaylistList.ItemsSource = null;
        PlaylistList.ItemsSource = _playlists;
        PlaylistList.SelectedItem = _playlists.FirstOrDefault(x => x.Id == selected);
        await PersistAsync();
        StatusText.Text = T("Playlist name saved.");
    }

    private async void DeletePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } playlist) return;
        if (MovieManager.Localization.LocalizedMessageBox.Show("Delete this playlist?", "Cinema Playlist Studio",
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _playlists.Remove(playlist);
        if (_playlists.Count == 0) _playlists.Add(new CinemaPlaylist { Name = "Movie night" });
        PlaylistList.ItemsSource = null;
        PlaylistList.ItemsSource = _playlists;
        PlaylistList.SelectedIndex = 0;
        await PersistAsync();
    }

    private async void AddMovie_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } playlist) return;
        if (!int.TryParse(MovieIdBox.Text, out var movieId) || movieId <= 0)
        {
            StatusText.Text = T("Enter a valid numeric Movie ID.");
            return;
        }
        try
        {
            var movie = await _service.FindMovieAsync(movieId);
            if (movie is null)
            {
                StatusText.Text = string.Format(T("Movie ID {0} was not found."), movieId);
                return;
            }
            await AddMovieToPlaylistAsync(playlist, new CinemaPlaylistEntry
            {
                MovieId = movieId, Title = movie.Value.Title, Year = movie.Value.Year,
                PosterPath = movie.Value.PosterPath
            });
            MovieIdBox.Clear();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void SearchMovies_Click(object sender, RoutedEventArgs e)
    {
        var query = MovieSearchBox.Text.Trim();
        if (query.Length < 2)
        {
            StatusText.Text = T("Enter at least two characters to search.");
            return;
        }
        try
        {
            SearchResultsGrid.ItemsSource = await _service.SearchMoviesAsync(query);
            StatusText.Text = string.Format(T("{0} matching movie(s)."), SearchResultsGrid.Items.Count);
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void AddSearchResult_Click(object sender, RoutedEventArgs e)
    {
        if (SearchResultsGrid.SelectedItem is not CinemaPlaylistEntry result || Current is not { } playlist) return;
        await AddMovieToPlaylistAsync(playlist, result);
    }

    private async Task AddMovieToPlaylistAsync(CinemaPlaylist playlist, CinemaPlaylistEntry result)
    {
        if (playlist.Entries.Any(x => x.MovieId == result.MovieId))
        {
            StatusText.Text = T("This movie is already in the playlist.");
            return;
        }
        playlist.HasResumePoint = false;
        playlist.ResumeIndex = 0;
        playlist.QueueOrderMovieIds = [];
        playlist.Entries.Add(new CinemaPlaylistEntry
        {
            MovieId = result.MovieId, Title = result.Title, Year = result.Year,
            SortOrder = playlist.Entries.Count
        });
        RefreshEntries();
        await PersistAsync();
        StatusText.Text = T("Movie added to playlist.");
    }

    private async void PlayPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } playlist || playlist.Entries.Count == 0) return;
        var orderedEntries = playlist.Entries.OrderBy(x => x.SortOrder).ToList();
        List<CinemaPlaylistEntry> queue;
        var savedOrder = playlist.QueueOrderMovieIds ?? [];
        if (playlist.HasResumePoint && savedOrder.Count == orderedEntries.Count &&
            savedOrder.OrderBy(x => x).SequenceEqual(orderedEntries.Select(x => x.MovieId).OrderBy(x => x)))
        {
            var byId = orderedEntries.ToDictionary(x => x.MovieId);
            queue = savedOrder.Select(id => byId[id]).ToList();
        }
        else
        {
            queue = orderedEntries;
            if (ShuffleQueueBox.IsChecked == true)
            {
                var random = Random.Shared;
                for (var i = queue.Count - 1; i > 0; i--)
                {
                    var j = random.Next(i + 1);
                    (queue[i], queue[j]) = (queue[j], queue[i]);
                }
            }
            playlist.QueueOrderMovieIds = queue.Select(x => x.MovieId).ToList();
            playlist.ResumeIndex = 0;
            playlist.HasResumePoint = true;
            await PersistAsync();
        }

        var index = playlist.HasResumePoint
            ? Math.Clamp(playlist.ResumeIndex, 0, Math.Max(0, queue.Count - 1)) : 0;
        var completedInRun = 0;
        _queueRunning = true;
        _pendingQueueMove = 0;
        StatusText.Text = T("Starting playlist playback…");
        while (index < queue.Count)
        {
            playlist.ResumeIndex = index;
            playlist.HasResumePoint = true;
            playlist.LastPlaybackUtc = DateTime.UtcNow;
            await PersistAsync();

            var player = new PlaybackWindow(queue[index].MovieId)
            {
                Owner = this,
                CloseOnCompletion = true
            };
            player.Show();
            await player.PlaybackSessionEnded;

            if (_pendingQueueMove != 0)
            {
                var move = _pendingQueueMove;
                _pendingQueueMove = 0;
                if (move > 0)
                    index = index + 1 >= queue.Count
                        ? (RepeatQueueBox.IsChecked == true ? 0 : queue.Count)
                        : index + 1;
                else
                    index = Math.Max(0, index - 1);

                if (index >= queue.Count)
                {
                    playlist.HasResumePoint = false;
                    playlist.ResumeIndex = 0;
                    playlist.QueueOrderMovieIds = [];
                    await PersistAsync();
                    break;
                }
                playlist.ResumeIndex = index;
                await PersistAsync();
                continue;
            }

            if (!player.WasCompleted)
            {
                _queueRunning = false;
                StatusText.Text = T("Playlist paused. The current movie was not completed.");
                await PersistAsync();
                return;
            }

            completedInRun++;
            StatusText.Text = string.Format(T("Completed {0} of {1}: {2}"),
                completedInRun, queue.Count, queue[index].Title);
            index++;
            playlist.ResumeIndex = index;
            if (index >= queue.Count && RepeatQueueBox.IsChecked == true)
            {
                index = 0;
                playlist.ResumeIndex = 0;
            }
            else if (index >= queue.Count)
            {
                playlist.HasResumePoint = false;
                playlist.ResumeIndex = 0;
                playlist.QueueOrderMovieIds = [];
            }
            await PersistAsync();
        }
        _queueRunning = false;
        StatusText.Text = T("Playlist completed.");
    }

    private void QueuePrevious_Click(object sender, RoutedEventArgs e) => RequestQueueMove(-1);
    private void QueueNext_Click(object sender, RoutedEventArgs e) => RequestQueueMove(1);

    private void RequestQueueMove(int direction)
    {
        if (!_queueRunning || !MovieManager.Modules.Media.Services.PlaybackSessionHub.HasActiveSession) return;
        _pendingQueueMove = direction;
        MovieManager.Modules.Media.Services.PlaybackSessionHub.CloseActive();
    }

    private async void GlobalPause_Click(object sender, RoutedEventArgs e)
    {
        try { await MovieManager.Modules.Media.Services.PlaybackSessionHub.TogglePauseAsync(); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void GlobalStop_Click(object sender, RoutedEventArgs e) =>
        MovieManager.Modules.Media.Services.PlaybackSessionHub.CloseActive();

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } playlist || EntriesGrid.SelectedItem is not CinemaPlaylistEntry entry) return;
        playlist.Entries.RemoveAll(x => x.MovieId == entry.MovieId);
        playlist.HasResumePoint = false;
        playlist.ResumeIndex = 0;
        playlist.QueueOrderMovieIds = [];
        NormalizeOrder(playlist);
        RefreshEntries();
        await PersistAsync();
    }

    private async void MoveUp_Click(object sender, RoutedEventArgs e) => await MoveAsync(-1);
    private async void MoveDown_Click(object sender, RoutedEventArgs e) => await MoveAsync(1);

    private async Task MoveAsync(int direction)
    {
        if (Current is not { } playlist || EntriesGrid.SelectedItem is not CinemaPlaylistEntry entry) return;
        var ordered = playlist.Entries.OrderBy(x => x.SortOrder).ToList();
        var index = ordered.FindIndex(x => x.MovieId == entry.MovieId);
        var target = index + direction;
        if (index < 0 || target < 0 || target >= ordered.Count) return;
        (ordered[index].SortOrder, ordered[target].SortOrder) = (ordered[target].SortOrder, ordered[index].SortOrder);
        playlist.HasResumePoint = false;
        playlist.ResumeIndex = 0;
        playlist.QueueOrderMovieIds = [];
        RefreshEntries(entry.MovieId);
        await PersistAsync();
    }

    private async void PlaySelected_Click(object sender, RoutedEventArgs e)
    {
        if (EntriesGrid.SelectedItem is not CinemaPlaylistEntry entry) return;
        try
        {
            var player = new PlaybackWindow(entry.MovieId) { Owner = this };
            player.Show();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        await Task.CompletedTask;
    }

    private void RefreshEntries(int? selectedId = null)
    {
        if (Current is not { } playlist) return;
        EntriesGrid.ItemsSource = null;
        EntriesGrid.ItemsSource = playlist.Entries.OrderBy(x => x.SortOrder).ToList();
        EntriesGrid.SelectedItem = playlist.Entries.FirstOrDefault(x => x.MovieId == selectedId);
    }

    private static void NormalizeOrder(CinemaPlaylist playlist)
    {
        var ordered = playlist.Entries.OrderBy(x => x.SortOrder).ToList();
        for (var i = 0; i < ordered.Count; i++) ordered[i].SortOrder = i;
    }
}
