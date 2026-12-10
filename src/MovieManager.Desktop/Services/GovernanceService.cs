using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Settings.Services;
using MovieManager.Modules.Profiles.Services;

namespace MovieManager.Desktop.Services;

public sealed class ProfileSecurityRow
{
    public int ProfileId { get; set; }
    public string DisplayName { get; set; } = "";
    public string Role { get; set; } = "Standard";
    public bool IsEnabled { get; set; } = true;
    public bool HasPin { get; set; }
}

public sealed class PermissionRow
{
    public string ModuleKey { get; set; } = "";
    public bool CanView { get; set; }
    public bool CanEdit { get; set; }
    public bool CanDelete { get; set; }
}

public sealed record MetadataAuditRow(long Id, string EntityType, string EntityKey, string FieldName,
    string? OldValueJson, string? NewValueJson, string SourceProvider, string ChangeType,
    string? Actor, DateTime ChangedUtc);
public sealed record SecurityEventRow(long Id, string? Profile, string EventType, string Description, DateTime CreatedUtc);

public sealed class GovernanceService
{
    private const int PinIterations = 240_000;
    private static readonly string[] Modules = ["Movies", "Series", "People", "Discover", "Statistics", "Collections", "CinemaArchive", "PersonalArchive", "Metadata", "Settings", "Profiles", "Security", "PersonalJournal", "CinemaPlanner", "DigitalPreservation", "SceneBookmarks"];

    public async Task<List<ProfileSecurityRow>> GetProfilesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var firstProfileId = await db.UserProfiles.OrderBy(x => x.Id).Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
        return await (from p in db.UserProfiles.AsNoTracking()
            join s in db.ProfileSecuritySettings.AsNoTracking() on p.Id equals s.ProfileId into settings
            from s in settings.DefaultIfEmpty()
            orderby p.DisplayName
            select new ProfileSecurityRow { ProfileId = p.Id, DisplayName = p.DisplayName,
                Role = s == null ? (p.Id == firstProfileId ? "Administrator" : "Standard") : s.Role,
                IsEnabled = s == null || s.IsEnabled, HasPin = s != null && s.PinHash != null }).ToListAsync(ct);
    }

    public async Task SaveProfileSecurityAsync(int profileId, string role, bool enabled, string? newPin, CancellationToken ct = default)
    {
        await EnsureAdministratorAsync(ct);
        if (role is not ("Administrator" or "Standard" or "ReadOnly")) throw new InvalidOperationException("Unsupported profile role.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var setting = await db.ProfileSecuritySettings.FirstOrDefaultAsync(x => x.ProfileId == profileId, ct);
        if (setting is null)
        {
            setting = new ProfileSecuritySetting { ProfileId = profileId };
            db.ProfileSecuritySettings.Add(setting);
        }
        if (profileId == ActiveProfileContext.Current?.Id && setting.Role == "Administrator" && (role != "Administrator" || !enabled))
            throw new InvalidOperationException("Switch to another Administrator profile before demoting or disabling the active Administrator.");
        if (setting.Role == "Administrator" && (role != "Administrator" || !enabled))
        {
            var otherAdmins = await db.ProfileSecuritySettings.CountAsync(x => x.ProfileId != profileId && x.Role == "Administrator" && x.IsEnabled, ct);
            if (otherAdmins == 0) throw new InvalidOperationException("At least one enabled Administrator profile must remain.");
        }
        setting.Role = role; setting.IsEnabled = enabled; setting.UpdatedUtc = DateTime.UtcNow;
        if (role != "Administrator")
        {
            var wildcard = await db.ProfilePermissions.Where(x => x.ProfileId == profileId && x.ModuleKey == "*").ToListAsync(ct);
            db.ProfilePermissions.RemoveRange(wildcard);
            var hasPermissions = await db.ProfilePermissions.AnyAsync(x => x.ProfileId == profileId, ct);
            if ((role == "Standard" || role == "ReadOnly") && !hasPermissions)
            {
                foreach (var module in new[] { "Movies", "Series", "People", "Discover", "Statistics", "Collections", "CinemaArchive", "PersonalArchive", "Profiles", "PersonalJournal", "CinemaPlanner", "DigitalPreservation", "SceneBookmarks" })
                    db.ProfilePermissions.Add(new ProfilePermission { ProfileId = profileId, ModuleKey = module, CanView = true, CanEdit = module is "PersonalJournal" or "CinemaPlanner" or "SceneBookmarks", CanDelete = false, UpdatedUtc = DateTime.UtcNow });
            }
        }
        else
        {
            var permissions = await db.ProfilePermissions.Where(x => x.ProfileId == profileId).ToListAsync(ct);
            db.ProfilePermissions.RemoveRange(permissions);
            db.ProfilePermissions.Add(new ProfilePermission { ProfileId = profileId, ModuleKey = "*", CanView = true, CanEdit = true, CanDelete = true, UpdatedUtc = DateTime.UtcNow });
        }
        if (!string.IsNullOrWhiteSpace(newPin))
        {
            if (newPin.Length < 4 || newPin.Length > 64) throw new InvalidOperationException("PIN/password must contain 4 to 64 characters.");
            var salt = RandomNumberGenerator.GetBytes(16);
            var hash = Rfc2898DeriveBytes.Pbkdf2(newPin, salt, PinIterations, HashAlgorithmName.SHA256, 32);
            setting.PinSalt = Convert.ToBase64String(salt); setting.PinHash = Convert.ToBase64String(hash);
        }
        await db.SaveChangesAsync(ct);
        await LogEventAsync(ActiveProfileContext.Current?.Id, "ProfileSecurityChanged", $"Security settings changed for profile {profileId}.", ct);
    }

    public async Task ClearPinAsync(int profileId, CancellationToken ct = default)
    {
        await EnsureAdministratorAsync(ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        var setting = await db.ProfileSecuritySettings.FirstOrDefaultAsync(x => x.ProfileId == profileId, ct);
        if (setting is null) return;
        setting.PinSalt = null; setting.PinHash = null; setting.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await LogEventAsync(ActiveProfileContext.Current?.Id, "ProfilePinCleared", "Profile PIN was cleared.", ct);
    }

    public async Task<bool> VerifyPinAsync(int profileId, string pin, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var setting = await db.ProfileSecuritySettings.AsNoTracking().FirstOrDefaultAsync(x => x.ProfileId == profileId, ct);
        if (setting?.PinHash is null || setting.PinSalt is null) return true;
        var expected = Convert.FromBase64String(setting.PinHash);
        var salt = Convert.FromBase64String(setting.PinSalt);
        var actual = Rfc2898DeriveBytes.Pbkdf2(pin, salt, PinIterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    public async Task<List<PermissionRow>> GetPermissionsAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var role = await db.ProfileSecuritySettings.Where(x => x.ProfileId == profileId).Select(x => x.Role).FirstOrDefaultAsync(ct);
        var stored = await db.ProfilePermissions.AsNoTracking().Where(x => x.ProfileId == profileId).ToListAsync(ct);
        if (role == "Administrator") return Modules.Select(x => new PermissionRow { ModuleKey = x, CanView = true, CanEdit = true, CanDelete = true }).ToList();
        return Modules.Select(module =>
        {
            var row = stored.FirstOrDefault(x => x.ModuleKey == module) ?? stored.FirstOrDefault(x => x.ModuleKey == "*");
            return new PermissionRow { ModuleKey = module, CanView = row?.CanView ?? false, CanEdit = row?.CanEdit ?? false, CanDelete = row?.CanDelete ?? false };
        }).ToList();
    }

    public async Task SavePermissionsAsync(int profileId, IEnumerable<PermissionRow> permissions, CancellationToken ct = default)
    {
        await EnsureAdministratorAsync(ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        var role = await db.ProfileSecuritySettings.Where(x => x.ProfileId == profileId).Select(x => x.Role).FirstOrDefaultAsync(ct);
        if (role == "Administrator") throw new InvalidOperationException("Administrator permissions are always unrestricted.");
        var existing = await db.ProfilePermissions.Where(x => x.ProfileId == profileId).ToListAsync(ct);
        var submitted = permissions.ToList();
        var submittedKeys = submitted.Select(x => x.ModuleKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        db.ProfilePermissions.RemoveRange(existing.Where(x => !submittedKeys.Contains(x.ModuleKey)));
        foreach (var p in submitted)
        {
            if (p.CanDelete) p.CanEdit = true;
            if (p.CanEdit) p.CanView = true;
            var row = existing.FirstOrDefault(x => string.Equals(x.ModuleKey, p.ModuleKey, StringComparison.OrdinalIgnoreCase));
            if (row is null)
            {
                row = new ProfilePermission { ProfileId = profileId, ModuleKey = p.ModuleKey };
                db.ProfilePermissions.Add(row);
            }
            row.CanView = p.CanView; row.CanEdit = p.CanEdit; row.CanDelete = p.CanDelete; row.UpdatedUtc = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        await LogEventAsync(ActiveProfileContext.Current?.Id, "PermissionsChanged", "Profile module permissions were updated.", ct);
    }

    public async Task<bool> CanAsync(int? profileId, string module, string action = "View", CancellationToken ct = default)
    {
        if (profileId is null) return false;
        await using var db = DatabaseBootstrapper.CreateContext();
        var setting = await db.ProfileSecuritySettings.AsNoTracking().FirstOrDefaultAsync(x => x.ProfileId == profileId, ct);
        if (setting is null || !setting.IsEnabled) return false;
        if (setting.Role == "Administrator") return true;
        if (setting.Role == "ReadOnly" && action != "View") return false;
        var permission = await db.ProfilePermissions.AsNoTracking().FirstOrDefaultAsync(x => x.ProfileId == profileId && (x.ModuleKey == module || x.ModuleKey == "*"), ct);
        if (permission is null) return false;
        return action switch { "Edit" => permission.CanEdit, "Delete" => permission.CanDelete, _ => permission.CanView };
    }

    public async Task<List<MetadataAuditRow>> GetAuditAsync(string? entityType = null, int take = 500, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        // Apply filters to mapped EF entities before projecting into the record DTO.
        // Filtering on the projected positional record can fail translation on SQLite/EF
        // and surface the raw LINQ expression in the WPF view.
        var auditEntries = db.MetadataChangeLogs.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(entityType))
            auditEntries = auditEntries.Where(a => a.CatalogType == entityType);

        var query = from a in auditEntries
                    join p in db.UserProfiles.AsNoTracking() on a.ActorProfileId equals p.Id into actors
                    from p in actors.DefaultIfEmpty()
                    orderby a.ChangedUtc descending
                    select new MetadataAuditRow(a.Id, a.CatalogType, a.CatalogItemId.ToString(), a.FieldName, a.OldValue,
                        a.NewValue, a.SourceProvider, a.ChangeType, p == null ? null : p.DisplayName, a.ChangedUtc);
        return await query.Take(Math.Clamp(take, 1, 5000)).ToListAsync(ct);
    }


    public async Task RestoreAuditValueAsync(long auditId, CancellationToken ct = default)
    {
        await EnsureAdministratorAsync(ct);
        await using var db = DatabaseBootstrapper.CreateContext();
        var audit = await db.MetadataChangeLogs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == auditId, ct)
            ?? throw new InvalidOperationException("Audit entry was not found.");
        if (audit.ChangeType == "Delete") throw new InvalidOperationException("A deleted entity cannot be recreated from a single-field audit entry.");
        var entityType = db.Model.GetEntityTypes().FirstOrDefault(x => x.ClrType.Name == audit.CatalogType)
            ?? throw new InvalidOperationException("Audited entity type is no longer available.");
        var property = entityType.FindProperty(audit.FieldName)
            ?? throw new InvalidOperationException("Audited field is no longer available.");
        var entity = db.Find(entityType.ClrType, new object?[] { audit.CatalogItemId })
            ?? throw new InvalidOperationException("The catalog record no longer exists.");
        var oldValue = DeserializeAuditValue(audit.OldValue, property.ClrType);
        db.Entry(entity).Property(audit.FieldName).CurrentValue = oldValue;
        var previousSource = AuditActorContext.SourceProvider;
        AuditActorContext.SourceProvider = "AuditRestore";
        try { await db.SaveChangesAsync(ct); }
        finally { AuditActorContext.SourceProvider = previousSource; }
        await LogEventAsync(ActiveProfileContext.Current?.Id, "MetadataValueRestored", $"Restored {audit.CatalogType} {audit.CatalogItemId}.{audit.FieldName} from audit entry {auditId}.", ct);
    }

    public async Task LogEventAsync(int? profileId, string eventType, string description, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        db.SecurityEvents.Add(new SecurityEvent { ProfileId = profileId, EventType = eventType, Description = description, CreatedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<SecurityEventRow>> GetSecurityEventsAsync(int take = 300, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await (from e in db.SecurityEvents.AsNoTracking()
            join p in db.UserProfiles.AsNoTracking() on e.ProfileId equals p.Id into profiles
            from p in profiles.DefaultIfEmpty()
            orderby e.CreatedUtc descending
            select new SecurityEventRow(e.Id, p == null ? null : p.DisplayName, e.EventType, e.Description, e.CreatedUtc))
            .Take(Math.Clamp(take, 1, 2000)).ToListAsync(ct);
    }

    public async Task<string> CreateBackupAsync(string password, CancellationToken ct = default)
    {
        await EnsureAdministratorAsync(ct);
        if (string.IsNullOrWhiteSpace(password)) throw new InvalidOperationException("A backup password is required for encrypted backups.");
        return await new BackupService().CreateBackupAsync(password, ct);
    }

    public async Task VerifyBackupAsync(string path, string password, CancellationToken ct = default)
    {
        await EnsureAdministratorAsync(ct);
        await new BackupService().VerifyAsync(path, password, ct);
    }

    public async Task RestoreBackupAsync(string path, string password, CancellationToken ct = default)
    {
        await EnsureAdministratorAsync(ct);
        await new BackupService().RestoreAsync(path, password, true, true, ct);
    }

    private static object? DeserializeAuditValue(string? storedValue, Type targetType)
    {
        if (storedValue is null) return null;
        try { return JsonSerializer.Deserialize(storedValue, targetType); }
        catch (JsonException)
        {
            var effectiveType = Nullable.GetUnderlyingType(targetType) ?? targetType;
            if (effectiveType == typeof(string)) return storedValue;
            if (effectiveType.IsEnum) return Enum.Parse(effectiveType, storedValue, ignoreCase: true);
            return Convert.ChangeType(storedValue, effectiveType, System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    private static async Task EnsureAdministratorAsync(CancellationToken ct)
    {
        var activeId = ActiveProfileContext.Current?.Id ?? throw new UnauthorizedAccessException("Select an active profile first.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var setting = await db.ProfileSecuritySettings.AsNoTracking().FirstOrDefaultAsync(x => x.ProfileId == activeId, ct);
        if (setting is null || !setting.IsEnabled || setting.Role != "Administrator")
            throw new UnauthorizedAccessException("Only an enabled Administrator profile can change security settings or restore backups.");
    }
}
