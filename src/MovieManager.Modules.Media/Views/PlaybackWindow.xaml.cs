using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using MovieManager.Modules.Media.Services;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;
using MovieManager.Modules.Settings.Services;
using System.Windows.Controls.Primitives;

namespace MovieManager.Modules.Media.Views;

public partial class PlaybackWindow : Window
{
    private readonly int _itemId;
    private readonly bool _isEpisodeRequested;
    private readonly bool _autoStart;
    private readonly string? _initialMpvPath;
    private readonly SmartPlaybackService _service = new();
    private readonly PlaybackSessionHistoryService _historyService = new();
    private Guid? _historySessionId;
    private readonly DispatcherTimer _nextEpisodeTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private PlaybackLaunchInfo? _launchInfo;
    private Process? _mpvProcess;
    private MpvIpcClient? _ipc;
    private bool _busy;
    private bool _stopping;
    private bool _loadingTracks;
    private bool _isFullscreen;
    private WindowStyle _previousWindowStyle;
    private ResizeMode _previousResizeMode;
    private WindowState _previousWindowState;
    private double _position;
    private double _duration;
    private double _audioDelay;
    private double _subtitleDelay;
    private bool _userRequestedStop;
    private bool _completionHandled;
    private readonly TaskCompletionSource<bool> _sessionEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _ignoreProcessExit;
    private int _nextCountdown = 15;
    private IReadOnlyList<SeriesEpisodeChoice> _seriesEpisodes = [];
    private PictureInPictureWindow? _pictureInPictureWindow;
    private bool _isCinemaRoom;
    private bool _cinemaRoomWasFullscreen;
    private bool _isTimelineDragging;
    private GridLength[]? _normalRowHeights;
    private Thickness _normalRootMargin;
    private Brush? _normalWindowBackground;

    /// <summary>Optional starting position used by scene bookmarks. Applied only after MPV IPC is connected.</summary>
    public double? InitialSeekSeconds { get; set; }
    public int? InitialMediaFileId { get; set; }
    /// <summary>When enabled, close the player after a successfully recorded completion.</summary>
    public bool CloseOnCompletion { get; set; }
    public bool WasCompleted => _completionHandled;
    public Task PlaybackSessionEnded => _sessionEnded.Task;

    /// <summary>Toggle playback pause from an owning queue/controller window.</summary>
    public async Task TogglePauseFromControllerAsync()
    {
        if (_ipc is not null && !_stopping)
            await _ipc.PauseAsync();
    }

    /// <summary>Close this playback session from an owning queue/controller window.</summary>
    public void CloseFromController() => Dispatcher.BeginInvoke(new Action(Close));

    public PlaybackWindow(int movieId) : this(movieId, false, false, null) { }
    public PlaybackWindow(int itemId, bool isEpisode) : this(itemId, isEpisode, false, null) { }
    public PlaybackWindow(int itemId, bool isEpisode, bool autoStart) : this(itemId, isEpisode, autoStart, null) { }

    public PlaybackWindow(int itemId, bool isEpisode, bool autoStart, string? mpvPath)
    {
        InitializeComponent();
        _normalRowHeights = RootLayoutGrid.RowDefinitions.Select(x => x.Height).ToArray();
        _normalRootMargin = RootLayoutGrid.Margin;
        _normalWindowBackground = Background;
        MovieManager.Localization.LocalizationService.Current.PropertyChanged += Localization_PropertyChanged;
        ApplyPlaybackLocalization();
        _itemId = itemId;
        _isEpisodeRequested = isEpisode;
        _autoStart = autoStart;
        _initialMpvPath = mpvPath;
        if (!string.IsNullOrWhiteSpace(_initialMpvPath))
            MpvPathBox.Text = _initialMpvPath;
        _timer.Tick += Timer_Tick;
        _nextEpisodeTimer.Tick += NextEpisodeTimer_Tick;
        Loaded += async (_, _) =>
        {
            await LoadAsync();
            if (_autoStart && _launchInfo is not null)
                await StartPlaybackCoreAsync();
        };
        Closed += async (_, _) =>
        {
            try
            {
                MovieManager.Localization.LocalizationService.Current.PropertyChanged -= Localization_PropertyChanged;
                PlaybackSessionHub.Unregister(TogglePauseFromControllerAsync);
                _nextEpisodeTimer.Stop();
                _pictureInPictureWindow?.Close();
                _pictureInPictureWindow = null;
                await StopPlaybackAsync();
            }
            finally { _sessionEnded.TrySetResult(_completionHandled); }
        };
    }

    private async Task LoadAsync()
    {
        try
        {
            var appSettings = await new SettingsService().LoadAsync();
            if (string.IsNullOrWhiteSpace(_initialMpvPath))
                MpvPathBox.Text = string.IsNullOrWhiteSpace(appSettings.MpvExecutablePath)
                    ? "mpv.exe" : appSettings.MpvExecutablePath;

            _launchInfo = _isEpisodeRequested
                ? await _service.ResolveEpisodeAsync(_itemId, specificFileId: InitialMediaFileId)
                : await _service.ResolveMovieAsync(_itemId, specificFileId: InitialMediaFileId);
            var preferences = await _service.LoadPreferencesAsync(_launchInfo.ProfileId);
            MovieTitleText.Text = _launchInfo.MovieTitle;
            AddToGlobalQueueButton.IsEnabled = true;
            VersionText.Text = _launchInfo.IsEpisode
                ? $"{_launchInfo.SeriesTitle} · Season {_launchInfo.SeasonNumber} · Episode {_launchInfo.EpisodeNumber} · {_launchInfo.VersionLabel} · {_launchInfo.ProfileName}"
                : $"Version: {_launchInfo.VersionLabel} · Profile: {_launchInfo.ProfileName} · Resume: {FormatTime(_launchInfo.ResumeSeconds)}";
            StatusText.Text = _launchInfo.ResumeSeconds >= 5
                ? MovieManager.Localization.LocalizationService.Current.TranslateText("A previous playback position was found. It will resume automatically.")
                : MovieManager.Localization.LocalizationService.Current.TranslateText("Ready. Video will play inside this window.");
            await LoadSceneBookmarksAsync();
            _preferredAudio = preferences.AudioLanguage;
            _preferredSubtitle = preferences.SubtitleLanguage;
            _preferredAudioTrackId = preferences.AudioTrackId;
            _preferredSubtitleTrackId = preferences.SubtitleTrackId;
            _subtitleDelay = preferences.SubtitleDelaySeconds;
            _applyingSubtitlePreferences = true;
            SubtitleSizeSlider.Value = Math.Clamp(preferences.SubtitleFontSize, 16, 60);
            SubtitlePositionSlider.Value = Math.Clamp(preferences.SubtitlePosition, 0, 100);
            SubtitleSizeText.Text = ((int)SubtitleSizeSlider.Value).ToString(CultureInfo.InvariantCulture);
            _applyingSubtitlePreferences = false;
            if (_launchInfo.IsEpisode && _launchInfo.EpisodeId.HasValue)
            {
                _seriesEpisodes = await _service.GetSeriesEpisodesAsync(_launchInfo.EpisodeId.Value);
                EpisodeListBox.ItemsSource = _seriesEpisodes.Select(x => new SeriesEpisodeChoice(
                    x.EpisodeId, x.SeasonNumber, x.EpisodeNumber,
                    $"S{x.SeasonNumber:00}E{x.EpisodeNumber:00} · {x.Title}" +
                    (x.IsWatched ? " ✓" : "") + (x.HasMedia ? "" : " · No file"),
                    x.IsWatched, x.HasMedia)).ToList();
                EpisodeListBox.SelectedValuePath = nameof(SeriesEpisodeChoice.EpisodeId);
                EpisodeListBox.SelectedValue = _launchInfo.EpisodeId.Value;
                EpisodeListBox.IsEnabled = true;
                PlaySelectedEpisodeButton.IsEnabled = true;
                MarkIntroStartButton.IsEnabled = true;
                MarkIntroEndButton.IsEnabled = true;
                MarkRecapStartButton.IsEnabled = true;
                MarkRecapEndButton.IsEnabled = true;
            }
            else
            {
                EpisodeListBox.Visibility = Visibility.Collapsed;
                PlaySelectedEpisodeButton.Visibility = Visibility.Collapsed;
                MarkIntroStartButton.Visibility = Visibility.Collapsed;
                MarkIntroEndButton.Visibility = Visibility.Collapsed;
                MarkRecapStartButton.Visibility = Visibility.Collapsed;
                MarkRecapEndButton.Visibility = Visibility.Collapsed;
                NextCountdownBox.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not prepare playback.");
            PlayButton.IsEnabled = false;
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Smart Playback", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string _preferredAudio = "auto";
    private string _preferredSubtitle = "auto";
    private string? _preferredAudioTrackId;
    private string? _preferredSubtitleTrackId;
    private bool _applyingSubtitlePreferences;

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select mpv.exe",
            Filter = "MPV executable|mpv.exe|Executable files|*.exe|All files|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true) MpvPathBox.Text = dialog.FileName;
    }

    private async void AddToGlobalQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_launchInfo is null) return;
        try
        {
            var queueService = new GlobalPlaybackQueueService();
            var queue = await queueService.LoadAsync(_launchInfo.ProfileId);
            var itemId = _launchInfo.IsEpisode ? _launchInfo.EpisodeId ?? _itemId : _launchInfo.MovieId;
            await queueService.AddAsync(queue, itemId, _launchInfo.IsEpisode, MovieTitleText.Text);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Added to global queue.");
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not add to queue: ") + ex.Message;
        }
    }

    private async void Start_Click(object sender, RoutedEventArgs e) =>
        await StartPlaybackCoreAsync();

    private async Task StartPlaybackCoreAsync()
    {
        if (_busy || _launchInfo is null) return;
        _busy = true;
        _stopping = false;
        _ignoreProcessExit = false;
        _userRequestedStop = false;
        _completionHandled = false;
        try
        {
            var mpvPath = MpvPathBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(mpvPath))
                throw new InvalidOperationException("Select mpv.exe or add it to PATH.");
            if (VideoHost.VideoHandle == IntPtr.Zero)
                throw new InvalidOperationException("The embedded video surface is not ready. Close and reopen the playback window.");

            await _service.SavePreferencesAsync(new PlaybackPreferences(
                _launchInfo.ProfileId, _preferredAudio, _preferredSubtitle, _preferredAudioTrackId,
                _preferredSubtitleTrackId, _subtitleDelay, (int)SubtitleSizeSlider.Value,
                (int)SubtitlePositionSlider.Value));

            var pipeName = "MovieManager-" + Guid.NewGuid().ToString("N");
            _mpvProcess = _service.StartMpv(mpvPath, _launchInfo,
                _preferredAudio, _preferredSubtitle, pipeName, VideoHost.VideoHandle);
            _mpvProcess.EnableRaisingEvents = true;
            _mpvProcess.Exited += (_, _) => Dispatcher.InvokeAsync(async () =>
            {
                if (!_stopping && !_ignoreProcessExit) await HandleMpvExitedAsync();
            });

            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Connecting to embedded MPV…");
            try
            {
                _ipc = await MpvIpcClient.ConnectAsync(pipeName, TimeSpan.FromSeconds(20));
                PlaybackSessionHub.Register(MovieTitleText.Text, TogglePauseFromControllerAsync, CloseFromController,
                    _isEpisodeRequested ? NavigatePreviousEpisodeAsync : null,
                    _isEpisodeRequested ? NavigateNextEpisodeFromControllerAsync : null,
                    _isEpisodeRequested);
                var historyItemId = _launchInfo.IsEpisode ? _launchInfo.EpisodeId ?? _itemId : _launchInfo.MovieId;
                try
                {
                    _historySessionId = await _historyService.StartAsync(_launchInfo.ProfileId, historyItemId,
                        _launchInfo.IsEpisode, MovieTitleText.Text, _launchInfo.ResumeSeconds);
                }
                catch { /* Playback must remain available even if the optional session-history file cannot be written. */ }
            }
            catch (Exception ipcException)
            {
                var processState = _mpvProcess is null
                    ? "MPV process was not created."
                    : _mpvProcess.HasExited
                        ? $"MPV exited with code {_mpvProcess.ExitCode} before creating its IPC pipe."
                        : "MPV is still running, but its IPC pipe did not become available.";
                var logDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MovieManager", "Logs");
                throw new InvalidOperationException(
                    $"Could not connect to MPV IPC pipe '{pipeName}'. {processState} " +
                    $"Check MPV logs in: {logDirectory}", ipcException);
            }
            PlayButton.IsEnabled = false;
            RemoteControlButton.IsEnabled = true;
            SceneBookmarkButton.IsEnabled = true;
            SetPlaybackControlsEnabled(true);
            MpvPathBox.IsEnabled = false;
            FullscreenButton.IsEnabled = true;
            CinemaRoomButton.IsEnabled = true;
            TimelineSlider.IsEnabled = true;
            PictureInPictureButton.IsEnabled = true;
            SceneImageSearchButton.IsEnabled = true;
            _timer.Start();
            await LoadTracksAsync();
            if (InitialSeekSeconds is double bookmarkPosition && bookmarkPosition > 0)
            {
                var safePosition = _duration > 0 ? Math.Min(bookmarkPosition, Math.Max(0, _duration - 1)) : bookmarkPosition;
                await _ipc.SeekAsync(safePosition, CancellationToken.None);
                InitialSeekSeconds = null;
            }
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Playing inside Movie Manager. Progress is saved every five seconds.");
            JumpToBookmarkButton.IsEnabled = SceneBookmarkListBox.Items.Count > 0;
            PreviousMarkerButton.IsEnabled = SceneBookmarkListBox.Items.Count > 0;
            NextMarkerButton.IsEnabled = SceneBookmarkListBox.Items.Count > 0;
            await RefreshProgressAsync();
            VideoHost.Focus();
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Playback could not start.");
            await StopPlaybackAsync();
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Smart Playback", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _busy = false; }
    }

    private void SetPlaybackControlsEnabled(bool enabled)
    {
        PauseButton.IsEnabled = enabled;
        BackButton.IsEnabled = enabled;
        ForwardButton.IsEnabled = enabled;
        StopButton.IsEnabled = enabled;
        AudioDelayMinusButton.IsEnabled = enabled;
        AudioDelayPlusButton.IsEnabled = enabled;
        SubtitleDelayMinusButton.IsEnabled = enabled;
        SubtitleDelayPlusButton.IsEnabled = enabled;
        AudioTrackBox.IsEnabled = enabled;
        SubtitleTrackBox.IsEnabled = enabled;
        LoadExternalSubtitleButton.IsEnabled = enabled;
        SpeedBox.IsEnabled = enabled;
        SubtitleSizeSlider.IsEnabled = enabled;
        SubtitlePositionSlider.IsEnabled = enabled;
        TimelineSlider.IsEnabled = enabled;
    }

    private async Task LoadTracksAsync()
    {
        if (_ipc is null) return;
        try
        {
            _loadingTracks = true;

            // MPV creates its IPC pipe before it has necessarily opened the media file.
            // During that short window track-list can be unavailable or still empty.
            // Retry until MPV has finished loading the file instead of permanently
            // populating the selectors with empty collections.
            JsonElement? value = null;
            Exception? lastTrackError = null;
            for (var attempt = 0; attempt < 30; attempt++)
            {
                try
                {
                    value = await _ipc.GetPropertyAsync("track-list");
                    lastTrackError = null;
                    if (value is JsonElement tracks &&
                        tracks.ValueKind == JsonValueKind.Array && tracks.GetArrayLength() > 0)
                        break;
                }
                catch (InvalidOperationException ex) when (
                    ex.Message.Contains("property unavailable", StringComparison.OrdinalIgnoreCase))
                {
                    lastTrackError = ex;
                }

                await Task.Delay(500);
            }

            var audioTracks = new List<TrackChoice>();
            var subtitleTracks = new List<TrackChoice>
            {
                new("no", "Off / خاموش", true, "off")
            };

            if (value is JsonElement trackList && trackList.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in trackList.EnumerateArray())
                {
                    var type = ReadString(item, "type");
                    var id = ReadString(item, "id");
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    var language = ReadString(item, "lang");
                    var title = ReadString(item, "title");
                    var codec = ReadString(item, "codec");
                    var selected = ReadBoolean(item, "selected");
                    var external = ReadBoolean(item, "external");
                    var label = string.Join(" · ", new[] { language, title, codec }
                        .Where(x => !string.IsNullOrWhiteSpace(x)));
                    if (string.IsNullOrWhiteSpace(label)) label = $"{type} track {id}";
                    if (external) label += " · External";

                    var choice = new TrackChoice(id, label, selected, language);
                    if (type == "audio") audioTracks.Add(choice);
                    else if (type == "sub") subtitleTracks.Add(choice);
                }
            }

            AudioTrackBox.ItemsSource = audioTracks;
            AudioTrackBox.DisplayMemberPath = nameof(TrackChoice.Label);
            AudioTrackBox.ToolTip = audioTracks.Count == 0
                ? (lastTrackError is null ? "No audio tracks were reported by MPV." :
                    "MPV did not make track-list available: " + lastTrackError.Message)
                : null;
            var preferredTrack = !string.IsNullOrWhiteSpace(_preferredAudioTrackId)
                ? audioTracks.FirstOrDefault(x => x.Id == _preferredAudioTrackId)
                : null;
            var selectedAudioTrack = preferredTrack
                ?? audioTracks.FirstOrDefault(x => x.IsSelected)
                ?? audioTracks.FirstOrDefault(x =>
                    _preferredAudio != "auto" && x.Label.Contains(_preferredAudio, StringComparison.OrdinalIgnoreCase))
                ?? audioTracks.FirstOrDefault();

            AudioTrackBox.SelectedItem = selectedAudioTrack;
            // Restore the exact MPV track id, not merely its language. Multiple tracks
            // can share a language or have no language metadata at all.
            if (preferredTrack is not null)
                await _ipc.SetPropertyAsync("aid", TrackIdValue(preferredTrack.Id));

            SubtitleTrackBox.ItemsSource = subtitleTracks;
            SubtitleTrackBox.DisplayMemberPath = nameof(TrackChoice.Label);
            SubtitleTrackBox.ToolTip = subtitleTracks.Count <= 1
                ? "No subtitle tracks were reported by MPV."
                : null;
            var preferredSubtitleTrack = !string.IsNullOrWhiteSpace(_preferredSubtitleTrackId)
                ? subtitleTracks.FirstOrDefault(x => x.Id == _preferredSubtitleTrackId)
                : null;
            var selectedSubtitleTrack = preferredSubtitleTrack
                ?? subtitleTracks.FirstOrDefault(x => x.IsSelected)
                ?? subtitleTracks.FirstOrDefault(x => x.Id == "no" && _preferredSubtitle == "off")
                ?? subtitleTracks.FirstOrDefault(x =>
                    _preferredSubtitle != "auto" && x.Label.Contains(_preferredSubtitle, StringComparison.OrdinalIgnoreCase))
                ?? subtitleTracks.FirstOrDefault();

            SubtitleTrackBox.SelectedItem = selectedSubtitleTrack;
            if (preferredSubtitleTrack is not null)
                await _ipc.SetPropertyAsync("sid", TrackIdValue(preferredSubtitleTrack.Id));

            // Restore subtitle presentation settings after MPV has loaded the media.
            await _ipc.SetPropertyAsync("sub-delay", _subtitleDelay);
            await _ipc.SetPropertyAsync("sub-font-size", (int)SubtitleSizeSlider.Value);
            await _ipc.SetPropertyAsync("sub-pos", (int)SubtitlePositionSlider.Value);
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not read MPV tracks: ") + ex.Message;
        }
        finally { _loadingTracks = false; }
    }

    private async void AudioTrack_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingTracks || _ipc is null || AudioTrackBox.SelectedItem is not TrackChoice track) return;
        try
        {
            await _ipc.SetPropertyAsync("aid", TrackIdValue(track.Id));
            _preferredAudioTrackId = track.Id;
            if (track.Language is "fa" or "en") _preferredAudio = track.Language;
            await SaveLanguagePreferencesAsync();
        }
        catch (Exception ex) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Audio track change failed: ") + ex.Message; }
    }

    private static string InferSubtitleLanguageFromFileName(string filePath)
    {
        var name = Path.GetFileNameWithoutExtension(filePath).ToLowerInvariant();
        // Use explicit language tags only. Never guess from the subtitle text or
        // assume a language when the filename does not identify one.
        var tokens = System.Text.RegularExpressions.Regex.Split(name, @"[. _\-\[\]()]+");
        foreach (var token in tokens)
        {
            if (token is "fa" or "fas" or "per" or "persian" or "farsi") return "fa";
            if (token is "en" or "eng" or "english") return "en";
            if (token is "ar" or "ara" or "arabic") return "ar";
            if (token is "de" or "deu" or "ger" or "german") return "de";
            if (token is "fr" or "fra" or "fre" or "french") return "fr";
            if (token is "es" or "spa" or "spanish") return "es";
            if (token is "it" or "ita" or "italian") return "it";
            if (token is "ru" or "rus" or "russian") return "ru";
            if (token is "tr" or "tur" or "turkish") return "tr";
        }

        return "und";
    }

    private async void LoadExternalSubtitle_Click(object sender, RoutedEventArgs e)
    {
        if (_ipc is null) return;

        var dialog = new OpenFileDialog
        {
            Title = "Select an external subtitle file",
            Filter = "Subtitle files|*.srt;*.ass;*.ssa;*.vtt;*.sub;*.txt|All files|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != true) return;

        var extension = Path.GetExtension(dialog.FileName);
        var supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".srt", ".ass", ".ssa", ".vtt", ".sub", ".txt" };
        if (!supported.Contains(extension))
        {
            MovieManager.Localization.LocalizedMessageBox.Show(this,
                "Supported formats: SRT, ASS, SSA, VTT, SUB and TXT.",
                "External subtitle", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            await _ipc.CommandAsync(CancellationToken.None, "sub-add", dialog.FileName, "select");
            _preferredSubtitleTrackId = null;
            _preferredSubtitle = "auto";
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("External subtitle loaded: ") + Path.GetFileName(dialog.FileName);
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not load external subtitle: ") + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(this, ex.Message, "External subtitle",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        await Task.Delay(250);
        await LoadTracksAsync();

        // Keep the subtitle attached to this exact movie/episode file version,
        // so Smart Playback can offer it again on the next launch.
        var saveAsDefault = MovieManager.Localization.LocalizedMessageBox.Show(
            this,
            "Save this subtitle to the media library so it is available next time?\n\n" +
            "Choose Yes to also make it the default subtitle for this file.",
            "Save external subtitle",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) == MessageBoxResult.Yes;

        try
        {
            var manager = new SubtitleManagerService();
            var detectedLanguage = InferSubtitleLanguageFromFileName(dialog.FileName);
            await manager.AttachExternalSubtitleAsync(
                _launchInfo!.IsEpisode ? "Episode" : "Movie",
                _launchInfo.MovieFileId,
                dialog.FileName,
                detectedLanguage,
                Path.GetFileNameWithoutExtension(dialog.FileName),
                saveAsDefault);
            StatusText.Text = saveAsDefault
                ? $"Subtitle loaded and saved as default ({detectedLanguage}) for this media file."
                : $"Subtitle loaded and saved to the media library ({detectedLanguage}).";
        }
        catch (InvalidOperationException ex) when (
            ex.Message.Contains("already linked", StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Subtitle loaded. It was already saved in the media library.");
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Subtitle is loaded for this session, but could not be saved: ") + ex.Message;
        }
    }

    private async void SubtitleTrack_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingTracks || _ipc is null || SubtitleTrackBox.SelectedItem is not TrackChoice track) return;
        try
        {
            await _ipc.SetPropertyAsync("sid", TrackIdValue(track.Id));
            _preferredSubtitleTrackId = track.Id == "no" ? null : track.Id;
            _preferredSubtitle = track.Language is "fa" or "en" ? track.Language :
                track.Id == "no" ? "off" : "auto";
            await SaveLanguagePreferencesAsync();
        }
        catch (Exception ex) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Subtitle track change failed: ") + ex.Message; }
    }

    private async Task SaveLanguagePreferencesAsync()
    {
        if (_launchInfo is null) return;
        await _service.SavePreferencesAsync(new PlaybackPreferences(
            _launchInfo.ProfileId, _preferredAudio, _preferredSubtitle, _preferredAudioTrackId,
            _preferredSubtitleTrackId, _subtitleDelay, (int)SubtitleSizeSlider.Value,
            (int)SubtitlePositionSlider.Value));
    }

    private async void Speed_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_ipc is null || SpeedBox.SelectedItem is not ComboBoxItem item ||
            !double.TryParse(item.Tag?.ToString(), CultureInfo.InvariantCulture, out var speed)) return;
        try { await _ipc.SetPropertyAsync("speed", speed); }
        catch (Exception ex) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Speed change failed: ") + ex.Message; }
    }

    private async void SubtitleSize_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // WPF can raise ValueChanged while InitializeComponent is still creating
        // controls. The named TextBlock may not have been assigned at that moment.
        if (SubtitleSizeText is not null)
            SubtitleSizeText.Text = ((int)e.NewValue).ToString(CultureInfo.InvariantCulture);

        if (_applyingSubtitlePreferences || _ipc is null) return;
        try
        {
            await _ipc.SetPropertyAsync("sub-font-size", (int)e.NewValue);
            await SaveLanguagePreferencesAsync();
        }
        catch (Exception ex) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Subtitle size change failed: ") + ex.Message; }
    }

    private async void SubtitlePosition_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_applyingSubtitlePreferences || _ipc is null) return;
        try
        {
            await _ipc.SetPropertyAsync("sub-pos", (int)e.NewValue);
            await SaveLanguagePreferencesAsync();
        }
        catch (Exception ex) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Subtitle position change failed: ") + ex.Message; }
    }

    private async void Pause_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_ipc is null) return;
            await _ipc.PauseAsync();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Pause / resume command sent.");
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void RemoteControl_Click(object sender, RoutedEventArgs e)
    {
        if (_ipc is null)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(this, "Start playback before opening the remote control room.",
                "Remote Control", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var window = new RemoteControlWindow(GetRemoteSnapshotAsync, ExecuteRemoteCommandAsync)
        {
            Owner = this
        };
        window.ShowDialog();
    }

    private async Task<RemotePlaybackSnapshot> GetRemoteSnapshotAsync(CancellationToken ct)
    {
        if (!Dispatcher.CheckAccess())
            return await Dispatcher.InvokeAsync(() => GetRemoteSnapshotAsync(ct)).Task.Unwrap();
        if (_ipc is null || _launchInfo is null)
            return new RemotePlaybackSnapshot("No active playback", false, 0, 0, 0, DateTimeOffset.UtcNow);

        var paused = await _ipc.GetBooleanAsync("pause", ct) ?? false;
        var position = await _ipc.GetNumberAsync("time-pos", ct) ?? _position;
        var duration = await _ipc.GetNumberAsync("duration", ct) ?? _duration;
        var volume = await _ipc.GetNumberAsync("volume", ct) ?? 100;
        return new RemotePlaybackSnapshot(_launchInfo.MovieTitle, !paused,
            Math.Max(0, position), Math.Max(0, duration), Math.Clamp(volume, 0, 100), DateTimeOffset.UtcNow);
    }

    private async Task ExecuteRemoteCommandAsync(RemoteCommand command, CancellationToken ct)
    {
        if (!Dispatcher.CheckAccess())
        {
            await Dispatcher.InvokeAsync(() => ExecuteRemoteCommandAsync(command, ct)).Task.Unwrap();
            return;
        }
        if (_ipc is null) throw new InvalidOperationException("Playback is no longer active.");

        switch (command.Action)
        {
            case "togglePause": await _ipc.PauseAsync(ct); break;
            case "pause": await _ipc.SetPropertyAsync("pause", true, ct); break;
            case "play": await _ipc.SetPropertyAsync("pause", false, ct); break;
            case "seek": await _ipc.SeekAsync(command.Value ?? 0, ct); break;
            case "seekTo": await _ipc.SetPropertyAsync("time-pos", command.Value ?? 0, ct); break;
            case "volume": await _ipc.SetPropertyAsync("volume", command.Value ?? 50, ct); break;
            default: throw new InvalidOperationException("Unsupported remote playback command.");
        }
        await RefreshProgressAsync();
    }

    private async void SceneBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (_launchInfo is null) return;
        try
        {
            if (_ipc is not null)
                _position = await _ipc.GetNumberAsync("time-pos") ?? _position;
            var service = new SceneBookmarkService();
            var id = await service.AddAsync(_launchInfo.ProfileId, _launchInfo.MovieFileId,
                _launchInfo.IsEpisode, _position, "Favorite Scene", SceneBookmarkNoteBox.Text);
            SceneBookmarkNoteBox.Clear();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scene bookmark saved.") + $" #{id} · {FormatTime(_position)}";
            await LoadSceneBookmarksAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Scene Bookmark", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task LoadSceneBookmarksAsync()
    {
        if (_launchInfo is null) return;
        var choices = await new SceneBookmarkService().GetForMediaFileAsync(
            _launchInfo.ProfileId, _launchInfo.MovieFileId, _launchInfo.IsEpisode);
        SceneBookmarkListBox.ItemsSource = choices;
        SceneBookmarkListBox.IsEnabled = choices.Count > 0;
        JumpToBookmarkButton.IsEnabled = choices.Count > 0 && _ipc is not null;
        PreviousMarkerButton.IsEnabled = choices.Count > 0 && _ipc is not null;
        NextMarkerButton.IsEnabled = choices.Count > 0 && _ipc is not null;
        if (choices.Count > 0) SceneBookmarkListBox.SelectedIndex = 0;
    }

    private async void PreviousMarker_Click(object sender, RoutedEventArgs e)
    {
        if (SceneBookmarkListBox.Items.Count == 0) return;
        SceneBookmarkListBox.SelectedIndex = Math.Max(0, SceneBookmarkListBox.SelectedIndex - 1);
        await JumpToSelectedMarkerAsync();
    }

    private async void NextMarker_Click(object sender, RoutedEventArgs e)
    {
        if (SceneBookmarkListBox.Items.Count == 0) return;
        SceneBookmarkListBox.SelectedIndex = Math.Min(SceneBookmarkListBox.Items.Count - 1, SceneBookmarkListBox.SelectedIndex + 1);
        await JumpToSelectedMarkerAsync();
    }

    private async void JumpToBookmark_Click(object sender, RoutedEventArgs e) => await JumpToSelectedMarkerAsync();

    private async Task JumpToSelectedMarkerAsync()
    {
        if (_ipc is null || SceneBookmarkListBox.SelectedValue is not double target) return;
        try
        {
            await _ipc.SetPropertyAsync("time-pos", target);
            await RefreshProgressAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void TimelineSlider_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        _isTimelineDragging = true;

    private async void TimelineSlider_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _isTimelineDragging = false;
        if (_ipc is null || _duration <= 0) return;
        try
        {
            await _ipc.SetPropertyAsync("time-pos", Math.Clamp(TimelineSlider.Value, 0, _duration));
            await RefreshProgressAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void TimelineSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isTimelineDragging)
            TimeText.Text = $"{FormatTime(TimelineSlider.Value)} / {FormatTime(_duration)}";
    }

    private async void CinemaRoom_Click(object sender, RoutedEventArgs e) => await ToggleCinemaRoomAsync();

    private async Task ToggleCinemaRoomAsync()
    {
        if (_ipc is null) return;
        if (!_isCinemaRoom)
        {
            _cinemaRoomWasFullscreen = _isFullscreen;
            if (!_isFullscreen) await ToggleFullscreenAsync();
            _isCinemaRoom = true;
            RootLayoutGrid.Margin = new Thickness(0);
            Background = Brushes.Black;
            for (var i = 0; i < RootLayoutGrid.RowDefinitions.Count; i++)
                RootLayoutGrid.RowDefinitions[i].Height = i == 3 ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            Title = $"{_launchInfo?.MovieTitle ?? "Movie"} · {MovieManager.Localization.LocalizationService.Current.TranslateText("Cinema Room")}";
        }
        else
        {
            _isCinemaRoom = false;
            if (_normalRowHeights is not null)
                for (var i = 0; i < Math.Min(_normalRowHeights.Length, RootLayoutGrid.RowDefinitions.Count); i++)
                    RootLayoutGrid.RowDefinitions[i].Height = _normalRowHeights[i];
            RootLayoutGrid.Margin = _normalRootMargin;
            Background = _normalWindowBackground ?? SystemColors.WindowBrush;
            Title = MovieManager.Localization.LocalizationService.Current.TranslateText("Smart Playback");
            if (!_cinemaRoomWasFullscreen && _isFullscreen) await ToggleFullscreenAsync();
            VideoHost.Focus();
        }
    }

    private void Localization_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MovieManager.Localization.LocalizationService.Language) or "Item[]")
            Dispatcher.Invoke(ApplyPlaybackLocalization);
    }

    private void ApplyPlaybackLocalization()
    {
        var localization = MovieManager.Localization.LocalizationService.Current;
        Title = _isCinemaRoom
            ? $"{_launchInfo?.MovieTitle ?? "Movie"} · {localization.TranslateText("Cinema Room")}"
            : localization.TranslateText("Smart Playback");
        CinemaRoomButton.Content = localization.TranslateText(_isCinemaRoom ? "Exit Cinema Room" : "Cinema Room");
        JumpToBookmarkButton.Content = localization.TranslateText("Jump to marker");
        PreviousMarkerButton.Content = localization.TranslateText("Previous marker");
        NextMarkerButton.Content = localization.TranslateText("Next marker");
        SceneBookmarkButton.Content = localization.TranslateText("Bookmark scene");
        TimelineSlider.ToolTip = localization.TranslateText("Seek timeline");
        SceneBookmarkListBox.ToolTip = localization.TranslateText("Saved scene markers");
    }

    private async void Back_Click(object sender, RoutedEventArgs e) => await SeekAsync(-30);
    private async void Forward_Click(object sender, RoutedEventArgs e) => await SeekAsync(30);
    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        _userRequestedStop = true;
        _nextEpisodeTimer.Stop();
        NextEpisodePanel.Visibility = Visibility.Collapsed;
        await StopPlaybackAsync();
    }

    private async Task SeekAsync(double seconds)
    {
        try
        {
            if (_ipc is null) return;
            await _ipc.SeekAsync(seconds);
            await RefreshProgressAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void AudioDelayMinus_Click(object sender, RoutedEventArgs e) => await AdjustDelayAsync("audio-delay", -0.1);
    private async void AudioDelayPlus_Click(object sender, RoutedEventArgs e) => await AdjustDelayAsync("audio-delay", 0.1);
    private async void SubtitleDelayMinus_Click(object sender, RoutedEventArgs e) => await AdjustDelayAsync("sub-delay", -0.5);
    private async void SubtitleDelayPlus_Click(object sender, RoutedEventArgs e) => await AdjustDelayAsync("sub-delay", 0.5);

    private async Task AdjustDelayAsync(string property, double delta)
    {
        if (_ipc is null) return;
        try
        {
            var current = property == "audio-delay" ? _audioDelay : _subtitleDelay;
            current += delta;
            if (property == "audio-delay") _audioDelay = current;
            else _subtitleDelay = current;
            await _ipc.SetPropertyAsync(property, current);
            if (property == "sub-delay") await SaveLanguagePreferencesAsync();
            StatusText.Text = $"{property}: {current:+0.0;-0.0;0.0}s";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void Fullscreen_Click(object sender, RoutedEventArgs e) => await ToggleFullscreenAsync();

    private void SceneImageSearch_Click(object sender, RoutedEventArgs e)
    {
        if (_launchInfo is null) return;
        var window = new SceneImageSearchWindow(_launchInfo.FilePath) { Owner = this };
        window.ShowDialog();
    }

    private void PictureInPicture_Click(object sender, RoutedEventArgs e)
    {
        if (_ipc is null || VideoHost.VideoHandle == IntPtr.Zero) return;
        if (_pictureInPictureWindow is { IsVisible: true })
        {
            _pictureInPictureWindow.Activate();
            return;
        }

        try
        {
            _pictureInPictureWindow = new PictureInPictureWindow(VideoHost.VideoHandle, TogglePauseFromControllerAsync)
            {
                Owner = this,
                Topmost = true
            };
            _pictureInPictureWindow.Closed += (_, _) => _pictureInPictureWindow = null;
            _pictureInPictureWindow.Show();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(
                ex.Message, "Picture in Picture", MessageBoxButton.OK, MessageBoxImage.Warning);
            _pictureInPictureWindow = null;
        }
    }

    private Task ToggleFullscreenAsync()
    {
        if (_ipc is null) return Task.CompletedTask;
        _isFullscreen = !_isFullscreen;
        if (_isFullscreen)
        {
            _previousWindowStyle = WindowStyle;
            _previousResizeMode = ResizeMode;
            _previousWindowState = WindowState;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStyle = _previousWindowStyle;
            ResizeMode = _previousResizeMode;
            WindowState = _previousWindowState;
        }
        FullscreenButton.Content = _isFullscreen ? "Windowed / پنجره‌ای" : "Fullscreen / تمام‌صفحه";
        return Task.CompletedTask;
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_ipc is null) return;
        if (Keyboard.FocusedElement is TextBoxBase or ComboBox) return;
        switch (e.Key)
        {
            case Key.Space: await _ipc.PauseAsync(); e.Handled = true; break;
            case Key.Left: await SeekAsync(-10); e.Handled = true; break;
            case Key.Right: await SeekAsync(10); e.Handled = true; break;
            case Key.F: await ToggleFullscreenAsync(); e.Handled = true; break;
            case Key.C: await ToggleCinemaRoomAsync(); e.Handled = true; break;
            case Key.Escape when _isCinemaRoom:
                await ToggleCinemaRoomAsync();
                e.Handled = true;
                break;
            case Key.Escape when _isFullscreen:
                await ToggleFullscreenAsync();
                e.Handled = true;
                break;
        }
    }

    private async void Timer_Tick(object? sender, EventArgs e) => await RefreshProgressAsync();

    private async Task RefreshProgressAsync()
    {
        if (_ipc is null || _launchInfo is null) return;
        try
        {
            var position = await _ipc.GetNumberAsync("time-pos");
            var duration = await _ipc.GetNumberAsync("duration");
            if (position.HasValue) _position = Math.Max(0, position.Value);
            if (duration.HasValue) _duration = Math.Max(0, duration.Value);

            TimelineSlider.Maximum = Math.Max(1, _duration);
            if (!_isTimelineDragging) TimelineSlider.Value = Math.Clamp(_position, 0, Math.Max(1, _duration));
            TimeText.Text = $"{FormatTime(_position)} / {FormatTime(_duration)}";
            UpdateSkipButtons();
            await _service.SaveProgressAsync(new PlaybackProgress(
                _launchInfo.ProfileId, _launchInfo.IsEpisode ? 0 : _launchInfo.MovieId,
                _launchInfo.MovieFileId, _position, _duration, DateTime.UtcNow,
                _launchInfo.EpisodeId));
        }
        catch (InvalidOperationException ex) when (
            ex.Message.Contains("property unavailable", StringComparison.OrdinalIgnoreCase))
        {
            // MPV may briefly report time-pos/duration as unavailable while opening
            // a file. Keep playback alive; the next timer tick will retry.
        }
        catch (Exception ex) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Playback connection interrupted: ") + ex.Message; }
    }

    private void UpdateSkipButtons()
    {
        if (_launchInfo?.IsEpisode != true) return;
        SkipIntroButton.Visibility = IsInsideMarker(_position,
            _launchInfo.IntroStartSeconds, _launchInfo.IntroEndSeconds)
            ? Visibility.Visible : Visibility.Collapsed;
        SkipRecapButton.Visibility = IsInsideMarker(_position,
            _launchInfo.RecapStartSeconds, _launchInfo.RecapEndSeconds)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool IsInsideMarker(double position, double? start, double? end) =>
        start.HasValue && end.HasValue && end.Value > start.Value &&
        position >= Math.Max(0, start.Value - 3) && position < end.Value;

    private async Task SetMarkerAsync(string marker)
    {
        var currentInfo = _launchInfo;
        if (currentInfo?.EpisodeId is not { } episodeId || _ipc is null) return;
        try
        {
            await _service.SetEpisodeMarkerAsync(episodeId, marker, _position);
            _launchInfo = marker switch
            {
                "IntroStart" => currentInfo with { IntroStartSeconds = _position },
                "IntroEnd" => currentInfo with { IntroEndSeconds = _position },
                "RecapStart" => currentInfo with { RecapStartSeconds = _position },
                "RecapEnd" => currentInfo with { RecapEndSeconds = _position },
                _ => currentInfo
            };
            UpdateSkipButtons();
            StatusText.Text = $"{marker} saved at {FormatTime(_position)}.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Episode markers", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void MarkIntroStart_Click(object sender, RoutedEventArgs e) => await SetMarkerAsync("IntroStart");
    private async void MarkIntroEnd_Click(object sender, RoutedEventArgs e) => await SetMarkerAsync("IntroEnd");
    private async void MarkRecapStart_Click(object sender, RoutedEventArgs e) => await SetMarkerAsync("RecapStart");
    private async void MarkRecapEnd_Click(object sender, RoutedEventArgs e) => await SetMarkerAsync("RecapEnd");

    private async void SkipIntro_Click(object sender, RoutedEventArgs e)
    {
        if (_launchInfo?.IntroEndSeconds is { } end) await SeekToMarkerEndAsync(end);
    }

    private async void SkipRecap_Click(object sender, RoutedEventArgs e)
    {
        if (_launchInfo?.RecapEndSeconds is { } end) await SeekToMarkerEndAsync(end);
    }

    private async Task SeekToMarkerEndAsync(double endSeconds)
    {
        if (_ipc is null) return;
        try
        {
            await _ipc.SeekAsync(Math.Max(0, endSeconds - _position));
            _position = endSeconds;
            UpdateSkipButtons();
            await RefreshProgressAsync();
        }
        catch (Exception ex) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Skip failed: ") + ex.Message; }
    }

    private async void PlaySelectedEpisode_Click(object sender, RoutedEventArgs e)
    {
        if (EpisodeListBox.SelectedValue is not int episodeId ||
            _launchInfo?.EpisodeId == episodeId) return;
        var choice = _seriesEpisodes.FirstOrDefault(x => x.EpisodeId == episodeId);
        if (choice is null || !choice.HasMedia)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("The selected episode has no registered media file.");
            return;
        }
        try
        {
            var nextWindow = new PlaybackWindow(episodeId, true, true, MpvPathBox.Text)
            {
                Owner = Owner
            };
            nextWindow.Show();
            _userRequestedStop = true;
            _nextEpisodeTimer.Stop();
            _pictureInPictureWindow?.Close();
            _pictureInPictureWindow = null;
            await StopPlaybackAsync();
            Close();
        }
        catch (Exception ex) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not switch episode: ") + ex.Message; }
    }

    private async Task HandleMpvExitedAsync()
    {
        if (_stopping) return;
        if (_duration > 0 && _position >= _duration - 30)
            _position = _duration;

        var completed = _duration > 0 && _position / _duration >= 0.90;
        await StopPlaybackAsync();
        if (_launchInfo?.IsEpisode == true && completed && !_userRequestedStop &&
            _launchInfo.NextEpisodeId.HasValue)
            BeginNextEpisodeCountdown();
    }

    private void BeginNextEpisodeCountdown()
    {
        _nextCountdown = int.TryParse(NextCountdownBox.Text, out var configured)
            ? Math.Clamp(configured, 3, 60) : 15;
        NextCountdownBox.Text = _nextCountdown.ToString(CultureInfo.InvariantCulture);
        NextEpisodeText.Text = $"Next episode starts in {_nextCountdown} seconds.";
        NextEpisodePanel.Visibility = Visibility.Visible;
        _nextEpisodeTimer.Start();
    }

    private async void NextEpisodeTimer_Tick(object? sender, EventArgs e)
    {
        _nextCountdown--;
        if (_nextCountdown > 0)
        {
            NextEpisodeText.Text = $"Next episode starts in {_nextCountdown} seconds.";
            return;
        }
        _nextEpisodeTimer.Stop();
        await LaunchNextEpisodeAsync();
    }

    private async void PlayNextEpisode_Click(object sender, RoutedEventArgs e)
    {
        _nextEpisodeTimer.Stop();
        await LaunchNextEpisodeAsync();
    }

    private void CancelNextEpisode_Click(object sender, RoutedEventArgs e)
    {
        _nextEpisodeTimer.Stop();
        NextEpisodePanel.Visibility = Visibility.Collapsed;
        StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Automatic next episode cancelled.");
    }

    private async Task NavigatePreviousEpisodeAsync()
    {
        if (_launchInfo?.EpisodeId is not int currentId) return;
        var ordered = _seriesEpisodes.Where(x => x.HasMedia)
            .OrderBy(x => x.SeasonNumber).ThenBy(x => x.EpisodeNumber).ToList();
        var index = ordered.FindIndex(x => x.EpisodeId == currentId);
        if (index > 0) await NavigateToEpisodeAsync(ordered[index - 1].EpisodeId);
    }

    private async Task NavigateNextEpisodeFromControllerAsync()
    {
        if (_launchInfo?.NextEpisodeId is int nextId)
            await NavigateToEpisodeAsync(nextId);
    }

    private async Task NavigateToEpisodeAsync(int episodeId)
    {
        try
        {
            var nextWindow = new PlaybackWindow(episodeId, true, true, MpvPathBox.Text) { Owner = Owner };
            nextWindow.Show();
            _userRequestedStop = true;
            _nextEpisodeTimer.Stop();
            _pictureInPictureWindow?.Close();
            _pictureInPictureWindow = null;
            await StopPlaybackAsync();
            Close();
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not change episode: ") + ex.Message;
        }
    }

    private async Task LaunchNextEpisodeAsync()
    {
        if (_launchInfo?.NextEpisodeId is not { } nextId) return;
        await NavigateToEpisodeAsync(nextId);
    }

    private async Task StopPlaybackAsync()
    {
        if (_stopping) return;
        RemoteControlButton.IsEnabled = false;
        PictureInPictureButton.IsEnabled = false;
        SceneImageSearchButton.IsEnabled = false;
        _pictureInPictureWindow?.Close();
        _pictureInPictureWindow = null;
        SceneBookmarkButton.IsEnabled = false;
        _stopping = true;
        _ignoreProcessExit = true;
        _timer.Stop();
        if (_isCinemaRoom) await ToggleCinemaRoomAsync();
        CinemaRoomButton.IsEnabled = false;
        TimelineSlider.IsEnabled = false;
        JumpToBookmarkButton.IsEnabled = false;
        PreviousMarkerButton.IsEnabled = false;
        NextMarkerButton.IsEnabled = false;
        SkipIntroButton.Visibility = Visibility.Collapsed;
        SkipRecapButton.Visibility = Visibility.Collapsed;
        try
        {
            if (_ipc is not null)
            {
                try { await RefreshProgressAsync(); } catch { }
                try { await _ipc.QuitAsync(); } catch { }
                await _ipc.DisposeAsync();
                _ipc = null;
            }
        }
        finally
        {
            if (_mpvProcess is not null)
            {
                try
                {
                    if (!_mpvProcess.HasExited && !_mpvProcess.WaitForExit(1500))
                        _mpvProcess.Kill(true);
                }
                catch { }
                _mpvProcess.Dispose();
                _mpvProcess = null;
            }

            if (!_completionHandled && _launchInfo is not null &&
                _duration > 0 && _position / _duration >= 0.90)
            {
                try
                {
                    await _service.RecordCompletedWatchAsync(new PlaybackProgress(
                        _launchInfo.ProfileId, _launchInfo.IsEpisode ? 0 : _launchInfo.MovieId,
                        _launchInfo.MovieFileId, _position, _duration, DateTime.UtcNow,
                        _launchInfo.EpisodeId));
                    _completionHandled = true;
                    StatusText.Text = _launchInfo.IsEpisode
                        ? "Episode completed. Watched status updated."
                        : "Movie completed. Watch history updated.";
                }
                catch (Exception ex) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not update watch status: ") + ex.Message; }
            }
            else if (IsLoaded) StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Playback stopped. Position saved.");

            if (_historySessionId is Guid historyId && _launchInfo is not null)
            {
                try
                {
                    await _historyService.FinishAsync(_launchInfo.ProfileId, historyId,
                        _position, _duration, _completionHandled);
                }
                catch { }
                _historySessionId = null;
            }

            PlayButton.IsEnabled = _launchInfo is not null;
            SetPlaybackControlsEnabled(false);
            MpvPathBox.IsEnabled = true;
            FullscreenButton.IsEnabled = false;
            PictureInPictureButton.IsEnabled = false;
            CinemaRoomButton.IsEnabled = false;
            TimelineSlider.IsEnabled = false;
            JumpToBookmarkButton.IsEnabled = false;
            PreviousMarkerButton.IsEnabled = false;
            NextMarkerButton.IsEnabled = false;
            SceneImageSearchButton.IsEnabled = false;
            if (_isFullscreen)
            {
                _isFullscreen = false;
                WindowState = WindowState.Normal;
                WindowStyle = _previousWindowStyle;
                ResizeMode = _previousResizeMode;
                WindowState = _previousWindowState;
                FullscreenButton.Content = MovieManager.Localization.LocalizationService.Current.TranslateText("Fullscreen / تمام‌صفحه");
            }
            _stopping = false;
            if (CloseOnCompletion && IsVisible)
                Dispatcher.BeginInvoke(new Action(Close));
        }
    }

    private static object TrackIdValue(string id) =>
        int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric)
            ? numeric : id;

    private static string ReadString(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value)) return "";
        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString();
    }

    private static bool ReadBoolean(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) &&
        value.ValueKind is JsonValueKind.True;

    private static string FormatTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
        var time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1
            ? time.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
            : time.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
    }

    private sealed record TrackChoice(string Id, string Label, bool IsSelected, string Language);
}
