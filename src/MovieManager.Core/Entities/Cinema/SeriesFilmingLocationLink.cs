namespace MovieManager.Core.Entities;
public sealed class SeriesFilmingLocationLink
{
    public int TvSeriesId { get; set; }
    public TvSeries? TvSeries { get; set; }
    public int FilmingLocationId { get; set; }
    public FilmingLocation? Location { get; set; }
    public string? SceneDescription { get; set; }
}
