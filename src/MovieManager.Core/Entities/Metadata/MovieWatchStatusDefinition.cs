namespace MovieManager.Core.Entities;

/// <summary>Canonical watch-progress status. Not the theatrical release status.</summary>
public sealed class MovieWatchStatusDefinition
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string? NamePersian { get; set; }
    public ICollection<MovieWatchStatusLink> Movies { get; set; } = new List<MovieWatchStatusLink>();
}
