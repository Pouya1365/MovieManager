using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
namespace MovieManager.Infrastructure.Data;
/// <summary>Moves manually entered award-body names to canonical AwardBodies and FK links.</summary>
internal static class AwardBody3NfWriter
{
    internal sealed record Pending(MovieAwardRecord Record, string? Organization);
    internal static IReadOnlyList<Pending> Capture(MovieManagerDbContext db) =>
        db.ChangeTracker.Entries<MovieAwardRecord>()
            .Where(x => x.State is not EntityState.Deleted and not EntityState.Detached && x.Entity.AwardOrganizationTouched)
            .Select(x => new Pending(x.Entity, x.Entity.AwardOrganization)).ToArray();
    private static IEnumerable<(string Sql, object[] Args)> Commands(Pending pending)
    {
        // One organization for each award record; the existing schema permits multiple
        // bodies for historical data. A manual edit intentionally replaces those links.
        yield return ("DELETE FROM MovieAwardBodyLinks WHERE MovieAwardRecordId=@p0;", [pending.Record.Id]);
        var body = pending.Organization?.Trim();
        if (string.IsNullOrWhiteSpace(body)) yield break;
        yield return ("INSERT OR IGNORE INTO AwardBodies(NameEnglish,CreatedUtc) VALUES(@p0,@p1);", [body,DateTime.UtcNow]);
        yield return ("INSERT OR IGNORE INTO MovieAwardBodyLinks(MovieAwardRecordId,AwardBodyId) " +
            "SELECT @p0,Id FROM AwardBodies WHERE NameEnglish=@p1 LIMIT 1;", [pending.Record.Id,body]);
    }
    internal static void Write(MovieManagerDbContext db, IReadOnlyList<Pending> pending)
    {
        foreach (var item in pending)
        { foreach (var (sql,args) in Commands(item)) db.Database.ExecuteSqlRaw(sql,args); item.Record.ConfirmAwardOrganization(); }
    }
    internal static async Task WriteAsync(MovieManagerDbContext db, IReadOnlyList<Pending> pending, CancellationToken ct)
    {
        foreach (var item in pending)
        { foreach (var (sql,args) in Commands(item)) await db.Database.ExecuteSqlRawAsync(sql,args,ct); item.Record.ConfirmAwardOrganization(); }
    }
}
