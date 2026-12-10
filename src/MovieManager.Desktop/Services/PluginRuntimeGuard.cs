using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Desktop.Services;

public enum PluginRuntimeReadiness
{
    NotFound,
    Disabled,
    NotTrusted,
    SignatureInvalid,
    PublisherRevoked,
    PackageModified,
    SandboxUnavailable,
    Ready
}

public sealed record PluginRuntimeAssessment(
    string PluginId,
    PluginRuntimeReadiness Readiness,
    bool CanExecute,
    string Message,
    IReadOnlyList<string> RequestedPermissions,
    string PublisherFingerprint);

/// <summary>
/// Fail-closed execution gate for third-party plugins. A valid signature proves package
/// provenance, not safety. Until a Windows OS-enforced AppContainer/restricted-token backend
/// is implemented and verified, this guard deliberately refuses all plugin execution.
/// </summary>
public sealed class PluginRuntimeGuard
{
    public async Task<PluginRuntimeAssessment> AssessAsync(string pluginId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var plugin = await db.PluginRegistrations.AsNoTracking()
            .FirstOrDefaultAsync(x => x.PluginId == pluginId, ct);
        if (plugin is null) return Result(pluginId, PluginRuntimeReadiness.NotFound, "افزونه در فهرست نصب‌شده‌ها وجود ندارد.");
        if (!plugin.IsEnabled) return Result(pluginId, PluginRuntimeReadiness.Disabled, "افزونه غیرفعال است.", plugin.PublisherFingerprint);
        if (!plugin.IsTrusted) return Result(pluginId, PluginRuntimeReadiness.NotTrusted, "ناشر افزونه مورد اعتماد نیست.", plugin.PublisherFingerprint);
        if (!plugin.SignatureVerified || string.IsNullOrWhiteSpace(plugin.PublisherFingerprint))
            return Result(pluginId, PluginRuntimeReadiness.SignatureInvalid, "امضای ناشر معتبر نیست.", plugin.PublisherFingerprint);

        var publisher = await db.TrustedPluginPublishers.AsNoTracking().FirstOrDefaultAsync(x =>
            x.Fingerprint == plugin.PublisherFingerprint, ct);
        if (publisher is null || publisher.RevokedUtc is not null)
            return Result(pluginId, PluginRuntimeReadiness.PublisherRevoked, "اعتماد به ناشر ثبت نشده یا لغو شده است.", plugin.PublisherFingerprint);

        try
        {
            var binaryHash = await HashAsync(plugin.AssemblyPath, ct);
            var manifestHash = await HashAsync(plugin.ManifestPath, ct);
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(binaryHash), Convert.FromHexString(plugin.Sha256)) ||
                !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(manifestHash), Convert.FromHexString(plugin.ManifestSha256)))
                return Result(pluginId, PluginRuntimeReadiness.PackageModified, "فایل افزونه پس از بررسی تغییر کرده است.", plugin.PublisherFingerprint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return Result(pluginId, PluginRuntimeReadiness.PackageModified, "فایل‌های افزونه قابل اعتبارسنجی نیستند.", plugin.PublisherFingerprint);
        }

        var manifest = await new PluginCatalogService().GetManifestAsync(pluginId, ct);
        // This is intentionally fail-closed. The probe only checks prerequisites; it does not
        // create an AppContainer, apply ACLs, launch a host, or enforce a network policy.
        var sandbox = PluginSandboxEnvironment.Inspect();
        var detail = string.Join(" ", sandbox.MissingRequirements);
        var message = "امضا و اعتماد معتبر است، اما Sandbox ویندوز هنوز آماده و تأیید نشده؛ اجرای افزونه مسدود است. " + detail;
        return new PluginRuntimeAssessment(pluginId, PluginRuntimeReadiness.SandboxUnavailable, false,
            message, manifest.Permissions ?? [], plugin.PublisherFingerprint);
    }

    public async Task DemandExecutionAllowedAsync(string pluginId, CancellationToken ct = default)
    {
        var assessment = await AssessAsync(pluginId, ct);
        if (!assessment.CanExecute)
            throw new InvalidOperationException($"Plugin execution denied ({assessment.Readiness}): {assessment.Message}");
    }

    private static PluginRuntimeAssessment Result(string id, PluginRuntimeReadiness state, string message, string fingerprint = "") =>
        new(id, state, false, message, [], fingerprint);

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
    }
}
