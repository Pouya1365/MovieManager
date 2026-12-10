using System.Windows;
using System.Windows.Controls;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.Views;
using MovieManager.Modules.Profiles.Services;

namespace MovieManager.Desktop.Views;

public partial class GlobalPlaybackQueueWindow : Window
{
    private readonly GlobalPlaybackQueueService _service = new();
    private readonly PlaybackSessionHistoryService _historyService = new();
    private readonly int _profileId;
    private GlobalPlaybackQueueState _state = new();
    private bool _running;
    private int _pendingMove;

    public GlobalPlaybackQueueWindow()
    {
        InitializeComponent();
        _profileId = ActiveProfileContext.Current?.Id ?? 0;
        ProfileText.Text = ActiveProfileContext.Current?.DisplayName ?? T("No active profile");
        Loaded += async (_, _) => await LoadAsync();
        Activated += async (_, _) =>
        {
            if (!_running && _profileId > 0) await LoadAsync();
        };
        GlobalPlaybackQueueService.QueueChanged += QueueChanged;
        PlaybackSessionHistoryService.HistoryChanged += HistoryChanged;
        Closed += (_, _) =>
        {
            GlobalPlaybackQueueService.QueueChanged -= QueueChanged;
            PlaybackSessionHistoryService.HistoryChanged -= HistoryChanged;
        };
    }

    private static string T(string value) =>
        MovieManager.Localization.LocalizationService.Current.TranslateText(value);

    private void HistoryChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => _ = LoadHistoryAsync()));
            return;
        }
        _ = LoadHistoryAsync();
    }

    private void QueueChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => _ = LoadAsync()));
            return;
        }
        if (!_running) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_profileId <= 0)
        {
            StatusText.Text = T("Select an active profile first.");
            return;
        }
        _state = await _service.LoadAsync(_profileId);
        RefreshGrid();
        await LoadHistoryAsync();
        StatusText.Text = _state.ResumeOnLaunch && _state.Items.Count > 0
            ? string.Format(T("Saved queue ready to resume from item {0} of {1}"),
                Math.Min(_state.CurrentIndex + 1, _state.Items.Count), _state.Items.Count)
            : string.Format(T("{0} items in your queue"), _state.Items.Count);
    }

    private void RefreshGrid()
    {
        QueueGrid.ItemsSource = null;
        QueueGrid.ItemsSource = _state.Items.Select((item, index) => new QueueRow
        {
            Id = item.Id,
            Position = index == _state.CurrentIndex ? $"{index + 1}  ▶" : (index + 1).ToString(),
            TypeLabel = item.IsEpisode ? T("Episode") : T("Movie"),
            Title = item.Title,
            AddedLabel = item.AddedUtc.ToLocalTime().ToString("g")
        }).ToList();
    }

    private async Task LoadHistoryAsync()
    {
        var history = await _historyService.LoadRecentAsync(_profileId, 150);
        HistoryGrid.ItemsSource = history.Select(x => new HistoryRow
        {
            Title = x.Title,
            TypeLabel = x.IsEpisode ? T("Episode") : T("Movie"),
            StartedLabel = x.StartedUtc.ToLocalTime().ToString("g"),
            DurationLabel = TimeSpan.FromSeconds(Math.Max(0, x.DurationSeconds)).ToString(@"hh\:mm\:ss"),
            PositionLabel = TimeSpan.FromSeconds(Math.Max(0, x.LastPositionSeconds)).ToString(@"hh\:mm\:ss"),
            StatusLabel = T(x.Status)
        }).ToList();
    }

    private QueueRow? Selected => QueueGrid.SelectedItem as QueueRow;

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_profileId <= 0) return;
        if (!int.TryParse(ItemIdBox.Text, out var itemId) || itemId <= 0)
        {
            StatusText.Text = T("Enter a valid numeric ID.");
            return;
        }
        var isEpisode = ItemTypeBox.SelectedIndex == 1;
        var title = string.IsNullOrWhiteSpace(TitleBox.Text)
            ? (isEpisode ? $"Episode #{itemId}" : $"Movie #{itemId}") : TitleBox.Text.Trim();
        await _service.AddAsync(_state, itemId, isEpisode, title);
        ItemIdBox.Clear();
        TitleBox.Clear();
        RefreshGrid();
        StatusText.Text = T("Added to global queue.");
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        await _service.RemoveAsync(_state, row.Id);
        RefreshGrid();
    }

    private async void MoveUp_Click(object sender, RoutedEventArgs e) => await MoveSelectedAsync(-1);
    private async void MoveDown_Click(object sender, RoutedEventArgs e) => await MoveSelectedAsync(1);

    private async Task MoveSelectedAsync(int direction)
    {
        if (Selected is not { } row) return;
        await _service.MoveAsync(_state, row.Id, direction);
        RefreshGrid();
        QueueGrid.SelectedItem = QueueGrid.Items.Cast<QueueRow>().FirstOrDefault(x => x.Id == row.Id);
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_running) { StatusText.Text = T("Stop queue playback before clearing it."); return; }
        if (MovieManager.Localization.LocalizedMessageBox.Show("Clear the global playback queue?", "Global Cinema Queue",
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await _service.ClearAsync(_state);
        RefreshGrid();
        StatusText.Text = T("Queue cleared.");
    }

    private async void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_running || _state.Items.Count == 0) return;
        _running = true;
        _pendingMove = 0;
        try
        {
            _state.ResumeOnLaunch = true;
            await _service.SaveAsync(_state);
            while (_state.CurrentIndex < _state.Items.Count)
            {
                var entry = _state.Items[_state.CurrentIndex];
                StatusText.Text = string.Format(T("Playing {0} of {1}: {2}"),
                    _state.CurrentIndex + 1, _state.Items.Count, entry.Title);
                await _service.SaveAsync(_state);

                var player = new PlaybackWindow(entry.ItemId, entry.IsEpisode, true)
                {
                    Owner = this,
                    CloseOnCompletion = true
                };
                player.Show();
                await player.PlaybackSessionEnded;

                if (_pendingMove != 0)
                {
                    var direction = _pendingMove;
                    _pendingMove = 0;
                    var nextIndex = _state.CurrentIndex + direction;
                    if (nextIndex < 0 || nextIndex >= _state.Items.Count)
                    {
                        if (nextIndex >= _state.Items.Count)
                        {
                            _state.CurrentIndex = 0;
                            _state.ResumeOnLaunch = false;
                            await _service.SaveAsync(_state);
                        }
                        StatusText.Text = T("Reached the end of the queue.");
                        break;
                    }
                    _state.CurrentIndex = nextIndex;
                    await _service.SaveAsync(_state);
                    continue;
                }

                if (!player.WasCompleted)
                {
                    StatusText.Text = T("Queue paused. Resume to continue from this item.");
                    await _service.SaveAsync(_state);
                    return;
                }

                _state.CurrentIndex++;
                if (_state.CurrentIndex >= _state.Items.Count)
                {
                    _state.ResumeOnLaunch = false;
                    _state.CurrentIndex = 0;
                    await _service.SaveAsync(_state);
                    StatusText.Text = T("Queue completed.");
                    break;
                }
                await _service.SaveAsync(_state);
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = T("Queue playback failed: ") + ex.Message;
        }
        finally
        {
            _running = false;
            RefreshGrid();
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) =>
        PlaybackSessionHub.CloseActive();

    private void Previous_Click(object sender, RoutedEventArgs e) => RequestMove(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => RequestMove(1);

    private void RequestMove(int direction)
    {
        if (!_running || !PlaybackSessionHub.HasActiveSession) return;
        _pendingMove = direction;
        PlaybackSessionHub.CloseActive();
    }

    private sealed class HistoryRow
    {
        public string Title { get; init; } = "";
        public string TypeLabel { get; init; } = "";
        public string StartedLabel { get; init; } = "";
        public string DurationLabel { get; init; } = "";
        public string PositionLabel { get; init; } = "";
        public string StatusLabel { get; init; } = "";
    }

    private sealed class QueueRow
    {
        public Guid Id { get; init; }
        public string Position { get; init; } = "";
        public string TypeLabel { get; init; } = "";
        public string Title { get; init; } = "";
        public string AddedLabel { get; init; } = "";
    }
}
