using System.IO;
namespace MovieManager.Core.Entities;

public sealed class CollectionMovie
{
    public int MovieCollectionId { get; set; }
    public MovieCollection? Collection { get; set; }
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public int SortOrder { get; set; }
}
