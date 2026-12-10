using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Sync;

namespace MovieManager.Modules.Profiles.Services;

public sealed class WatchScheduleService
{
    public async Task<IReadOnlyList<UserProfile>> GetProfilesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.UserProfiles.AsNoTracking().OrderBy(x => x.DisplayName).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<WatchSchedule>> GetSchedulesAsync(int profileId, bool includeCompleted = false, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var query = db.WatchSchedules.AsNoTracking().Where(x => x.ProfileId == profileId);
        if (!includeCompleted) query = query.Where(x => x.Status == "Planned");
        return await query.OrderBy(x => x.PlannedStartUtc).ToListAsync(ct);
    }

    public async Task<WatchSchedule> AddAsync(int profileId, string title, string catalogType,
        DateTime plannedStartLocal, int durationMinutes, string? notes, CancellationToken ct = default)
    {
        title = (title ?? "").Trim();
        if (title.Length is < 1 or > 300) throw new ArgumentException("Enter a title (1–300 characters).", nameof(title));
        if (catalogType is not ("Movie" or "Series" or "Episode" or "Other"))
            throw new ArgumentOutOfRangeException(nameof(catalogType));
        if (durationMinutes is < 1 or > 1440) throw new ArgumentOutOfRangeException(nameof(durationMinutes));
        if (plannedStartLocal < DateTime.Now.AddMinutes(-5)) throw new ArgumentException("The planned time must be in the future.");

        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.UserProfiles.AnyAsync(x => x.Id == profileId, ct))
            throw new KeyNotFoundException("Profile was not found.");
        var item = new WatchSchedule
        {
            ProfileId = profileId,
            Title = title,
            CatalogType = catalogType,
            PlannedStartUtc = DateTime.SpecifyKind(plannedStartLocal, DateTimeKind.Local).ToUniversalTime(),
            DurationMinutes = durationMinutes,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            Status = "Planned",
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow
        };
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.WatchSchedules.Add(item);
        await db.SaveChangesAsync(ct);
        var payload = await SyncDomainJournal.SnapshotAsync(db, item, ct);
        await SyncDomainJournal.RecordAsync(db, "WatchSchedule",
            SyncDomainJournal.ScheduleKey(payload), "Upsert", payload, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return item;
    }

    public async Task SetStatusAsync(int id, int profileId, string status, CancellationToken ct = default)
    {
        if (status is not ("Planned" or "Completed" or "Cancelled")) throw new ArgumentOutOfRangeException(nameof(status));
        await using var db = DatabaseBootstrapper.CreateContext();
        var item = await db.WatchSchedules.FirstOrDefaultAsync(x => x.Id == id && x.ProfileId == profileId, ct)
            ?? throw new KeyNotFoundException("Scheduled session was not found.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        item.Status = status;
        item.UpdatedUtc = DateTime.UtcNow;
        var payload = await SyncDomainJournal.SnapshotAsync(db, item, ct);
        await SyncDomainJournal.RecordAsync(db, "WatchSchedule",
            SyncDomainJournal.ScheduleKey(payload), "Upsert", payload, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task DeleteAsync(int id, int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var item = await db.WatchSchedules.FirstOrDefaultAsync(x => x.Id == id && x.ProfileId == profileId, ct);
        if (item is null) return;
        var payload = await SyncDomainJournal.SnapshotAsync(db, item, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await SyncDomainJournal.RecordAsync(db, "WatchSchedule",
            SyncDomainJournal.ScheduleKey(payload), "Delete", payload, ct);
        db.WatchSchedules.Remove(item);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
