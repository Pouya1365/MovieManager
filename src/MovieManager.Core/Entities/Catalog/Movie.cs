using System.IO;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
namespace MovieManager.Core.Entities;

public sealed class Movie : CatalogItem
{
    public int? RuntimeMinutes { get; set; }
    public string? ImdbId { get; set; }
    public int? TmdbId { get; set; }
    public double? ImdbRating { get; set; }
    public double? TmdbRating { get; set; }
    public double? RottenTomatoesCriticScore { get; set; }
    public double? RottenTomatoesAudienceScore { get; set; }
    private string? _watchStatusEdit;
    [NotMapped] public bool WatchStatusTouched { get; private set; }
    [NotMapped] public string WatchStatus
    {
        get => _watchStatusEdit ?? WatchStatusLink?.Status?.Code ?? "PlanToWatch";
        set { _watchStatusEdit = value; WatchStatusTouched = true; }
    }
    public void ClearWatchStatusEdit() { WatchStatusTouched = false; }
    public ICollection<MovieGenreLink> GenreLinks { get; set; } = new List<MovieGenreLink>();
    public ICollection<MovieCountryLink> CountryLinks { get; set; } = new List<MovieCountryLink>();
    public ICollection<MovieLanguageLink> LanguageLinks { get; set; } = new List<MovieLanguageLink>();
    public MovieAgeRatingLink? AgeRatingLink { get; set; }
    public MovieWatchStatusLink? WatchStatusLink { get; set; }
    protected override string? ReadAttribute(string key) => key switch
    {
        nameof(GenresJson) => GenreLinks.Count == 0 ? null : JsonSerializer.Serialize(GenreLinks.OrderBy(x => x.MovieGenreId).Select(x => x.Genre?.NameEnglish).Where(x => !string.IsNullOrEmpty(x))),
        nameof(CountryCodes) => CountryLinks.Count == 0 ? null : string.Join(",", CountryLinks.Select(x => x.CountryCode)),
        nameof(OriginalLanguage) => LanguageLinks.FirstOrDefault(x => x.IsOriginal)?.LanguageCode,
        nameof(AgeRating) => AgeRatingLink?.Rating?.Code,
        _ => null
    };
    public double? PersonalRating { get; set; }
    public string? PersonalNotes { get; set; }
    public ICollection<MovieVersion> Versions { get; set; } = new List<MovieVersion>();
    public ICollection<MovieFile> Files { get; set; } = new List<MovieFile>();
    public ICollection<MovieCredit> MovieCredits { get; set; } = new List<MovieCredit>();
    public ICollection<WatchHistory> WatchHistory { get; set; } = new List<WatchHistory>();
}
