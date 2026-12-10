using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
namespace MovieManager.Infrastructure.Data;
internal static class CinemaDnaTagWriter
{
    internal sealed record Pending(CinemaDnaProfile Dna, KeyValuePair<string,string>[] Edits);
    internal static IReadOnlyList<Pending> Capture(MovieManagerDbContext db) =>
        db.ChangeTracker.Entries<CinemaDnaProfile>()
            .Where(x => x.State is not EntityState.Deleted and not EntityState.Detached && x.Entity.StagedTags.Count > 0)
            .Select(x => new Pending(x.Entity, x.Entity.StagedTags.ToArray())).ToList();
    private static IEnumerable<(string Sql, object[] Args)> Commands(Pending item)
    {
        foreach (var entry in item.Edits)
        {
            yield return ("DELETE FROM CinemaDnaTagLinks WHERE CinemaDnaProfileId=@p0 AND CinemaDnaTagDefinitionId " +
                "IN (SELECT Id FROM CinemaDnaTagDefinitions WHERE Category=@p1);", [item.Dna.Id,entry.Key]);
            string[] values;
            try { values = JsonSerializer.Deserialize<string[]>(entry.Value) ?? []; }
            catch (JsonException) { values = []; }
            foreach (var text in values.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                yield return ("INSERT OR IGNORE INTO CinemaDnaTagDefinitions(Category,Text) VALUES(@p0,@p1);", [entry.Key,text]);
                yield return ("INSERT OR IGNORE INTO CinemaDnaTagLinks(CinemaDnaProfileId,CinemaDnaTagDefinitionId) " +
                    "SELECT @p0,Id FROM CinemaDnaTagDefinitions WHERE Category=@p1 AND Text=@p2 LIMIT 1;", [item.Dna.Id,entry.Key,text]);
            }
        }
    }
    internal static void Write(MovieManagerDbContext db, IReadOnlyList<Pending> changes)
    {
        foreach (var item in changes)
        {
            foreach (var command in Commands(item)) db.Database.ExecuteSqlRaw(command.Sql, command.Args);
            item.Dna.ConfirmTags();
        }
    }
    internal static async Task WriteAsync(MovieManagerDbContext db, IReadOnlyList<Pending> changes, CancellationToken ct)
    {
        foreach (var item in changes)
        {
            foreach (var command in Commands(item)) await db.Database.ExecuteSqlRawAsync(command.Sql, command.Args, ct);
            item.Dna.ConfirmTags();
        }
    }
}
