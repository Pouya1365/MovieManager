namespace MovieManager.Modules.Statistics.Models;

public sealed class StatisticsProfileOption
{
    public int? Id { get; init; }
    public string DisplayName { get; init; } = "";

    // The WPF theme can render the selected ComboBox item through ToString().
    // Always show the readable profile name, never the CLR type name.
    public override string ToString() => DisplayName;
}

public sealed class StatisticsSnapshot
{
    public int TotalMovies { get; init; }
    public int WatchedMovies { get; init; }
    public int UnwatchedMovies { get; init; }
    public int TotalSeries { get; init; }
    public int WatchedEpisodes { get; init; }
    public int TotalEpisodes { get; init; }
    public int TotalWatchHours { get; init; }
    public int WatchSessions { get; init; }
    public int CurrentStreakDays { get; init; }
    public int LongestStreakDays { get; init; }
    public double AveragePersonalRating { get; init; }
    public double AverageImdb { get; init; }
    public double AverageTmdb { get; init; }
    public double AverageRottenTomatoes { get; init; }
    public int AwardWins { get; init; }
    public int AwardNominations { get; init; }
    public int OscarWinningMoviesWatched { get; init; }
    public int Files720p { get; init; }
    public int Files1080p { get; init; }
    public int Files4k { get; init; }
    public int PersianAudioTracks { get; init; }
    public int EnglishAudioTracks { get; init; }
    public int DubbedAudioTracks { get; init; }
    public int PersianSubtitles { get; init; }
    public int EnglishSubtitles { get; init; }
    public IReadOnlyList<StatisticBar> Genres { get; init; } = [];
    public IReadOnlyList<StatisticBar> ReleaseYears { get; init; } = [];
    public IReadOnlyList<StatisticBar> FavoriteDecades { get; init; } = [];
    public IReadOnlyList<StatisticBar> MonthlyActivity { get; init; } = [];
    public IReadOnlyList<StatisticBar> AnnualActivity { get; init; } = [];
    public IReadOnlyList<StatisticBar> TopPeople { get; init; } = [];
    public IReadOnlyList<StatisticBar> TopActors { get; init; } = [];
    public IReadOnlyList<StatisticBar> TopDirectors { get; init; } = [];
    public IReadOnlyList<StatisticBar> TopRatedMovies { get; init; } = [];
    public DateTime GeneratedUtc { get; init; } = DateTime.UtcNow;
}

public sealed class StatisticBar
{
    public string Label { get; init; } = "";
    public double Value { get; init; }
    public string DisplayValue => Value.ToString("0.##");
    public double Width { get; init; }
}
