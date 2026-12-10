using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Settings.Services;

namespace MovieManager.Desktop.Services;

public sealed record ArchiveStorageRow(int Id, string Code, string Name, string DeviceType, string? PhysicalLocation, int ItemCount);
public sealed record ArchiveLocationRow(int Id, string InventoryNumber, string Title, string MediaPath, string StorageCode, string StorageName, string? Container, string? SlotLabel, string? FolderPath);
public sealed record JournalRow(int Id, string Movie, DateTime? WatchedAtUtc, string? Headline, double? Rating, string Review, bool Spoilers);
public sealed record CrewRow(int Id, string Movie, string Person, string CreditType, string? Job, string? Department, string? Character);
public sealed record ScheduleRow(int Id, string Title, DateTime PlannedStartLocal, int DurationMinutes, string Status, string? Notes);
public sealed record PreservationRow(int Id, string FileName, string FilePath, long SizeBytes, string Sha256, DateTime CapturedUtc, string Status);

public sealed class PersonalArchiveService
{
    public async Task<List<ChoiceItem>> GetProfilesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.UserProfiles.AsNoTracking().OrderBy(x => x.DisplayName)
            .Select(x => new ChoiceItem(x.Id, x.DisplayName)).ToListAsync(ct);
    }

    public async Task<List<ChoiceItem>> GetMoviesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.Movies.AsNoTracking().OrderBy(x => x.TitleOriginal)
            .Select(x => new ChoiceItem(x.Id, (x.TitleLocalized ?? x.TitleOriginal) + (x.ReleaseYear.HasValue ? $" ({x.ReleaseYear})" : ""))).ToListAsync(ct);
    }

    public async Task<List<ChoiceItem>> GetMovieFilesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.MovieFiles.AsNoTracking().OrderBy(x => x.FilePath)
            .Select(x => new ChoiceItem(x.Id, x.Movie!.TitleOriginal + " · " + x.FilePath)).ToListAsync(ct);
    }

    public async Task<List<ChoiceItem>> GetPeopleAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.People.AsNoTracking().OrderBy(x => x.Name)
            .Select(x => new ChoiceItem(x.Id, x.NameLocalized ?? x.Name)).ToListAsync(ct);
    }

    public async Task<List<ArchiveStorageRow>> GetStorageUnitsAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.ArchiveStorageUnits.AsNoTracking().OrderBy(x => x.Code)
            .Select(x => new ArchiveStorageRow(x.Id, x.Code, x.Name, x.DeviceType, x.PhysicalLocation,
                db.ArchiveItemLocations.Count(a => a.StorageUnitId == x.Id))).ToListAsync(ct);
    }

    public async Task AddStorageUnitAsync(string code, string name, string type, string? physicalLocation, string? serial, string? notes, CancellationToken ct = default)
    {
        await EnsureArchiveEditPermissionAsync(ct);
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("Storage code and name are required.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var normalized = code.Trim().ToUpperInvariant();
        if (await db.ArchiveStorageUnits.AnyAsync(x => x.Code == normalized, ct)) throw new InvalidOperationException("This storage code already exists.");
        db.ArchiveStorageUnits.Add(new ArchiveStorageUnit { Code = normalized, Name = name.Trim(), DeviceType = string.IsNullOrWhiteSpace(type) ? "ExternalHdd" : type.Trim(), PhysicalLocation = NullIfEmpty(physicalLocation), VolumeSerial = NullIfEmpty(serial), Notes = NullIfEmpty(notes) });
        await db.SaveChangesAsync(ct);
    }

    public async Task AddContainerAsync(int storageId, string type, string code, string? label, CancellationToken ct = default)
    {
        await EnsureArchiveEditPermissionAsync(ct);
        if (string.IsNullOrWhiteSpace(code)) throw new InvalidOperationException("Container code is required.");
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.ArchiveStorageUnits.AnyAsync(x => x.Id == storageId, ct)) throw new InvalidOperationException("Storage unit not found.");
        db.ArchiveContainers.Add(new ArchiveContainer { StorageUnitId = storageId, ContainerType = string.IsNullOrWhiteSpace(type) ? "Box" : type.Trim(), Code = code.Trim(), Label = NullIfEmpty(label) });
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<ChoiceItem>> GetContainersAsync(int storageId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.ArchiveContainers.AsNoTracking().Where(x => x.StorageUnitId == storageId).OrderBy(x => x.Code)
            .Select(x => new ChoiceItem(x.Id, x.ContainerType + " " + x.Code + (x.Label == null ? "" : " · " + x.Label))).ToListAsync(ct);
    }

    public async Task<string> AssignArchiveLocationAsync(int fileId, bool episode, int storageId, int? containerId, string? slot, string? inventory, CancellationToken ct = default)
    {
        await EnsureArchiveEditPermissionAsync(ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.ArchiveStorageUnits.AnyAsync(x => x.Id == storageId, ct)) throw new InvalidOperationException("Storage unit not found.");
        if (containerId.HasValue && !await db.ArchiveContainers.AnyAsync(x => x.Id == containerId.Value && x.StorageUnitId == storageId, ct)) throw new InvalidOperationException("Container does not belong to the selected storage unit.");
        if (episode ? !await db.EpisodeFiles.AnyAsync(x => x.Id == fileId, ct) : !await db.MovieFiles.AnyAsync(x => x.Id == fileId, ct)) throw new InvalidOperationException("Media file not found.");
        var existing = await db.ArchiveItemLocations.FirstOrDefaultAsync(x => episode ? x.EpisodeFileId == fileId : x.MovieFileId == fileId, ct);
        var number = NullIfEmpty(inventory);
        if (number is null)
        {
            if (existing is not null) number = existing.InventoryNumber;
            else
            {
                var next = (await db.ArchiveItemLocations.MaxAsync(x => (int?)x.Id, ct) ?? 0) + 1;
                number = (episode ? "EP" : "MOV") + "-" + next.ToString("D6");
            }
        }
        if (await db.ArchiveItemLocations.AnyAsync(x => x.InventoryNumber == number && (existing == null || x.Id != existing.Id), ct)) throw new InvalidOperationException("Inventory number already exists.");
        if (existing is null)
        {
            existing = new ArchiveItemLocation { InventoryNumber = number };
            if (episode) existing.EpisodeFileId = fileId; else existing.MovieFileId = fileId;
            db.ArchiveItemLocations.Add(existing);
        }
        existing.InventoryNumber = number; existing.StorageUnitId = storageId; existing.ContainerId = containerId; existing.SlotLabel = NullIfEmpty(slot);
        await db.SaveChangesAsync(ct);
        return number;
    }

    public async Task<List<ArchiveLocationRow>> GetArchiveLocationsAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movies = await (from a in db.ArchiveItemLocations.AsNoTracking().Where(x => x.MovieFileId != null)
            join f in db.MovieFiles.AsNoTracking() on a.MovieFileId equals f.Id
            join m in db.Movies.AsNoTracking() on f.MovieId equals m.Id
            join s in db.ArchiveStorageUnits.AsNoTracking() on a.StorageUnitId equals s.Id
            join c0 in db.ArchiveContainers.AsNoTracking() on a.ContainerId equals (int?)c0.Id into cg
            from c in cg.DefaultIfEmpty()
            select new ArchiveLocationRow(a.Id, a.InventoryNumber, m.TitleOriginal, f.FilePath, s.Code, s.Name, c == null ? null : c.ContainerType + " " + c.Code, a.SlotLabel, a.FolderPath)).ToListAsync(ct);
        var episodes = await (from a in db.ArchiveItemLocations.AsNoTracking().Where(x => x.EpisodeFileId != null)
            join f in db.EpisodeFiles.AsNoTracking() on a.EpisodeFileId equals f.Id
            join e in db.Episodes.AsNoTracking() on f.EpisodeId equals e.Id
            join se in db.Seasons.AsNoTracking() on e.SeasonId equals se.Id
            join tv in db.TvSeries.AsNoTracking() on se.TvSeriesId equals tv.Id
            join s in db.ArchiveStorageUnits.AsNoTracking() on a.StorageUnitId equals s.Id
            select new ArchiveLocationRow(a.Id, a.InventoryNumber, tv.TitleOriginal + " S" + se.SeasonNumber + "E" + e.EpisodeNumber, f.FilePath, s.Code, s.Name, null, a.SlotLabel, a.FolderPath)).ToListAsync(ct);
        return movies.Concat(episodes).OrderBy(x => x.InventoryNumber).ToList();
    }

    public async Task<List<JournalRow>> GetJournalAsync(int profileId, CancellationToken ct = default)
    {
        await EnsureProfileScopeAsync(profileId, ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.FilmJournalEntries.AsNoTracking().Where(x => x.ProfileId == profileId).OrderByDescending(x => x.WatchedAtUtc ?? x.CreatedUtc)
            .Select(x => new JournalRow(x.Id, x.Movie!.TitleOriginal, x.WatchedAtUtc, x.Headline, x.PersonalRating, x.ReviewText, x.ContainsSpoilers)).ToListAsync(ct);
    }

    public async Task SaveJournalAsync(int profileId, int movieId, string? headline, string review, double? rating, DateTime? watchedAt, string? tags, bool spoilers, CancellationToken ct = default)
    {
        await EnsureProfileScopeAsync(profileId, ct);
        await EnsureModuleEditPermissionAsync("PersonalJournal", ct);
        if (string.IsNullOrWhiteSpace(review)) throw new InvalidOperationException("Write a review or personal note first.");
        if (rating is < 0 or > 10) throw new InvalidOperationException("Personal rating must be between 0 and 10.");
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.UserProfiles.AnyAsync(x => x.Id == profileId, ct) || !await db.Movies.AnyAsync(x => x.Id == movieId, ct)) throw new InvalidOperationException("Profile or movie not found.");
        db.FilmJournalEntries.Add(new FilmJournalEntry { ProfileId = profileId, MovieId = movieId, Headline = NullIfEmpty(headline), ReviewText = review.Trim(), PersonalRating = rating, WatchedAtUtc = watchedAt?.ToUniversalTime(), Tags = NullIfEmpty(tags), ContainsSpoilers = spoilers });
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<CrewRow>> GetCrewAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.MovieCredits.AsNoTracking().Where(x => x.MovieId == movieId).OrderBy(x => x.CreditType).ThenBy(x => x.SortOrder)
            .Select(x => new CrewRow(x.Id, x.Movie!.TitleOriginal, x.Person!.Name, x.CreditType, x.Job, x.Department, x.CharacterName)).ToListAsync(ct);
    }

    public async Task AddCrewCreditAsync(int movieId, int personId, string creditType, string? job, string? department, string? character, CancellationToken ct = default)
    {
        await EnsureModuleEditPermissionAsync("CinemaArchive", ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.Movies.AnyAsync(x => x.Id == movieId, ct) || !await db.People.AnyAsync(x => x.Id == personId, ct)) throw new InvalidOperationException("Movie or person not found.");
        var normalizedType = string.IsNullOrWhiteSpace(creditType) ? "Other" : creditType.Trim();
        var normalizedJob = NullIfEmpty(job); var normalizedCharacter = NullIfEmpty(character);
        var exists = await db.MovieCredits.AnyAsync(x => x.MovieId == movieId && x.PersonId == personId && x.CreditType == normalizedType && x.Job == normalizedJob && x.CharacterName == normalizedCharacter, ct);
        if (exists) throw new InvalidOperationException("This crew credit already exists.");
        db.MovieCredits.Add(new MovieCredit { MovieId = movieId, PersonId = personId, CreditType = normalizedType, Job = normalizedJob, Department = NullIfEmpty(department), CharacterName = normalizedCharacter, SortOrder = 0 });
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<ChoiceItem>> GetSmartPlannerSuggestionsAsync(int availableMinutes, CancellationToken ct = default)
    {
        availableMinutes = Math.Clamp(availableMinutes, 1, 1440);
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.Movies.AsNoTracking()
            .Where(x => x.RuntimeMinutes != null && x.RuntimeMinutes <= availableMinutes && (x.WatchStatusLink == null || x.WatchStatusLink.Status!.Code != "Watched"))
            .OrderByDescending(x => x.PersonalRating ?? x.ImdbRating ?? x.TmdbRating ?? 0)
            .ThenBy(x => x.RuntimeMinutes)
            .Take(30)
            .Select(x => new ChoiceItem(x.Id, (x.TitleLocalized ?? x.TitleOriginal) + " · " + x.RuntimeMinutes + " min"))
            .ToListAsync(ct);
    }

    public async Task<List<ScheduleRow>> GetSchedulesAsync(int profileId, CancellationToken ct = default)
    {
        await EnsureProfileScopeAsync(profileId, ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        var rows = await db.WatchSchedules.AsNoTracking().Where(x => x.ProfileId == profileId).OrderBy(x => x.PlannedStartUtc)
            .Select(x => new ScheduleRow(x.Id, x.Title, x.PlannedStartUtc, x.DurationMinutes, x.Status, x.Notes)).ToListAsync(ct);
        return rows.Select(x => x with { PlannedStartLocal = DateTime.SpecifyKind(x.PlannedStartLocal, DateTimeKind.Utc).ToLocalTime() }).ToList();
    }

    public async Task AddScheduleAsync(int profileId, int? movieId, string title, DateTime localStart, int duration, string? notes, CancellationToken ct = default)
    {
        await EnsureProfileScopeAsync(profileId, ct);
        await EnsureModuleEditPermissionAsync("CinemaPlanner", ct);
        if (string.IsNullOrWhiteSpace(title)) throw new InvalidOperationException("Planner title is required.");
        if (duration is < 1 or > 1440) throw new InvalidOperationException("Duration must be between 1 and 1440 minutes.");
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.UserProfiles.AnyAsync(x => x.Id == profileId, ct)) throw new InvalidOperationException("Profile not found.");
        if (movieId.HasValue && !await db.Movies.AnyAsync(x => x.Id == movieId.Value, ct)) throw new InvalidOperationException("Movie not found.");
        db.WatchSchedules.Add(new WatchSchedule { ProfileId = profileId, Title = title.Trim(), CatalogType = "Movie", CatalogItemId = movieId, PlannedStartUtc = DateTime.SpecifyKind(localStart, DateTimeKind.Local).ToUniversalTime(), DurationMinutes = duration, Notes = NullIfEmpty(notes) });
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<PreservationRow>> GetPreservationRecordsAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var records = await db.MediaPreservationRecords.AsNoTracking().OrderByDescending(x => x.CapturedUtc).ToListAsync(ct);
        return records.Select(x => new PreservationRow(x.Id, Path.GetFileName(x.FilePathAtCapture), x.FilePathAtCapture, x.SizeBytes, x.Sha256, x.CapturedUtc, x.Status)).ToList();
    }

    public async Task<PreservationRow> CapturePreservationSnapshotAsync(int movieFileId, CancellationToken ct = default, bool onlyIfMissing = false)
    {
        await EnsureArchiveEditPermissionAsync(ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        var file = await db.MovieFiles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == movieFileId, ct) ?? throw new InvalidOperationException("Movie file not found.");
        if (onlyIfMissing)
        {
            // Never replace an existing trusted hash, even if its status is Changed or Missing.
            var prior = await db.MediaPreservationRecords.AsNoTracking()
                .Where(x => x.CatalogType == "Movie" && x.MediaFileId == movieFileId)
                .OrderBy(x => x.CapturedUtc).ToListAsync(ct);
            var baseline = prior.FirstOrDefault(x => string.Equals(x.FilePathAtCapture, file.FilePath, StringComparison.OrdinalIgnoreCase));
            if (baseline is not null)
                return new PreservationRow(baseline.Id, Path.GetFileName(baseline.FilePathAtCapture), baseline.FilePathAtCapture,
                    baseline.SizeBytes, baseline.Sha256, baseline.CapturedUtc, baseline.Status);
        }
        if (!File.Exists(file.FilePath)) throw new FileNotFoundException("The media file is not currently available.", file.FilePath);
        var info = new FileInfo(file.FilePath);
        await using var stream = new FileStream(file.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var originalLength = stream.Length;
        var originalWriteUtc = info.LastWriteTimeUtc;
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
        info.Refresh();
        if (stream.Length != originalLength || info.Length != originalLength || info.LastWriteTimeUtc != originalWriteUtc)
            throw new IOException("The media file changed during baseline capture. No baseline was saved.");
        var record = new MediaPreservationRecord { CatalogType = "Movie", MediaFileId = movieFileId, FilePathAtCapture = file.FilePath, SizeBytes = info.Length, Sha256 = hash, Status = "Verified" };
        db.MediaPreservationRecords.Add(record); await db.SaveChangesAsync(ct);
        return new PreservationRow(record.Id, info.Name, file.FilePath, info.Length, hash, record.CapturedUtc, record.Status);
    }

    public async Task<string> VerifyPreservationSnapshotAsync(int recordId, CancellationToken ct = default)
    {
        await EnsureArchiveEditPermissionAsync(ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        var record = await db.MediaPreservationRecords.FirstOrDefaultAsync(x => x.Id == recordId, ct) ?? throw new InvalidOperationException("Preservation record not found.");
        if (!File.Exists(record.FilePathAtCapture)) { record.Status = "Missing"; await db.SaveChangesAsync(ct); return "File is missing."; }
        var info = new FileInfo(record.FilePathAtCapture);
        await using var stream = new FileStream(record.FilePathAtCapture, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var current = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
        record.Status = info.Length == record.SizeBytes && string.Equals(current, record.Sha256, StringComparison.OrdinalIgnoreCase) ? "Verified" : "Changed";
        await db.SaveChangesAsync(ct);
        return record.Status == "Verified" ? "Integrity verified: size and SHA-256 match." : "Integrity warning: file size or SHA-256 changed.";
    }

    public async Task ExportCatalogJsonAsync(string destinationPath, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var payload = new
        {
            format = "MovieManager.CatalogExport",
            version = 1,
            exportedUtc = DateTime.UtcNow,
            movies = (await db.Movies.AsNoTracking().ToListAsync(ct)).Select(x => new { x.Id, x.TitleOriginal, x.TitleLocalized, x.ReleaseYear, x.ImdbId, x.TmdbId, x.WatchStatus, x.PersonalRating, x.PersonalNotes }).ToList(),
            series = (await db.TvSeries.AsNoTracking().ToListAsync(ct)).Select(x => new { x.Id, x.TitleOriginal, x.TitleLocalized, x.ReleaseYear, x.ImdbId, x.TmdbId, x.TvmazeId, x.WatchStatus }).ToList(),
            people = await db.People.AsNoTracking().Select(x => new { x.Id, x.Name, x.NameLocalized, x.ImdbId, x.TmdbId, x.BirthDate, x.DeathDate }).ToListAsync(ct),
            credits = await db.MovieCredits.AsNoTracking().Select(x => new { x.Id, x.MovieId, x.PersonId, x.CreditType, x.Job, x.Department, x.CharacterName, x.SortOrder }).ToListAsync(ct),
            movieFiles = await db.MovieFiles.AsNoTracking().Select(x => new { x.Id, x.MovieId, x.MovieVersionId, x.FilePath, x.SizeBytes, x.Resolution, x.VideoCodec, x.AudioCodec }).ToListAsync(ct),
            editions = await db.MovieVersions.AsNoTracking().Select(x => new { x.Id, x.MovieId, x.Label, x.Edition, x.RuntimeMinutes, x.Resolution, x.VideoCodec, x.DynamicRange, x.Notes }).ToListAsync(ct),
            storageUnits = await db.ArchiveStorageUnits.AsNoTracking().Select(x => new { x.Id, x.Code, x.Name, x.DeviceType, x.VolumeSerial, x.VolumeGuid, x.CapacityBytes, x.PhysicalLocation, x.Notes }).ToListAsync(ct),
            containers = await db.ArchiveContainers.AsNoTracking().Select(x => new { x.Id, x.StorageUnitId, x.ParentContainerId, x.ContainerType, x.Code, x.Label, x.Notes }).ToListAsync(ct),
            archiveLocations = await db.ArchiveItemLocations.AsNoTracking().Select(x => new { x.Id, x.InventoryNumber, x.MovieFileId, x.EpisodeFileId, x.StorageUnitId, x.ContainerId, x.SlotLabel, x.FolderPath, x.Notes }).ToListAsync(ct),
            filmJournal = (await db.FilmJournalEntries.AsNoTracking().ToListAsync(ct)).Select(x => new { x.Id, x.ProfileId, x.MovieId, x.WatchedAtUtc, x.Headline, x.ReviewText, x.PersonalRating, x.Tags, x.ContainsSpoilers }).ToList(),
            watchSchedules = await db.WatchSchedules.AsNoTracking().Select(x => new { x.Id, x.ProfileId, x.Title, x.CatalogType, x.CatalogItemId, x.PlannedStartUtc, x.DurationMinutes, x.Status, x.Notes }).ToListAsync(ct),
            preservationRecords = await db.MediaPreservationRecords.AsNoTracking().Select(x => new { x.Id, x.CatalogType, x.MediaFileId, x.FilePathAtCapture, x.SizeBytes, x.Sha256, x.CapturedUtc, x.Status }).ToListAsync(ct)
        };
        var options = new JsonSerializerOptions { WriteIndented = true };
        await using var stream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
        await JsonSerializer.SerializeAsync(stream, payload, options, ct);
    }

    public async Task<string> CreateFullBackupAsync(CancellationToken ct = default)
    {
        var profileId = MovieManager.Modules.Profiles.Services.ActiveProfileContext.Current?.Id;
        if (!await new GovernanceService().CanAsync(profileId, "Security", "Edit", ct)) throw new UnauthorizedAccessException("Administrator permission is required for backup creation.");
        return await new BackupService().CreateBackupAsync(null, ct);
    }
    public async Task VerifyBackupAsync(string path, CancellationToken ct = default)
    {
        var profileId = MovieManager.Modules.Profiles.Services.ActiveProfileContext.Current?.Id;
        if (!await new GovernanceService().CanAsync(profileId, "Security", "View", ct)) throw new UnauthorizedAccessException("Administrator permission is required to verify backups.");
        await new BackupService().VerifyAsync(path, null, ct);
    }
    public async Task RestoreBackupAsync(string path, CancellationToken ct = default)
    {
        var profileId = MovieManager.Modules.Profiles.Services.ActiveProfileContext.Current?.Id;
        if (!await new GovernanceService().CanAsync(profileId, "Security", "Edit", ct)) throw new UnauthorizedAccessException("Administrator permission is required to restore backups.");
        await new BackupService().RestoreAsync(path, null, true, true, ct);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Task EnsureArchiveEditPermissionAsync(CancellationToken ct) => EnsureModuleEditPermissionAsync("PersonalArchive", ct);

    private static async Task EnsureModuleEditPermissionAsync(string moduleKey, CancellationToken ct)
    {
        var profileId = MovieManager.Modules.Profiles.Services.ActiveProfileContext.Current?.Id;
        if (!await new GovernanceService().CanAsync(profileId, moduleKey, "Edit", ct))
            throw new UnauthorizedAccessException($"The active profile does not have edit permission for {moduleKey}.");
    }

    private static async Task EnsureProfileScopeAsync(int profileId, CancellationToken ct)
    {
        var activeId = MovieManager.Modules.Profiles.Services.ActiveProfileContext.Current?.Id;
        if (activeId == profileId) return;
        if (await new GovernanceService().CanAsync(activeId, "Profiles", "Edit", ct)) return;
        throw new UnauthorizedAccessException("Profiles can only view or edit their own private journal and watch schedule.");
    }
}
