using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;

namespace MovieManager.Infrastructure.Data;

/// <summary>Runs after EF assigns the MovieFile ID, in the original transaction.</summary>
internal static class MovieFileAttributeWriter
{
    internal sealed record Pending(MovieFile File, KeyValuePair<string, string?>[] Edits);
    internal static IReadOnlyList<Pending> Capture(MovieManagerDbContext db)
    {
        db.ChangeTracker.DetectChanges();
        return db.ChangeTracker.Entries<MovieFile>()
            .Where(x => x.State is not EntityState.Deleted and not EntityState.Detached && x.Entity.HasCategoryEdits)
            .Select(x => new Pending(x.Entity, x.Entity.ChangedCategories.ToArray())).ToList();
    }
    private static IEnumerable<(string Sql, object[] Args)> Commands(Pending change)
    {
        foreach (var entry in change.Edits)
        {
            var code = entry.Value?.Trim();
            yield return ("DELETE FROM MovieFileAttributeLinks WHERE MovieFileId=@p0 AND DefinitionId IN " +
                "(SELECT Id FROM MovieFileAttributeDefinitions WHERE Category=@p1);",
                [change.File.Id, entry.Key]);
            if (string.IsNullOrWhiteSpace(code)) continue;
            yield return ("INSERT OR IGNORE INTO MovieFileAttributeDefinitions(Category,Code) VALUES(@p0,@p1);",
                [entry.Key, code]);
            yield return ("INSERT INTO MovieFileAttributeLinks(MovieFileId,DefinitionId) " +
                "SELECT @p0,Id FROM MovieFileAttributeDefinitions WHERE Category=@p1 AND Code=@p2 LIMIT 1;",
                [change.File.Id, entry.Key, code]);
        }
    }
    internal static void Write(MovieManagerDbContext db, IReadOnlyList<Pending> items)
    {
        foreach (var item in items)
        {
            foreach (var cmd in Commands(item)) db.Database.ExecuteSqlRaw(cmd.Sql, cmd.Args);
            item.File.ConfirmCategoryEdits();
        }
    }
    internal static async Task WriteAsync(MovieManagerDbContext db, IReadOnlyList<Pending> items, CancellationToken ct)
    {
        foreach (var item in items)
        {
            foreach (var cmd in Commands(item))
                await db.Database.ExecuteSqlRawAsync(cmd.Sql, cmd.Args, ct).ConfigureAwait(false);
            item.File.ConfirmCategoryEdits();
        }
    }
}
