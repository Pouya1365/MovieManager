using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Settings.Services;

public sealed record BackupInfo(string FilePath, DateTime CreatedLocal, long SizeBytes)
{
    public string FileName => Path.GetFileName(FilePath);
    public string SizeLabel => SizeBytes < 1024 * 1024
        ? $"{SizeBytes / 1024.0:0.0} KB" : $"{SizeBytes / 1024.0 / 1024:0.0} MB";
}

public sealed class BackupService
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("MMBACK01");
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int KeyIterations = 310_000;

    public string BackupDirectory
    {
        get
        {
            var path = Path.Combine(DatabaseBootstrapper.DataDirectory, "Backups");
            Directory.CreateDirectory(path);
            return path;
        }
    }

    public async Task<string> CreateBackupAsync(string? password = null, CancellationToken ct = default)
    {
        var database = DatabaseBootstrapper.DatabasePath;
        if (!File.Exists(database)) throw new FileNotFoundException("Movie Manager database was not found.", database);

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var tempDb = Path.Combine(Path.GetTempPath(), $"mm-backup-{Guid.NewGuid():N}.db");
        var plainArchive = Path.Combine(Path.GetTempPath(), $"mm-backup-{Guid.NewGuid():N}.zip");
        try
        {
            await CreateConsistentDatabaseCopyAsync(database, tempDb, ct);
            await using (var output = new FileStream(plainArchive, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                await AddFileAsync(archive, tempDb, "database/movie-manager.db", ct);
                var settings = new SettingsService().SettingsPath;
                if (File.Exists(settings)) await AddFileAsync(archive, settings, "config/appsettings.json", ct);
                foreach (var folder in new[] { "Images", "Subtitles", "Themes" })
                {
                    var source = Path.Combine(DatabaseBootstrapper.DataDirectory, folder);
                    if (Directory.Exists(source))
                        await AddDirectoryAsync(archive, source, folder, ct);
                }
                var manifest = archive.CreateEntry("manifest.txt");
                await using var writer = new StreamWriter(manifest.Open(), Encoding.UTF8);
                await writer.WriteAsync($"MovieManager backup\nCreatedUtc={DateTime.UtcNow:O}\nFormat=1\n");
            }

            var extension = string.IsNullOrEmpty(password) ? ".zip" : ".mmbak";
            var target = Path.Combine(BackupDirectory, $"movie-manager-{stamp}{extension}");
            if (string.IsNullOrEmpty(password))
            {
                File.Copy(plainArchive, target, false);
            }
            else
            {
                var plain = await File.ReadAllBytesAsync(plainArchive, ct);
                var encrypted = Encrypt(plain, password);
                await File.WriteAllBytesAsync(target, encrypted, ct);
                CryptographicOperations.ZeroMemory(plain);
            }
            return target;
        }
        finally
        {
            TryDelete(tempDb);
            TryDelete(plainArchive);
        }
    }

    public IReadOnlyList<BackupInfo> ListBackups() =>
        Directory.EnumerateFiles(BackupDirectory, "movie-manager-*.*", SearchOption.TopDirectoryOnly)
            .Where(x => x.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                        x.EndsWith(".mmbak", StringComparison.OrdinalIgnoreCase))
            .Select(x => new FileInfo(x))
            .OrderByDescending(x => x.LastWriteTimeUtc)
            .Select(x => new BackupInfo(x.FullName, x.LastWriteTime, x.Length))
            .ToList();

    public async Task VerifyAsync(string filePath, string? password = null, CancellationToken ct = default)
    {
        var bytes = await File.ReadAllBytesAsync(filePath, ct);
        byte[] plain = filePath.EndsWith(".mmbak", StringComparison.OrdinalIgnoreCase)
            ? Decrypt(bytes, password ?? throw new InvalidOperationException("Backup password is required."))
            : bytes;
        try
        {
            using var stream = new MemoryStream(plain, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            ValidateArchivePaths(archive);
            // Read every entry fully so ZIP CRC/deflate corruption in posters, subtitles,
            // themes or settings is detected, not just corruption in the database entry.
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                await using var entryStream = entry.Open();
                await entryStream.CopyToAsync(Stream.Null, ct);
            }
            var dbEntry = archive.GetEntry("database/movie-manager.db")
                ?? throw new InvalidDataException("Backup does not contain a Movie Manager database.");
            var temp = Path.Combine(Path.GetTempPath(), $"mm-verify-{Guid.NewGuid():N}.db");
            try
            {
                await ExtractEntryAsync(dbEntry, temp, ct);
                await VerifySqliteAsync(temp, ct);
            }
            finally { TryDelete(temp); }
        }
        finally
        {
            if (!ReferenceEquals(plain, bytes)) CryptographicOperations.ZeroMemory(plain);
        }
    }

    public async Task RestoreAsync(string filePath, string? password = null, bool restoreAssets = true,
        bool createSafetyBackup = true, CancellationToken ct = default)
    {
        var bytes = await File.ReadAllBytesAsync(filePath, ct);
        byte[] plain = filePath.EndsWith(".mmbak", StringComparison.OrdinalIgnoreCase)
            ? Decrypt(bytes, password ?? throw new InvalidOperationException("Backup password is required."))
            : bytes;
        var staging = Path.Combine(Path.GetTempPath(), $"mm-restore-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            using (var stream = new MemoryStream(plain, writable: false))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                ValidateArchivePaths(archive);
                var dbEntry = archive.GetEntry("database/movie-manager.db")
                    ?? throw new InvalidDataException("Backup does not contain a database.");
                var stagedDb = Path.Combine(staging, "movie-manager.db");
                await ExtractEntryAsync(dbEntry, stagedDb, ct);
                await VerifySqliteAsync(stagedDb, ct);

                var configEntry = archive.GetEntry("config/appsettings.json");
                if (configEntry is not null)
                {
                    var configPath = Path.Combine(staging, "appsettings.json");
                    await ExtractEntryAsync(configEntry, configPath, ct);
                }

                if (restoreAssets)
                {
                    foreach (var folder in new[] { "Images", "Subtitles", "Themes" })
                    {
                        foreach (var entry in archive.Entries.Where(x =>
                                     x.FullName.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase) &&
                                     !x.FullName.EndsWith("/", StringComparison.Ordinal)))
                        {
                            var destination = Path.Combine(staging, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                            await ExtractEntryAsync(entry, destination, ct);
                        }
                    }
                }
            }

            if (createSafetyBackup && File.Exists(DatabaseBootstrapper.DatabasePath))
                await CreateBackupAsync(null, ct);

            SqliteConnection.ClearAllPools();
            var liveDb = DatabaseBootstrapper.DatabasePath;
            Directory.CreateDirectory(Path.GetDirectoryName(liveDb)!);
            var stagedDatabase = Path.Combine(staging, "movie-manager.db");
            var replacement = liveDb + ".restore";
            File.Copy(stagedDatabase, replacement, true);
            if (File.Exists(liveDb))
                File.Replace(replacement, liveDb,
                    liveDb + $".pre-restore-{DateTime.Now:yyyyMMdd-HHmmss}", true);
            else
                File.Move(replacement, liveDb);

            var stagedConfig = Path.Combine(staging, "appsettings.json");
            if (File.Exists(stagedConfig))
            {
                var restoredSettings = System.Text.Json.JsonSerializer.Deserialize<MovieManager.Modules.Settings.Models.AppSettings>(
                    await File.ReadAllTextAsync(stagedConfig, ct));
                if (restoredSettings is not null)
                {
                    var currentRoot = DatabaseBootstrapper.DataDirectory;
                    var previousRoot = restoredSettings.DataDirectory;
                    restoredSettings.DataDirectory = currentRoot;
                    restoredSettings.ImageDirectory = RebasePath(restoredSettings.ImageDirectory, previousRoot, currentRoot);
                    restoredSettings.CacheDirectory = RebasePath(restoredSettings.CacheDirectory, previousRoot, currentRoot);
                    await new SettingsService().SaveAsync(restoredSettings, ct);
                }
            }

            if (restoreAssets)
            {
                foreach (var folder in new[] { "Images", "Subtitles", "Themes" })
                {
                    var source = Path.Combine(staging, folder);
                    if (!Directory.Exists(source)) continue;
                    CopyDirectory(source, Path.Combine(DatabaseBootstrapper.DataDirectory, folder));
                }
            }
        }
        finally
        {
            TryDeleteDirectory(staging);
            if (!ReferenceEquals(plain, bytes)) CryptographicOperations.ZeroMemory(plain);
        }
    }

    public int PruneOldBackups(int keepCount)
    {
        keepCount = Math.Clamp(keepCount, 1, 100);
        var backups = ListBackups();
        var removed = 0;
        foreach (var backup in backups.Skip(keepCount))
        {
            File.Delete(backup.FilePath);
            removed++;
        }
        return removed;
    }

    private static async Task CreateConsistentDatabaseCopyAsync(string source, string destination, CancellationToken ct)
    {
        await using var sourceConnection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = source,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        await using var destinationConnection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = destination,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());
        await sourceConnection.OpenAsync(ct);
        await destinationConnection.OpenAsync(ct);
        sourceConnection.BackupDatabase(destinationConnection);
    }

    private static async Task VerifySqliteAsync(string path, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";
        var result = (string?)await command.ExecuteScalarAsync(ct);
        if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SQLite integrity check failed: {result}");
    }

    private static async Task AddFileAsync(ZipArchive archive, string file, string entryName, CancellationToken ct)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        await using var target = entry.Open();
        await using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        await source.CopyToAsync(target, ct);
    }

    private static async Task AddDirectoryAsync(ZipArchive archive, string source, string entryPrefix, CancellationToken ct)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(source, file).Replace('\\', '/');
            await AddFileAsync(archive, file, entryPrefix + "/" + relative, ct);
        }
    }

    private static async Task ExtractEntryAsync(ZipArchiveEntry entry, string destination, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await using var input = entry.Open();
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        await input.CopyToAsync(output, ct);
    }

    private static void ValidateArchivePaths(ZipArchive archive)
    {
        foreach (var entry in archive.Entries)
        {
            var normalized = entry.FullName.Replace('\\', '/');
            if (normalized.StartsWith('/') || normalized.Split('/').Any(x => x == "..") ||
                (normalized.Length >= 2 && char.IsLetter(normalized[0]) && normalized[1] == ':'))
                throw new InvalidDataException("Backup contains an unsafe archive path.");
            if (!(normalized == "manifest.txt" || normalized == "database/movie-manager.db" ||
                  normalized == "config/appsettings.json" ||
                  normalized.StartsWith("Images/", StringComparison.OrdinalIgnoreCase) ||
                  normalized.StartsWith("Subtitles/", StringComparison.OrdinalIgnoreCase) ||
                  normalized.StartsWith("Themes/", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"Unexpected backup entry: {entry.FullName}");
        }
    }

    private static byte[] Encrypt(byte[] plaintext, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, KeyIterations, HashAlgorithmName.SHA256, 32);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];
        using (var aes = new AesGcm(key, TagSize)) aes.Encrypt(nonce, plaintext, ciphertext, tag, Magic);
        var output = new byte[Magic.Length + SaltSize + NonceSize + TagSize + ciphertext.Length];
        var offset = 0;
        Magic.CopyTo(output, offset); offset += Magic.Length;
        salt.CopyTo(output, offset); offset += SaltSize;
        nonce.CopyTo(output, offset); offset += NonceSize;
        tag.CopyTo(output, offset); offset += TagSize;
        ciphertext.CopyTo(output, offset);
        CryptographicOperations.ZeroMemory(key);
        return output;
    }

    private static byte[] Decrypt(byte[] input, string password)
    {
        var headerLength = Magic.Length + SaltSize + NonceSize + TagSize;
        if (input.Length < headerLength || !input.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("This is not a valid Movie Manager encrypted backup.");
        var offset = Magic.Length;
        var salt = input.AsSpan(offset, SaltSize).ToArray(); offset += SaltSize;
        var nonce = input.AsSpan(offset, NonceSize).ToArray(); offset += NonceSize;
        var tag = input.AsSpan(offset, TagSize).ToArray(); offset += TagSize;
        var ciphertext = input.AsSpan(offset).ToArray();
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, KeyIterations, HashAlgorithmName.SHA256, 32);
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, Magic);
            return plaintext;
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException("Backup password is incorrect or the backup file is damaged.");
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static string RebasePath(string path, string previousRoot, string currentRoot)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(previousRoot)) return path;
        var oldRoot = Path.GetFullPath(previousRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(path);
        if (!fullPath.StartsWith(oldRoot, StringComparison.OrdinalIgnoreCase)) return path;
        var relative = Path.GetRelativePath(oldRoot, fullPath);
        return Path.Combine(currentRoot, relative);
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
    private static void TryDeleteDirectory(string path) { try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { } }
}
