using System.IO;
namespace MovieManager.Core.Entities;

public sealed class Season
{
    public int Id { get; set; }
    public int TvSeriesId { get; set; }
    public TvSeries? TvSeries { get; set; }
    public int SeasonNumber { get; set; }
    public string? Name { get; set; }
    public ICollection<Episode> Episodes { get; set; } = new List<Episode>();
}
