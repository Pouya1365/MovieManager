namespace MovieManager.Core.Entities;

// Each television series uses the shared movie genre/language/country/rating/status vocabularies.
public sealed class SeriesGenreLink
{
    public int TvSeriesId { get; set; }
    public TvSeries? TvSeries { get; set; }
    public int MovieGenreId { get; set; }
    public MovieGenre? Genre { get; set; }
}
public sealed class SeriesCountryLink
{
    public int TvSeriesId { get; set; }
    public TvSeries? TvSeries { get; set; }
    public string CountryCode { get; set; } = "";
    public ProductionCountry? Country { get; set; }
}
public sealed class SeriesLanguageLink
{
    public int TvSeriesId { get; set; }
    public TvSeries? TvSeries { get; set; }
    public string LanguageCode { get; set; } = "";
    public SpokenLanguage? Language { get; set; }
    public bool IsOriginal { get; set; }
}
public sealed class SeriesAgeRatingLink
{
    public int TvSeriesId { get; set; }
    public TvSeries? TvSeries { get; set; }
    public int MovieAgeRatingDefinitionId { get; set; }
    public MovieAgeRatingDefinition? Rating { get; set; }
}
public sealed class SeriesWatchStatusLink
{
    public int TvSeriesId { get; set; }
    public TvSeries? TvSeries { get; set; }
    public int MovieWatchStatusDefinitionId { get; set; }
    public MovieWatchStatusDefinition? Status { get; set; }
}
