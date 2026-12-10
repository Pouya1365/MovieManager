namespace MovieManager.Modules.Statistics.Models;

public sealed record YearlyCinemaRecap(
    int Year,
    int WatchSessions,
    int UniqueMovies,
    double WatchHours,
    string TopGenre,
    string TopActor,
    string TopDirector,
    string HighestRatedMovie,
    double HighestPersonalRating,
    string BusiestMonth);
