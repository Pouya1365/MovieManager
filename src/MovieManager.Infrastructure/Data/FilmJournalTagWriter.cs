using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
namespace MovieManager.Infrastructure.Data;
internal static class FilmJournalTagWriter
{
    internal sealed record Pending(FilmJournalEntry Entry, string? Text);
    internal static IReadOnlyList<Pending> Capture(MovieManagerDbContext db) =>
        db.ChangeTracker.Entries<FilmJournalEntry>()
            .Where(x => x.State is not EntityState.Deleted and not EntityState.Detached && x.Entity.TagsTouched)
            .Select(x => new Pending(x.Entity, x.Entity.Tags)).ToArray();
    private static IEnumerable<(string Sql, object[] Args)> Commands(Pending item)
    {
        yield return ("DELETE FROM FilmJournalTagLinks WHERE FilmJournalEntryId=@p0;", [item.Entry.Id]);
        foreach (var tag in (item.Text ?? "").Split([',', ';', '،', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            yield return ("INSERT OR IGNORE INTO FilmJournalTagDefinitions(Name) VALUES(@p0);", [tag]);
            yield return ("INSERT OR IGNORE INTO FilmJournalTagLinks(FilmJournalEntryId,FilmJournalTagDefinitionId) " +
                "SELECT @p0,Id FROM FilmJournalTagDefinitions WHERE Name=@p1 LIMIT 1;", [item.Entry.Id, tag]);
        }
    }
    internal static void Write(MovieManagerDbContext db, IReadOnlyList<Pending> changes)
    {
        foreach (var item in changes)
        {
            foreach (var command in Commands(item)) db.Database.ExecuteSqlRaw(command.Sql, command.Args);
            item.Entry.ConfirmTags();
        }
    }
    internal static async Task WriteAsync(MovieManagerDbContext db, IReadOnlyList<Pending> changes, CancellationToken ct)
    {
        foreach (var item in changes)
        {
            foreach (var command in Commands(item)) await db.Database.ExecuteSqlRawAsync(command.Sql, command.Args, ct);
            item.Entry.ConfirmTags();
        }
    }
}
