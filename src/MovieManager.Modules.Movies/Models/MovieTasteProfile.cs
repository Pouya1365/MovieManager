namespace MovieManager.Modules.Movies.Models;

public sealed class MovieTasteProfile
{
    public int RatedMovieCount { get; init; }
    public int FavoriteMovieCount { get; init; }
    public IReadOnlyList<string> TopGenres { get; init; } = [];
    public IReadOnlyList<string> FavoritePeople { get; init; } = [];
    public IReadOnlyList<string> AvoidedGenres { get; init; } = [];
}
