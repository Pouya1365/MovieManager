using System.IO;
namespace MovieManager.Core.Entities;

public sealed class Episode
{
    public int Id { get; set; }
    public int SeasonId { get; set; }
    public Season? Season { get; set; }
    public int EpisodeNumber { get; set; }
    public string? Name { get; set; }
    public string? Overview { get; set; }
    public int? RuntimeMinutes { get; set; }
    public DateTime? AirDate { get; set; }
    public int? TvmazeEpisodeId { get; set; }
    public string? TvmazeEpisodeUrl { get; set; }
    public string? AirTime { get; set; }
    public DateTime? AirStampUtc { get; set; }
    public string? AirTimeZone { get; set; }
    public string? AiringCountryCode { get; set; }
    public string? AiringNetworkName { get; set; }
    public string? AiringWebChannelName { get; set; }
    public bool IsWatched { get; set; }
    public DateTime? WatchedAtUtc { get; set; }
    public double? IntroStartSeconds { get; set; }
    public double? IntroEndSeconds { get; set; }
    public double? RecapStartSeconds { get; set; }
    public double? RecapEndSeconds { get; set; }
}
