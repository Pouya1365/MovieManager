namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class MovieFilmingLocationLink
{
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public int FilmingLocationId { get; set; }
    public FilmingLocation? Location { get; set; }
    public string? SceneDescription { get; set; }
}
