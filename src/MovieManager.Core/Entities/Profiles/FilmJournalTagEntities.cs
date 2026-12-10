namespace MovieManager.Core.Entities;
public sealed class FilmJournalTagDefinition
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? NamePersian { get; set; }
}
public sealed class FilmJournalTagLink
{
    public int FilmJournalEntryId { get; set; }
    public FilmJournalEntry? FilmJournalEntry { get; set; }
    public int FilmJournalTagDefinitionId { get; set; }
    public FilmJournalTagDefinition? Tag { get; set; }
}
