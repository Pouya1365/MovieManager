namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Exposes the active player through a thread-safe application-wide transport surface.
/// Delegates are owned by PlaybackWindow; the hub never owns player resources.
/// </summary>
public static class PlaybackSessionHub
{
    private static readonly object Sync = new();
    private static Func<Task>? _togglePause;
    private static Action? _close;
    private static Func<Task>? _previous;
    private static Func<Task>? _next;
    private static string _title = "";
    private static bool _isEpisode;

    public static event EventHandler? SessionChanged;
    public static bool HasActiveSession { get { lock (Sync) return _togglePause is not null; } }
    public static string ActiveTitle { get { lock (Sync) return _title; } }
    public static bool CanGoPrevious { get { lock (Sync) return _previous is not null; } }
    public static bool CanGoNext { get { lock (Sync) return _next is not null; } }
    public static bool IsEpisode { get { lock (Sync) return _isEpisode; } }

    public static void Register(string title, Func<Task> togglePause, Action close,
        Func<Task>? previous = null, Func<Task>? next = null, bool isEpisode = false)
    {
        ArgumentNullException.ThrowIfNull(togglePause);
        ArgumentNullException.ThrowIfNull(close);
        lock (Sync)
        {
            _title = string.IsNullOrWhiteSpace(title) ? "Movie Manager playback" : title;
            _togglePause = togglePause;
            _close = close;
            _previous = previous;
            _next = next;
            _isEpisode = isEpisode;
        }
        SessionChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void Unregister(Func<Task> togglePause)
    {
        ArgumentNullException.ThrowIfNull(togglePause);
        var changed = false;
        lock (Sync)
        {
            if (_togglePause == togglePause)
            {
                _togglePause = null;
                _close = null;
                _previous = null;
                _next = null;
                _title = "";
                _isEpisode = false;
                changed = true;
            }
        }
        if (changed) SessionChanged?.Invoke(null, EventArgs.Empty);
    }

    public static Task TogglePauseAsync()
    {
        Func<Task>? action;
        lock (Sync) action = _togglePause;
        return action?.Invoke() ?? Task.CompletedTask;
    }

    public static Task PreviousAsync()
    {
        Func<Task>? action;
        lock (Sync) action = _previous;
        return action?.Invoke() ?? Task.CompletedTask;
    }

    public static Task NextAsync()
    {
        Func<Task>? action;
        lock (Sync) action = _next;
        return action?.Invoke() ?? Task.CompletedTask;
    }

    public static void CloseActive()
    {
        Action? action;
        lock (Sync) action = _close;
        action?.Invoke();
    }
}
