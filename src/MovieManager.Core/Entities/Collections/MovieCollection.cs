using System.IO;
namespace MovieManager.Core.Entities;

public sealed class MovieCollection
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? CoverPath { get; set; }
    // Manual, Genre, Year, Country, Unwatched, Favorites, Actor, Director
    public string FilterType { get; set; } = "Manual";
    public string? FilterValue { get; set; }
    public int OwnerProfileId { get; set; }
    public ICollection<CollectionMovie> Movies { get; set; } = new List<CollectionMovie>();
}
