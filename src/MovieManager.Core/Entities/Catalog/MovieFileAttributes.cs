namespace MovieManager.Core.Entities;

// Controlled vocabularies (release sources, groups, HDR, codecs etc.) are stored
// once. The link identifies one attribute of one physical file by FK.
public sealed class MovieFileAttributeDefinition
{
    public int Id { get; set; }
    public string Category { get; set; } = "";
    public string Code { get; set; } = "";
    public string? NamePersian { get; set; }
    public ICollection<MovieFileAttributeLink> MovieFiles { get; set; } = new List<MovieFileAttributeLink>();
}
public sealed class MovieFileAttributeLink
{
    public int MovieFileId { get; set; }
    public MovieFile? MovieFile { get; set; }
    public int DefinitionId { get; set; }
    public MovieFileAttributeDefinition? Definition { get; set; }
}
