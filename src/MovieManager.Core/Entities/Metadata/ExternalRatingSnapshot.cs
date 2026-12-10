using System.IO;
namespace MovieManager.Core.Entities;

public sealed class ExternalRatingSnapshot
{
    public int Id { get; set; }
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public string Provider { get; set; } = "";
    public string ScoreType { get; set; } = "";
    public double Score { get; set; }
    public double ScaleMaximum { get; set; }
    public string? SourceUrl { get; set; }
    public DateTime CapturedUtc { get; set; } = DateTime.UtcNow;
}
