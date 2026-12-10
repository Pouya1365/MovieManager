namespace MovieManager.Core.Entities;

public sealed class CinemaDnaTagDefinition
{
    public int Id { get; set; }
    public string Category { get; set; } = "";
    public string Text { get; set; } = "";
    public string? TextPersian { get; set; }
}
public sealed class CinemaDnaTagLink
{
    public int CinemaDnaProfileId { get; set; }
    public CinemaDnaProfile? Profile { get; set; }
    public int CinemaDnaTagDefinitionId { get; set; }
    public CinemaDnaTagDefinition? Tag { get; set; }
}
