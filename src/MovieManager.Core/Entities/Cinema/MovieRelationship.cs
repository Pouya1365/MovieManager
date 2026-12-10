namespace MovieManager.Core.Entities;
public sealed class MovieRelationship
{
    public int Id { get; set; }
    public int SourceMovieId { get; set; }
    public int TargetMovieId { get; set; }
    // Sequel, Prequel, SpinOff, Remake, Reboot, SharedUniverse, InspiredBy, Related
    public string RelationshipType { get; set; } = "Related";
    public string Source { get; set; } = "User";
    public double Confidence { get; set; } = 1.0;
    public string? Notes { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public Movie? SourceMovie { get; set; }
    public Movie? TargetMovie { get; set; }
}
