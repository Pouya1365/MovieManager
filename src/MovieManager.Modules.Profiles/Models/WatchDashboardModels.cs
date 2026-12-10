namespace MovieManager.Modules.Profiles.Models;

public sealed record WatchDashboardRow(
    string CatalogType,
    int CatalogItemId,
    string Title,
    string Detail,
    bool IsWatched,
    double PositionSeconds,
    double DurationSeconds,
    DateTime LastPlayedUtc,
    DateTime? WatchedAtUtc)
{
    public string ProgressText => DurationSeconds > 0
        ? $"{Math.Clamp(PositionSeconds / DurationSeconds * 100, 0, 100):0}%"
        : IsWatched ? "Watched" : "—";
    public string StatusText => IsWatched ? "Watched" :
        PositionSeconds > 30 ? "In progress" : "Not started";
}

public sealed record SeriesProgressRow(
    int SeriesId, string Title, int WatchedEpisodes, int TotalEpisodes)
{
    public string ProgressText => TotalEpisodes > 0
        ? $"{WatchedEpisodes} / {TotalEpisodes} ({WatchedEpisodes * 100d / TotalEpisodes:0}%)"
        : "No episodes";
}

public sealed record WatchDashboardSummary(
    int MoviesWatched,
    int EpisodesWatched,
    int InProgress,
    int SeriesInProgress,
    int HistoryEntries,
    double TotalWatchHours);
