using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Sync.Services;

public sealed record ApiCredentialSummary(long Id, int ProfileId, string Name, string Permissions, DateTime CreatedUtc, DateTime? LastUsedUtc);
public sealed record CreatedApiCredential(ApiCredentialSummary Credential, string PlainTextToken);

/// <summary>Secure credential lifecycle for the authenticated sync API. Plain tokens are shown only once.</summary>
public sealed class ApiCredentialService
{
    public async Task<CreatedApiCredential> CreateAsync(int profileId, string name,
        IEnumerable<string> permissions, CancellationToken ct = default)
    {
        if (profileId <= 0) throw new ArgumentOutOfRangeException(nameof(profileId));
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80) throw new ArgumentException("Invalid credential name.");
        var allowed = new HashSet<string>(["read", "sync:pull", "sync:push", "sync:admin"], StringComparer.OrdinalIgnoreCase);
        var selected = permissions.Where(allowed.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (selected.Length == 0) throw new ArgumentException("At least one supported permission is required.");
        var tokenBytes = RandomNumberGenerator.GetBytes(32);
        var token = Convert.ToBase64String(tokenBytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        CryptographicOperations.ZeroMemory(tokenBytes);
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.UserProfiles.AnyAsync(x => x.Id == profileId, ct))
            throw new KeyNotFoundException("Profile was not found.");
        var row = new ApiClientCredential
        {
            ProfileId = profileId, Name = name.Trim(), TokenHash = hash,
            PermissionsJson = JsonSerializer.Serialize(selected), CreatedUtc = DateTime.UtcNow
        };
        db.ApiClientCredentials.Add(row);
        await db.SaveChangesAsync(ct);
        return new CreatedApiCredential(ToSummary(row), token);
    }

    public async Task<ApiCredentialSummary?> ValidateAsync(string token, string requiredPermission,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 256) return null;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        await using var db = DatabaseBootstrapper.CreateContext();
        var rows = await db.ApiClientCredentials.Where(x => x.RevokedUtc == null).ToListAsync(ct);
        foreach (var row in rows)
        {
            var stored = Encoding.ASCII.GetBytes(row.TokenHash);
            var supplied = Encoding.ASCII.GetBytes(hash);
            if (stored.Length != supplied.Length || !CryptographicOperations.FixedTimeEquals(stored, supplied)) continue;
            string[] permissions;
            try { permissions = JsonSerializer.Deserialize<string[]>(row.PermissionsJson) ?? []; }
            catch (JsonException) { return null; }
            if (!permissions.Contains(requiredPermission, StringComparer.OrdinalIgnoreCase)) return null;
            row.LastUsedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return ToSummary(row);
        }
        return null;
    }

    public async Task RevokeAsync(long credentialId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var row = await db.ApiClientCredentials.FirstOrDefaultAsync(x => x.Id == credentialId, ct);
        if (row is not null) { row.RevokedUtc = DateTime.UtcNow; await db.SaveChangesAsync(ct); }
    }

    public async Task<IReadOnlyList<ApiCredentialSummary>> ListAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var rows = await db.ApiClientCredentials.AsNoTracking().Where(x => x.ProfileId == profileId)
            .OrderByDescending(x => x.CreatedUtc).ToListAsync(ct);
        return rows.Select(ToSummary).ToList();
    }

    private static ApiCredentialSummary ToSummary(ApiClientCredential row) =>
        new(row.Id, row.ProfileId, row.Name, row.PermissionsJson, row.CreatedUtc, row.LastUsedUtc);
}
