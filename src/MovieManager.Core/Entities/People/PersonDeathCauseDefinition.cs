namespace MovieManager.Core.Entities;

/// <summary>One shared cause of death with independently curated English and Persian labels.</summary>
public sealed class PersonDeathCauseDefinition
{
    public int Id { get; set; }
    public string? TitleEnglish { get; set; }
    public string? TitlePersian { get; set; }
    public ICollection<PersonDeathCauseLink> People { get; set; } = new List<PersonDeathCauseLink>();
}
