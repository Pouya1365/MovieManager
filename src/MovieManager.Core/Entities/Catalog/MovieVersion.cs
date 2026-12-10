using System.IO;
namespace MovieManager.Core.Entities;

public sealed class MovieVersion
{
    public int Id { get; set; }
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public string Label { get; set; } = "Theatrical";
    public string? Edition { get; set; }
    public int? RuntimeMinutes { get; set; }
    public string? Resolution { get; set; }
    public string? VideoCodec { get; set; }
    public string? DynamicRange { get; set; }
    public string? Notes { get; set; }
}
