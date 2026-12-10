using System.IO;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
namespace MovieManager.Core.Entities;

public sealed class TvSeries : CatalogItem
{
    public int? TmdbId { get; set; }
    public string? ImdbId { get; set; }
    public int? TvmazeId { get; set; }
    public string? TvmazeUrl { get; set; }
    public string? TvmazeNetworkName { get; set; }
    public string? TvmazeWebChannelName { get; set; }
    public string? TvmazeCountryCode { get; set; }
    public string? TvmazeTimeZone { get; set; }
    public DateTime? TvmazeScheduleUpdatedUtc { get; set; }
    private string? _watchStatusEdit;
    [NotMapped] public bool WatchStatusTouched { get; private set; }
    [NotMapped] public string WatchStatus
    {
        get => _watchStatusEdit ?? WatchStatusLink?.Status?.Code ?? "PlanToWatch";
        set { _watchStatusEdit = value; WatchStatusTouched = true; }
    }
    public void ClearWatchStatusEdit() { WatchStatusTouched = false; }
    public ICollection<SeriesGenreLink> GenreLinks { get; set; } = new List<SeriesGenreLink>();
    public ICollection<SeriesCountryLink> CountryLinks { get; set; } = new List<SeriesCountryLink>();
    public ICollection<SeriesLanguageLink> LanguageLinks { get; set; } = new List<SeriesLanguageLink>();
    public SeriesAgeRatingLink? AgeRatingLink { get; set; }
    public SeriesWatchStatusLink? WatchStatusLink { get; set; }
    protected override string? ReadAttribute(string key) => key switch
    {
        nameof(GenresJson) => GenreLinks.Count == 0 ? null : JsonSerializer.Serialize(GenreLinks.OrderBy(x => x.MovieGenreId).Select(x => x.Genre?.NameEnglish).Where(x => !string.IsNullOrEmpty(x))),
        nameof(CountryCodes) => CountryLinks.Count == 0 ? null : string.Join(",", CountryLinks.Select(x => x.CountryCode)),
        nameof(OriginalLanguage) => LanguageLinks.FirstOrDefault(x => x.IsOriginal)?.LanguageCode,
        nameof(AgeRating) => AgeRatingLink?.Rating?.Code,
        _ => null
    };
    public ICollection<Season> Seasons { get; set; } = new List<Season>();
}
