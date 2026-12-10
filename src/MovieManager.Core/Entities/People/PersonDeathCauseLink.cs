namespace MovieManager.Core.Entities;

/// <summary>Each person can reference one cause. Persons without one have no link.</summary>
public sealed class PersonDeathCauseLink
{
    public int PersonId { get; set; }
    public Person? Person { get; set; }
    public int PersonDeathCauseDefinitionId { get; set; }
    public PersonDeathCauseDefinition? Definition { get; set; }
}
