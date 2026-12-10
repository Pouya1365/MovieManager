namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class MovieGenreLink
{
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public int MovieGenreId { get; set; }
    public MovieGenre? Genre { get; set; }
}
