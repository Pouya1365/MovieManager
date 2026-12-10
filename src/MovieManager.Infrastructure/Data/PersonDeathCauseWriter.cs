using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;

namespace MovieManager.Infrastructure.Data;

/// <summary>
/// Writes one shared bilingual cause-of-death identity per person. Both UI and importer
/// can continue using Person.DeathCause / DeathCauseLocalized as unmapped properties.
/// All SQL executes in the same transaction as the Person change.
/// </summary>
internal static class PersonDeathCauseWriter
{
    internal sealed record Change(Person Person, bool EnglishChanged, bool PersianChanged,
        string? English, string? Persian);

    internal static IReadOnlyList<Change> Capture(MovieManagerDbContext db)
    {
        db.ChangeTracker.DetectChanges();
        return db.ChangeTracker.Entries<Person>()
            .Where(e => e.State != EntityState.Deleted &&
                        (e.Entity.DeathCauseEnglishTouched || e.Entity.DeathCausePersianTouched))
            .Select(e => new Change(e.Entity, e.Entity.DeathCauseEnglishTouched,
                e.Entity.DeathCausePersianTouched, e.Entity.DeathCause, e.Entity.DeathCauseLocalized))
            .ToList();
    }

    private static string? TrimOrNull(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static async Task ApplyAsync(MovieManagerDbContext db, Change item, CancellationToken ct)
    {
        var personId = item.Person.Id;
        var current = await db.PersonDeathCauseLinks.AsNoTracking()
            .Where(x => x.PersonId == personId)
            .Select(x => new { x.Definition!.TitleEnglish, x.Definition.TitlePersian })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var english = TrimOrNull(item.EnglishChanged ? item.English : current?.TitleEnglish);
        var persian = TrimOrNull(item.PersianChanged ? item.Persian : current?.TitlePersian);

        if (english is null && persian is null)
        {
            await db.Database.ExecuteSqlAsync($"DELETE FROM PersonDeathCauseLinks WHERE PersonId={personId};", ct).ConfigureAwait(false);
            item.Person.ClearDeathCauseEdits();
            return;
        }

        // Preserve both labels as a pair. Distinct user translations never rewrite
        // another person's existing data, even when the English label is shared.
        await db.Database.ExecuteSqlAsync($"INSERT OR IGNORE INTO PersonDeathCauseDefinitions(TitleEnglish,TitlePersian) VALUES({english},{persian});", ct).ConfigureAwait(false);
        await db.Database.ExecuteSqlAsync($"DELETE FROM PersonDeathCauseLinks WHERE PersonId={personId};", ct).ConfigureAwait(false);
        await db.Database.ExecuteSqlAsync($"INSERT INTO PersonDeathCauseLinks(PersonId,PersonDeathCauseDefinitionId) SELECT {personId},Id FROM PersonDeathCauseDefinitions WHERE TitleEnglish IS {english} AND TitlePersian IS {persian} LIMIT 1;", ct).ConfigureAwait(false);
        item.Person.ClearDeathCauseEdits();
    }

    internal static void Write(MovieManagerDbContext db, IReadOnlyList<Change> changes)
    {
        foreach (var item in changes)
            ApplyAsync(db, item, CancellationToken.None).GetAwaiter().GetResult();
    }

    internal static async Task WriteAsync(MovieManagerDbContext db, IReadOnlyList<Change> changes, CancellationToken ct)
    {
        foreach (var item in changes)
            await ApplyAsync(db, item, ct).ConfigureAwait(false);
    }
}
