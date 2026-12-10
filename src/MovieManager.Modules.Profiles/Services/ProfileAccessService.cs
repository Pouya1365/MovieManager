using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Profiles.Services;

public sealed class ProfileAccessService
{
    private const int Iterations = 240_000;
    public async Task<bool> IsEnabledAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var setting = await db.ProfileSecuritySettings.AsNoTracking().FirstOrDefaultAsync(x => x.ProfileId == profileId, ct);
        return setting is null || setting.IsEnabled;
    }
    public async Task<bool> IsAdministratorAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.ProfileSecuritySettings.AsNoTracking().AnyAsync(x => x.ProfileId == profileId && x.Role == "Administrator" && x.IsEnabled, ct);
    }
    public async Task<bool> HasPinAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.ProfileSecuritySettings.AsNoTracking().AnyAsync(x => x.ProfileId == profileId && x.PinHash != null && x.PinSalt != null, ct);
    }
    public async Task<bool> VerifyPinAsync(int profileId, string pin, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var setting = await db.ProfileSecuritySettings.AsNoTracking().FirstOrDefaultAsync(x => x.ProfileId == profileId, ct);
        if (setting?.PinHash is null || setting.PinSalt is null) return true;
        var expected = Convert.FromBase64String(setting.PinHash);
        var actual = Rfc2898DeriveBytes.Pbkdf2(pin, Convert.FromBase64String(setting.PinSalt), Iterations, HashAlgorithmName.SHA256, expected.Length);
        var valid = CryptographicOperations.FixedTimeEquals(actual, expected);
        if (!valid)
        {
            db.SecurityEvents.Add(new MovieManager.Core.Entities.SecurityEvent { ProfileId = profileId, EventType = "ProfilePinFailed", Description = "A profile unlock attempt failed.", CreatedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync(ct);
        }
        return valid;
    }
}
