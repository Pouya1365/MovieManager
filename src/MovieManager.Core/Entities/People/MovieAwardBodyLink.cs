namespace MovieManager.Core.Entities;
public sealed class MovieAwardBodyLink
{
    public int MovieAwardRecordId { get; set; }
    public MovieAwardRecord? MovieAwardRecord { get; set; }
    public int AwardBodyId { get; set; }
    public AwardBody? AwardBody { get; set; }
}
