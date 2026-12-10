namespace MovieManager.Core.Entities;
public sealed class CharacterRelationship
{
    public int Id { get; set; }
    public int SourceCharacterId { get; set; }
    public Character? SourceCharacter { get; set; }
    public int TargetCharacterId { get; set; }
    public Character? TargetCharacter { get; set; }
    public string RelationshipType { get; set; } = "Related";
    public string? Description { get; set; }
    public string SourceProvider { get; set; } = "Manual";
    public double? Confidence { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
