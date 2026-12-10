using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Desktop.Services;

public sealed record PluginManifest(
    string Id, string Name, string Version, string EntryAssembly, string? Description,
    string[]? Permissions = null, string? Publisher = null);

public sealed record PluginCatalogItem(
    string Id, string Name, string Version, string ManifestPath, string AssemblyPath,
    string Sha256, bool IsEnabled, bool IsTrusted, string PublisherFingerprint, bool SignatureVerified);

public sealed record PluginInstallResult(string PluginId, string DisplayName, string Version, string Sha256, IReadOnlyList<string> Permissions, string PublisherFingerprint, bool SignatureVerified);
public sealed record PluginSignatureInfo(string Publisher, string Fingerprint, bool SignatureValid, bool PublisherTrusted, string Algorithm);
public sealed record PluginPackageSignature(int SchemaVersion, string Algorithm, string Publisher, string PublicKeyPem, string SignatureBase64);

/// <summary>
/// Safe plugin package intake and catalog management. This service deliberately does not load
/// or execute plugin assemblies. Trust is a user decision and is revoked whenever bytes change.
/// </summary>
public sealed class PluginCatalogService
{
    private const int MaxPackageEntries = 2_000;
    private const long MaxPackageBytes = 100L * 1024 * 1024;
    private const long MaxExpandedBytes = 500L * 1024 * 1024;
    private const long MaxManifestBytes = 128 * 1024;
    private static readonly Regex PluginIdPattern = new("^[A-Za-z0-9][A-Za-z0-9._-]{1,79}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> AllowedPermissions = new(StringComparer.OrdinalIgnoreCase)
    {
        "catalog.read", "catalog.write", "metadata.read", "metadata.write", "playback.control",
        "notifications", "network.outbound", "storage.read"
    };

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string PluginDirectory => Path.Combine(DatabaseBootstrapper.DataDirectory, "Plugins");

    public async Task<IReadOnlyList<PluginCatalogItem>> DiscoverAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(PluginDirectory);
        var discovered = new List<PluginCatalogItem>();
        var pluginEnumeration = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var manifestPath in Directory.EnumerateFiles(PluginDirectory, "plugin.json", pluginEnumeration).Take(500))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var manifest = await ReadAndValidateManifestAsync(manifestPath, ct);
                var baseDir = Path.GetDirectoryName(manifestPath)!;
                var assemblyPath = ResolveContainedPath(baseDir, manifest.EntryAssembly);
                if (!File.Exists(assemblyPath)) continue;
                var hash = await ComputeSha256Async(assemblyPath, ct);
                var signature = await VerifyInstalledSignatureAsync(Path.GetDirectoryName(manifestPath)!, ct);
                discovered.Add(new PluginCatalogItem(manifest.Id, manifest.Name, manifest.Version, manifestPath, assemblyPath, hash, false, false, signature?.Fingerprint ?? "", signature is not null));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException or NotSupportedException or CryptographicException) { }
        }

        discovered = discovered.GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToList();
        await using var db = DatabaseBootstrapper.CreateContext();
        foreach (var item in discovered)
        {
            var manifestHash = await ComputeSha256Async(item.ManifestPath, ct);
            var row = await db.PluginRegistrations.FirstOrDefaultAsync(x => x.PluginId == item.Id, ct);
            if (row is null)
                db.PluginRegistrations.Add(new PluginRegistration { PluginId = item.Id, DisplayName = item.Name, Version = item.Version, ManifestPath = item.ManifestPath, AssemblyPath = item.AssemblyPath, Sha256 = item.Sha256, ManifestSha256 = manifestHash, PublisherFingerprint = item.PublisherFingerprint, SignatureVerified = item.SignatureVerified, IsEnabled = false, IsTrusted = false });
            else
            {
                var binaryChanged = !string.Equals(row.Sha256, item.Sha256, StringComparison.OrdinalIgnoreCase);
                var manifestChanged = !string.Equals(row.ManifestSha256, manifestHash, StringComparison.OrdinalIgnoreCase);
                row.DisplayName = item.Name; row.Version = item.Version; row.ManifestPath = item.ManifestPath;
                row.AssemblyPath = item.AssemblyPath; row.Sha256 = item.Sha256; row.ManifestSha256 = manifestHash;
                if (binaryChanged || manifestChanged || !item.SignatureVerified ||
                    !string.Equals(row.PublisherFingerprint, item.PublisherFingerprint, StringComparison.OrdinalIgnoreCase))
                { row.IsTrusted = false; row.IsEnabled = false; }
                row.SignatureVerified = item.SignatureVerified;
                row.PublisherFingerprint = item.PublisherFingerprint;
            }
        }
        var discoveredIds = discovered.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var registered = await db.PluginRegistrations.ToListAsync(ct);
        foreach (var row in registered.Where(x => !discoveredIds.Contains(x.PluginId)))
        {
            // Missing, malformed or tampered packages must never retain a previous trust decision.
            row.IsTrusted = false; row.IsEnabled = false; row.SignatureVerified = false; row.PublisherFingerprint = "";
        }
        await db.SaveChangesAsync(ct);
        var rows = await db.PluginRegistrations.AsNoTracking().OrderBy(x => x.DisplayName).ToListAsync(ct);
        return rows.Select(x => new PluginCatalogItem(x.PluginId, x.DisplayName, x.Version, x.ManifestPath, x.AssemblyPath, x.Sha256, x.IsEnabled, x.IsTrusted, x.PublisherFingerprint, x.SignatureVerified)).ToList();
    }

    public async Task<PluginInstallResult> InstallPackageAsync(string packagePath, CancellationToken ct = default)
    {
        var packageInfo = new FileInfo(packagePath);
        if (!packageInfo.Exists) throw new FileNotFoundException("Plugin package was not found.", packagePath);
        if (packageInfo.Length <= 0 || packageInfo.Length > MaxPackageBytes)
            throw new InvalidDataException("Plugin package size is outside the permitted limit (1 byte to 100 MB).");

        Directory.CreateDirectory(PluginDirectory);
        var stagingRoot = Path.Combine(PluginDirectory, ".staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingRoot);
        string? backupPath = null;
        try
        {
            await using (var file = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false))
            {
                if (archive.Entries.Count is 0 or > MaxPackageEntries)
                    throw new InvalidDataException($"Plugin package must contain between 1 and {MaxPackageEntries} files.");

                long expanded = 0;
                foreach (var entry in archive.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    ValidateArchiveEntry(entry);
                    expanded = checked(expanded + entry.Length);
                    if (expanded > MaxExpandedBytes) throw new InvalidDataException("Plugin package expands beyond the 500 MB safety limit.");
                    if (entry.Length > 100L * 1024 * 1024) throw new InvalidDataException("A plugin package entry exceeds the 100 MB per-file limit.");
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    var destination = ResolveContainedPath(stagingRoot, entry.FullName);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    await using var input = entry.Open();
                    await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    await input.CopyToAsync(output, ct);
                }
            }

            var manifestPath = Path.Combine(stagingRoot, "plugin.json");
            var manifest = await ReadAndValidateManifestAsync(manifestPath, ct);
            var assemblyPath = ResolveContainedPath(stagingRoot, manifest.EntryAssembly);
            if (!File.Exists(assemblyPath) || !string.Equals(Path.GetExtension(assemblyPath), ".dll", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The manifest entryAssembly must reference an existing DLL inside the package.");
            var signature = await VerifyInstalledSignatureAsync(stagingRoot, ct)
                ?? throw new InvalidDataException("Plugin package is unsigned or its publisher signature is invalid. A plugin.signature.json file signed with RSA-PSS-SHA256 is required.");
            var hash = await ComputeSha256Async(assemblyPath, ct);
            var targetDirectory = Path.Combine(PluginDirectory, manifest.Id);
            if (Directory.Exists(targetDirectory))
            {
                backupPath = targetDirectory + ".backup-" + Guid.NewGuid().ToString("N");
                Directory.Move(targetDirectory, backupPath);
            }
            try
            {
                Directory.Move(stagingRoot, targetDirectory);
                stagingRoot = string.Empty;
            }
            catch
            {
                if (backupPath is not null && Directory.Exists(backupPath) && !Directory.Exists(targetDirectory))
                    Directory.Move(backupPath, targetDirectory);
                throw;
            }

            try
            {
                var installedManifest = Path.Combine(targetDirectory, "plugin.json");
                var installedAssembly = ResolveContainedPath(targetDirectory, manifest.EntryAssembly);
                await using var db = DatabaseBootstrapper.CreateContext();
                var row = await db.PluginRegistrations.FirstOrDefaultAsync(x => x.PluginId == manifest.Id, ct);
                if (row is null)
                {
                    row = new PluginRegistration { PluginId = manifest.Id };
                    db.PluginRegistrations.Add(row);
                }
                row.DisplayName = manifest.Name;
                row.Version = manifest.Version;
                row.ManifestPath = installedManifest;
                row.AssemblyPath = installedAssembly;
                row.Sha256 = hash;
                row.ManifestSha256 = await ComputeSha256Async(installedManifest, ct);
                row.PublisherFingerprint = signature.Fingerprint;
                row.SignatureVerified = true;
                // Installing/replacing never grants trust or enables execution.
                row.IsTrusted = false;
                row.IsEnabled = false;
                await db.SaveChangesAsync(ct);
                if (backupPath is not null) TryDeleteDirectory(backupPath);
                return new PluginInstallResult(manifest.Id, manifest.Name, manifest.Version, hash, manifest.Permissions ?? [], signature.Fingerprint, true);
            }
            catch
            {
                TryDeleteDirectory(targetDirectory);
                if (backupPath is not null && Directory.Exists(backupPath)) Directory.Move(backupPath, targetDirectory);
                throw;
            }
        }
        finally
        {
            if (!string.IsNullOrEmpty(stagingRoot)) TryDeleteDirectory(stagingRoot);
        }
    }

    public async Task UninstallAsync(string pluginId, CancellationToken ct = default)
    {
        if (!PluginIdPattern.IsMatch(pluginId)) throw new InvalidDataException("Plugin identifier is invalid.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var plugin = await db.PluginRegistrations.FirstOrDefaultAsync(x => x.PluginId == pluginId, ct)
            ?? throw new InvalidOperationException("Plugin was not found in the catalog.");
        plugin.IsEnabled = false;
        plugin.IsTrusted = false;
        await db.SaveChangesAsync(ct);

        var targetDirectory = Path.GetFullPath(Path.Combine(PluginDirectory, pluginId));
        var root = Path.GetFullPath(PluginDirectory) + Path.DirectorySeparatorChar;
        if (!targetDirectory.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Refusing to remove a path outside the plugin directory.");
        if (Directory.Exists(targetDirectory)) Directory.Delete(targetDirectory, recursive: true);
        db.PluginRegistrations.Remove(plugin);
        await db.SaveChangesAsync(ct);
    }

    public async Task<PluginManifest> GetManifestAsync(string pluginId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var plugin = await db.PluginRegistrations.AsNoTracking().FirstOrDefaultAsync(x => x.PluginId == pluginId, ct)
            ?? throw new InvalidOperationException("Plugin was not discovered.");
        return await ReadAndValidateManifestAsync(plugin.ManifestPath, ct);
    }

    public async Task SetTrustAsync(string pluginId, bool trusted, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var plugin = await db.PluginRegistrations.FirstOrDefaultAsync(x => x.PluginId == pluginId, ct)
            ?? throw new InvalidOperationException("Plugin was not discovered.");
        if (trusted)
        {
            if (!plugin.SignatureVerified || string.IsNullOrWhiteSpace(plugin.PublisherFingerprint))
                throw new InvalidOperationException("Only a package with a valid publisher signature can be trusted. Install a signed package first.");
            var publisher = await db.TrustedPluginPublishers.AsNoTracking().FirstOrDefaultAsync(x =>
                x.Fingerprint == plugin.PublisherFingerprint && x.RevokedUtc == null, ct);
            if (publisher is null)
                throw new InvalidOperationException("The publisher is not trusted on this device. Review and explicitly trust the publisher fingerprint first.");
            var verifiedSignature = await VerifyInstalledSignatureAsync(Path.GetDirectoryName(plugin.ManifestPath)!, ct);
            if (verifiedSignature is null || !string.Equals(verifiedSignature.Fingerprint, plugin.PublisherFingerprint, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Publisher signature changed or is no longer valid. Scan the plugin folder again before trusting it.");
            var actualHash = await ComputeSha256Async(plugin.AssemblyPath, ct);
            var actualManifestHash = await ComputeSha256Async(plugin.ManifestPath, ct);
            if (!string.Equals(actualHash, plugin.Sha256, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(actualManifestHash, plugin.ManifestSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Plugin binary or manifest changed after discovery. Scan the folder again and review both hashes before trusting it.");
        }
        plugin.IsTrusted = trusted;
        if (!trusted) plugin.IsEnabled = false;
        await db.SaveChangesAsync(ct);
    }

    public async Task<PluginSignatureInfo> GetSignatureInfoAsync(string pluginId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var plugin = await db.PluginRegistrations.AsNoTracking().FirstOrDefaultAsync(x => x.PluginId == pluginId, ct)
            ?? throw new InvalidOperationException("Plugin was not discovered.");
        var signature = await VerifyInstalledSignatureAsync(Path.GetDirectoryName(plugin.ManifestPath)!, ct)
            ?? throw new InvalidDataException("Publisher signature is missing or invalid.");
        var trusted = await db.TrustedPluginPublishers.AnyAsync(x => x.Fingerprint == signature.Fingerprint && x.RevokedUtc == null, ct);
        return new PluginSignatureInfo(signature.Publisher, signature.Fingerprint, true, trusted, signature.Algorithm);
    }

    public async Task TrustPublisherAsync(string pluginId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var plugin = await db.PluginRegistrations.FirstOrDefaultAsync(x => x.PluginId == pluginId, ct)
            ?? throw new InvalidOperationException("Plugin was not discovered.");
        var signature = await VerifyInstalledSignatureAsync(Path.GetDirectoryName(plugin.ManifestPath)!, ct)
            ?? throw new InvalidDataException("Publisher signature is missing or invalid.");
        var row = await db.TrustedPluginPublishers.FirstOrDefaultAsync(x => x.Fingerprint == signature.Fingerprint, ct);
        if (row is null)
        {
            db.TrustedPluginPublishers.Add(new TrustedPluginPublisher { Fingerprint = signature.Fingerprint, PublisherName = signature.Publisher, PublicKeyPem = signature.PublicKeyPem });
        }
        else { row.PublisherName = signature.Publisher; row.PublicKeyPem = signature.PublicKeyPem; row.RevokedUtc = null; }
        await db.SaveChangesAsync(ct);
    }

    public async Task RevokePublisherAsync(string fingerprint, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var row = await db.TrustedPluginPublishers.FirstOrDefaultAsync(x => x.Fingerprint == fingerprint, ct)
            ?? throw new InvalidOperationException("Trusted publisher was not found.");
        row.RevokedUtc = DateTime.UtcNow;
        var affected = await db.PluginRegistrations.Where(x => x.PublisherFingerprint == fingerprint).ToListAsync(ct);
        foreach (var plugin in affected) { plugin.IsTrusted = false; plugin.IsEnabled = false; }
        await db.SaveChangesAsync(ct);
    }

    private static async Task<VerifiedPublisher?> VerifyInstalledSignatureAsync(string directory, CancellationToken ct)
    {
        var signaturePath = Path.Combine(directory, "plugin.signature.json");
        if (!File.Exists(signaturePath)) return null;
        var info = new FileInfo(signaturePath);
        if (info.Length <= 0 || info.Length > 64 * 1024) throw new InvalidDataException("Plugin signature file is invalid or too large.");
        var signature = JsonSerializer.Deserialize<PluginPackageSignature>(await File.ReadAllTextAsync(signaturePath, ct), JsonOptions)
            ?? throw new InvalidDataException("Plugin signature file is malformed.");
        if (signature.SchemaVersion != 1 || signature.Algorithm != "RSA-PSS-SHA256" || string.IsNullOrWhiteSpace(signature.Publisher) || signature.Publisher.Length > 120)
            throw new InvalidDataException("Unsupported plugin signature metadata.");
        var manifest = await ReadAndValidateManifestAsync(Path.Combine(directory, "plugin.json"), ct);
        if (string.IsNullOrWhiteSpace(manifest.Publisher) ||
            !string.Equals(manifest.Publisher.Trim(), signature.Publisher.Trim(), StringComparison.Ordinal))
            throw new InvalidDataException("The signed publisher does not match the plugin manifest publisher.");
        if (string.IsNullOrWhiteSpace(signature.PublicKeyPem) || string.IsNullOrWhiteSpace(signature.SignatureBase64) ||
            signature.PublicKeyPem.Length > 16 * 1024 || signature.SignatureBase64.Length > 16 * 1024)
            throw new InvalidDataException("Plugin public key or signature exceeds the permitted size.");
        using var rsa = RSA.Create();
        rsa.ImportFromPem(signature.PublicKeyPem);
        if (rsa.KeySize < 2048 || rsa.KeySize > 8192)
            throw new InvalidDataException("Plugin publisher RSA key size must be between 2048 and 8192 bits.");
        var canonical = await BuildPackageDigestAsync(directory, ct);
        byte[] bytes;
        try { bytes = Convert.FromBase64String(signature.SignatureBase64); }
        catch (FormatException ex) { throw new InvalidDataException("Plugin signature is not valid Base64.", ex); }
        if (!rsa.VerifyData(Encoding.UTF8.GetBytes(canonical), bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
            throw new InvalidDataException("Plugin publisher signature verification failed.");
        var publicKey = rsa.ExportSubjectPublicKeyInfo();
        var fingerprint = Convert.ToHexString(SHA256.HashData(publicKey));
        return new VerifiedPublisher(signature.Publisher, fingerprint, signature.PublicKeyPem, signature.Algorithm);
    }

    private static async Task<string> BuildPackageDigestAsync(string directory, CancellationToken ct)
    {
        var root = Path.GetFullPath(directory);
        var enumeration = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        var files = Directory.EnumerateFiles(root, "*", enumeration)
            .Where(x => !string.Equals(Path.GetRelativePath(root, x).Replace('\\', '/'), "plugin.signature.json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => Path.GetRelativePath(root, x).Replace('\\', '/'), StringComparer.Ordinal).ToList();
        if (files.Count is 0 or > MaxPackageEntries) throw new InvalidDataException("Signed plugin package has an invalid file count.");
        var builder = new StringBuilder();
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains('\n') || relative.Contains('\r')) throw new InvalidDataException("Plugin package contains an invalid filename.");
            builder.Append(relative).Append('\t').Append(await ComputeSha256Async(file, ct)).Append('\n');
        }
        return builder.ToString();
    }

    private sealed record VerifiedPublisher(string Publisher, string Fingerprint, string PublicKeyPem, string Algorithm);

    private static async Task<PluginManifest> ReadAndValidateManifestAsync(string manifestPath, CancellationToken ct)
    {
        var info = new FileInfo(manifestPath);
        if (!info.Exists || info.Length <= 0 || info.Length > MaxManifestBytes)
            throw new InvalidDataException("Plugin manifest is missing, empty or larger than 128 KB.");
        var manifest = JsonSerializer.Deserialize<PluginManifest>(await File.ReadAllTextAsync(manifestPath, ct), JsonOptions)
            ?? throw new InvalidDataException("Plugin manifest is empty or invalid.");
        if (!PluginIdPattern.IsMatch(manifest.Id) || string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 120 ||
            string.IsNullOrWhiteSpace(manifest.Version) || manifest.Version.Length > 40 || string.IsNullOrWhiteSpace(manifest.EntryAssembly))
            throw new InvalidDataException("Plugin manifest has invalid id, name, version or entryAssembly fields.");
        if (manifest.Permissions is { Length: > 32 }) throw new InvalidDataException("Plugin requests too many permissions.");
        foreach (var permission in manifest.Permissions ?? [])
            if (!AllowedPermissions.Contains(permission)) throw new InvalidDataException($"Plugin requests an unknown permission: {permission}");
        return manifest;
    }

    private static void ValidateArchiveEntry(ZipArchiveEntry entry)
    {
        var name = entry.FullName.Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(name) || name.StartsWith('/') || name.Contains(':') ||
            name.Split('/').Any(part => part == ".." || part == "."))
            throw new InvalidDataException("Plugin package contains an unsafe path.");
        // Reject Unix symbolic links; extraction must never create links outside the package root.
        var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
        if (unixType == 0xA000) throw new InvalidDataException("Symbolic links are not allowed in plugin packages.");
    }

    private static string ResolveContainedPath(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
            throw new InvalidDataException("Plugin paths must be relative to the package directory.");
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
        if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Plugin path escapes its installation directory.");
        return fullPath;
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
