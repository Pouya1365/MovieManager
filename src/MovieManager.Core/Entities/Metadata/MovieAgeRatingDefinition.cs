namespace MovieManager.Core.Entities;

/// <summary>Shared, reusable age-classification code (e.g. PG-13, R, TV-MA).</summary>
public sealed class MovieAgeRatingDefinition
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string? NamePersian { get; set; }
    public ICollection<MovieAgeRatingLink> Movies { get; set; } = new List<MovieAgeRatingLink>();
}
