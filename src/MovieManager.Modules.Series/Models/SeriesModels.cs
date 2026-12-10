namespace MovieManager.Modules.Series.Models;

public sealed record SeriesSearchResult(
    int TmdbId, string Name, string? OriginalName, string? Overview,
    string? FirstAirDate, string? PosterUrl, double? Rating);

public sealed record SeriesRow(
    int Id, int? TmdbId, string Title, string? OriginalTitle,
    int? ReleaseYear, string? PosterPath, string WatchStatus, int SeasonCount, int EpisodeCount);

public sealed record SeasonRow(int Id, int SeasonNumber, string Name, int EpisodeCount);

public sealed record EpisodeRow(
    int Id, int SeasonId, int EpisodeNumber, string Name, string? Overview,
    int? RuntimeMinutes, DateTime? AirDate, bool IsWatched, DateTime? WatchedAtUtc);

public sealed record SeriesAiringRow(
    int EpisodeId, int SeriesId, string SeriesTitle, string OriginalTitle, string? PosterPath,
    int SeasonNumber, int EpisodeNumber, string EpisodeTitle, DateTime AirDate,
    int? RuntimeMinutes, int DaysUntil, string? AirTime, DateTime? AirStampUtc,
    string? AirTimeZone, string? NetworkName, string? WebChannelName,
    string? AiringCountryCode, string? TvmazeEpisodeUrl)
{
    public string EpisodeCode => $"S{SeasonNumber:00} · E{EpisodeNumber:00}";
    public string AirDateLabel => AirDate.ToString("ddd, dd MMM yyyy", System.Globalization.CultureInfo.CurrentCulture);
    public string LocalAirTimeLabel
    {
        get
        {
            if (AirStampUtc.HasValue)
                return DateTime.SpecifyKind(AirStampUtc.Value, DateTimeKind.Utc).ToLocalTime().ToString("HH:mm");
            return string.IsNullOrWhiteSpace(AirTime) ? "Time TBA" : $"{AirTime} (source)";
        }
    }
    public string TimeZoneLabel => string.IsNullOrWhiteSpace(AirTimeZone) ? "—" : AirTimeZone;
    public string ChannelLabel
    {
        get
        {
            var channels = new[] { NetworkName, WebChannelName }
                .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var label = string.Join(" · ", channels);
            return string.IsNullOrWhiteSpace(AiringCountryCode) ? label :
                string.IsNullOrWhiteSpace(label) ? AiringCountryCode : $"{label} ({AiringCountryCode})";
        }
    }
    public string CountdownLabel => DaysUntil switch
    {
        0 => "Today",
        1 => "Tomorrow",
        _ => $"In {DaysUntil} days"
    };
}
