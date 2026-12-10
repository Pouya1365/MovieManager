using Microsoft.EntityFrameworkCore;
using System.Text.Json.Nodes;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Sync;

namespace MovieManager.Modules.Profiles.Services;

public sealed class ProfileManagementService
{
    public async Task<IReadOnlyList<UserProfile>> GetProfilesAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.UserProfiles.AsNoTracking().OrderBy(x => x.DisplayName).ToListAsync(ct);
    }

    public async Task<UserProfile> SaveProfileAsync(UserProfile profile, CancellationToken ct = default)
    {
        var name = profile.DisplayName.Trim();
        if (name.Length == 0) throw new InvalidOperationException("Profile name is required.");
        await using var db = DatabaseBootstrapper.CreateContext();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var activeId = ActiveProfileContext.Current?.Id;
        var activeRole = activeId.HasValue ? await db.ProfileSecuritySettings.Where(x => x.ProfileId == activeId.Value && x.IsEnabled).Select(x => x.Role).FirstOrDefaultAsync(ct) : null;
        var isAdmin = activeRole == "Administrator";
        if (profile.Id == 0 && !isAdmin) throw new UnauthorizedAccessException("Only an Administrator can create profiles.");
        if (profile.Id > 0 && profile.Id != activeId && !isAdmin) throw new UnauthorizedAccessException("You can only edit your own profile.");
        UserProfile entity;
        if (profile.Id == 0)
        {
            entity = new UserProfile { CreatedUtc = DateTime.UtcNow };
            db.UserProfiles.Add(entity);
            await db.SaveChangesAsync(ct);
            db.ProfileSecuritySettings.Add(new ProfileSecuritySetting { ProfileId = entity.Id, Role = "Standard", IsEnabled = true });
            foreach (var module in new[] { "Movies", "Series", "People", "Discover", "Statistics", "Collections", "CinemaArchive", "PersonalArchive", "Profiles", "PersonalJournal", "CinemaPlanner", "DigitalPreservation", "SceneBookmarks" })
                db.ProfilePermissions.Add(new ProfilePermission { ProfileId = entity.Id, ModuleKey = module, CanView = true, CanEdit = module is "PersonalJournal" or "CinemaPlanner" or "SceneBookmarks", CanDelete = false, UpdatedUtc = DateTime.UtcNow });
        }
        else
        {
            entity = await db.UserProfiles.FirstOrDefaultAsync(x => x.Id == profile.Id, ct)
                ?? throw new InvalidOperationException("Profile was not found.");
        }
        entity.DisplayName = name;
        entity.AvatarPath = profile.AvatarPath;
        entity.PreferredLanguage = profile.PreferredLanguage;
        entity.PreferredTheme = profile.PreferredTheme;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return entity;
    }

    public async Task<string> GetSyncIdentityAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.UserProfiles.Where(x => x.Id == profileId)
            .Select(x => x.SyncKey).FirstOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException("Profile was not found.");
    }

    /// <summary>
    /// Links a local profile to an existing profile identity from a trusted paired device.
    /// Only administrators may change this identity.
    /// </summary>
    public async Task LinkSyncIdentityAsync(int profileId, string syncKey, CancellationToken ct = default)
    {
        if (!Guid.TryParse(syncKey, out var parsed))
            throw new ArgumentException("Sync identity must be a GUID.", nameof(syncKey));
        await using var db = DatabaseBootstrapper.CreateContext();
        var activeId = ActiveProfileContext.Current?.Id;
        var role = activeId.HasValue
            ? await db.ProfileSecuritySettings.Where(x => x.ProfileId == activeId.Value && x.IsEnabled)
                .Select(x => x.Role).FirstOrDefaultAsync(ct)
            : null;
        if (role != "Administrator")
            throw new UnauthorizedAccessException("Only an Administrator can link profile sync identities.");
        var profile = await db.UserProfiles.FirstOrDefaultAsync(x => x.Id == profileId, ct)
            ?? throw new KeyNotFoundException("Profile was not found.");
        var normalized = parsed.ToString("N");
        if (await db.UserProfiles.AnyAsync(x => x.Id != profileId && x.SyncKey == normalized, ct))
            throw new InvalidOperationException("This sync identity is already linked to another local profile.");
        var previousKey = profile.SyncKey;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!string.Equals(previousKey, normalized, StringComparison.Ordinal))
        {
            var pending = await db.DeviceSyncChanges.Where(x => x.State == "Pending" &&
                (x.EntityType == "ProfileFavorite" || x.EntityType == "ProfileCatalogWatchState" ||
                 x.EntityType == "WatchSchedule" || x.EntityType == "WatchHistory")).ToListAsync(ct);
            foreach (var row in pending)
            {
                var node = JsonNode.Parse(row.PayloadJson) as JsonObject;
                if (node is null || !string.Equals(node["profileSyncKey"]?.GetValue<string>(), previousKey, StringComparison.Ordinal))
                    continue;
                node["profileSyncKey"] = normalized;
                if (row.EntityKey.StartsWith(previousKey + "|", StringComparison.Ordinal))
                    row.EntityKey = normalized + row.EntityKey[previousKey.Length..];
                row.PayloadJson = node.ToJsonString();
            }
        }
        profile.SyncKey = normalized;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task DeleteProfileAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var activeId = ActiveProfileContext.Current?.Id;
        var activeRole = activeId.HasValue ? await db.ProfileSecuritySettings.Where(x => x.ProfileId == activeId.Value && x.IsEnabled).Select(x => x.Role).FirstOrDefaultAsync(ct) : null;
        if (activeRole != "Administrator") throw new UnauthorizedAccessException("Only an Administrator can delete profiles.");
        var profile = await db.UserProfiles.FirstOrDefaultAsync(x => x.Id == profileId, ct)
            ?? throw new InvalidOperationException("Profile was not found.");
        if (await db.UserProfiles.CountAsync(ct) <= 1)
            throw new InvalidOperationException("At least one profile must remain.");
        if (ActiveProfileContext.Current?.Id == profileId)
            throw new InvalidOperationException("Switch to another profile before deleting this profile.");
        var security = await db.ProfileSecuritySettings.FirstOrDefaultAsync(x => x.ProfileId == profileId, ct);
        if (security?.Role == "Administrator" && security.IsEnabled &&
            await db.ProfileSecuritySettings.CountAsync(x => x.Role == "Administrator" && x.IsEnabled, ct) <= 1)
            throw new InvalidOperationException("The last enabled Administrator profile cannot be deleted.");
        db.ProfileFavorites.RemoveRange(db.ProfileFavorites.Where(x => x.ProfileId == profileId));
        db.WatchHistory.RemoveRange(db.WatchHistory.Where(x => x.ProfileId == profileId));
        db.MovieCollections.RemoveRange(db.MovieCollections.Where(x => x.OwnerProfileId == profileId));
        db.UserProfiles.Remove(profile);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<ProfileFavorite>> GetFavoritesAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.ProfileFavorites.AsNoTracking().Where(x => x.ProfileId == profileId)
            .OrderBy(x => x.FavoriteType).ThenBy(x => x.Value).ToListAsync(ct);
    }

    public async Task AddFavoriteAsync(int profileId, string type, string value, CancellationToken ct = default)
    {
        value = value.Trim();
        type = type.Trim();
        if (value.Length == 0) throw new InvalidOperationException("Favorite value is required.");
        if (!new[] { "Genre", "Actor", "Director", "Movie" }.Contains(type, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unsupported favorite type.");

        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.UserProfiles.AnyAsync(x => x.Id == profileId, ct))
            throw new InvalidOperationException("Profile was not found.");

        var normalizedType = type[..1].ToUpperInvariant() + type[1..].ToLowerInvariant();
        var exists = await db.ProfileFavorites.AnyAsync(x =>
            x.ProfileId == profileId && x.FavoriteType == normalizedType && x.Value.ToLower() == value.ToLower(), ct);
        if (exists) return;

        int? targetId = null;
        if ((normalizedType == "Actor" || normalizedType == "Director" || normalizedType == "Movie") &&
            int.TryParse(value, out var id))
            targetId = id;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var favorite = new ProfileFavorite
        {
            ProfileId = profileId,
            FavoriteType = normalizedType,
            Value = value,
            TargetId = targetId
        };
        db.ProfileFavorites.Add(favorite);
        await db.SaveChangesAsync(ct);
        var profileSyncKey = await db.UserProfiles.Where(x => x.Id == profileId)
            .Select(x => x.SyncKey).FirstAsync(ct);
        var payload = new ProfileFavoriteSyncPayload(profileSyncKey, normalizedType, value, favorite.CreatedUtc);
        await SyncDomainJournal.RecordAsync(db, "ProfileFavorite",
            SyncDomainJournal.FavoriteKey(profileSyncKey, normalizedType, value), "Upsert", payload, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task RemoveFavoriteAsync(int favoriteId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var favorite = await db.ProfileFavorites.FirstOrDefaultAsync(x => x.Id == favoriteId, ct);
        if (favorite is null) return;
        var profileSyncKey = await db.UserProfiles.Where(x => x.Id == favorite.ProfileId)
            .Select(x => x.SyncKey).FirstAsync(ct);
        var payload = new ProfileFavoriteSyncPayload(profileSyncKey, favorite.FavoriteType,
            favorite.Value, favorite.CreatedUtc);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await SyncDomainJournal.RecordAsync(db, "ProfileFavorite",
            SyncDomainJournal.FavoriteKey(profileSyncKey, favorite.FavoriteType, favorite.Value),
            "Delete", payload, ct);
        db.ProfileFavorites.Remove(favorite);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
