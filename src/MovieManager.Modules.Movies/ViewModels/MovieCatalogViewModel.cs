using System.Collections.ObjectModel;
using MovieManager.Core.Entities;
using MovieManager.Modules.Movies.Services;

namespace MovieManager.Modules.Movies.ViewModels;

public sealed class MovieCatalogViewModel
{
    public ObservableCollection<MovieRow> Movies { get; } = new();

    public void SetMovies(IEnumerable<Movie> movies, string language,
        IReadOnlyDictionary<int, string>? profileStatuses = null,
        IReadOnlyDictionary<int, string>? preferredPosters = null,
        IReadOnlyDictionary<int, int>? top250Ranks = null)
    {
        Movies.Clear();
        foreach (var movie in movies)
            Movies.Add(new MovieRow
            {
                Id = movie.Id,
                Title = language == "fa" && !string.IsNullOrWhiteSpace(movie.TitleLocalized)
                    ? movie.TitleLocalized! : movie.TitleOriginal,
                OriginalTitle = movie.TitleOriginal,
                Year = movie.ReleaseYear,
                Added = movie.CreatedUtc,
                Country = movie.CountryLinks.Select(x=>x.CountryCode).OrderBy(x=>x).FirstOrDefault() ?? "—",
                ImdbRating = movie.ImdbRating,
                Runtime = movie.RuntimeMinutes,
                BackdropPath = movie.BackdropPath,
                Overview = language == "fa" && !string.IsNullOrWhiteSpace(movie.OverviewLocalized) ? movie.OverviewLocalized : movie.OverviewOriginal,
                Genre = movie.GenreLinks.Select(x => language == "fa" ? x.Genre?.NamePersian ?? x.Genre?.NameEnglish : x.Genre?.NameEnglish).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "—",
                Status = MovieMetadataLabels.WatchStatus(profileStatuses is not null &&
                    profileStatuses.TryGetValue(movie.Id, out var profileStatus)
                        ? profileStatus : profileStatuses is not null ? "PlanToWatch" : movie.WatchStatus),
                Rating = movie.PersonalRating,
                PosterPath = preferredPosters is not null && preferredPosters.TryGetValue(movie.Id, out var preferred)
                    ? preferred : movie.PosterPath,
                ImdbTop250Rank = top250Ranks is not null && top250Ranks.TryGetValue(movie.Id, out var rank)
                    && rank is >= 1 and <= 250 ? rank : null
            });
    }
}

public sealed class MovieRow
{
    public int Id { get; init; }
    public string Title { get; init; } = "";
    public string OriginalTitle { get; init; } = "";
    public int? Year { get; init; }
    public DateTime Added { get; init; }
    public string AddedMonth => Added.ToString("yyyy-MM");
    public string Country { get; init; } = "—";
    public string Initial => string.IsNullOrWhiteSpace(Title) ? "—" : Title.Trim()[0].ToString().ToUpperInvariant();
    public string Decade => Year is int y ? $"{y/10*10}s" : "—";
    public double? ImdbRating { get; init; }
    public string RatingBand => ImdbRating is double n ? $"{(int)n}–{(int)n+1}" : "—";
    public int? Runtime { get; init; }
    public string RuntimeBand => Runtime is int m ? $"{m/30*30}–{m/30*30+29} min" : "—";
    public string? BackdropPath { get; init; }
    public string? WidePath => string.IsNullOrWhiteSpace(BackdropPath) ? PosterPath : BackdropPath;
    public string? Overview { get; init; }
    public string Genre { get; init; } = "—";
    public bool Featured => Id % 3 == 0;
    public string Status { get; init; } = "";
    public double? Rating { get; init; }
    public string? PosterPath { get; init; }
    public int? ImdbTop250Rank { get; init; }
    public bool HasImdbTop250Rank => ImdbTop250Rank is >= 1 and <= 250;
    public string Top250BadgeText => HasImdbTop250Rank ? $"IMDb TOP 250 · #{ImdbTop250Rank}" : "";
    public string Top250CompactBadgeText => HasImdbTop250Rank ? $"#{ImdbTop250Rank}" : "";
}
