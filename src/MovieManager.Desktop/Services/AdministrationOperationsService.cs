using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Settings.Services;

namespace MovieManager.Desktop.Services;

public sealed class AutomaticBackupSettings
{
    public bool Enabled { get; set; }
    public string LocalTime { get; set; } = "02:30";
    public int KeepCount { get; set; } = 14;
    public DateOnly? LastRunDate { get; set; }
}

public sealed record AdministrationOverview(int Movies, int Series, int Profiles, int MovieFiles,
    int EpisodeFiles, int MissingMovieFiles, int MissingEpisodeFiles, long DatabaseBytes,
    int Backups, int Plugins, int EnabledPlugins);

public sealed class AdministrationOperationsService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly SemaphoreSlim BackupGate = new(1, 1);
    private string SchedulePath => Path.Combine(DatabaseBootstrapper.DataDirectory, "Backups", "automatic-backup.json");

    public async Task<AdministrationOverview> GetOverviewAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var moviePaths = await db.MovieFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct);
        var episodePaths = await db.EpisodeFiles.AsNoTracking().Select(x => x.FilePath).ToListAsync(ct);
        var databaseBytes = File.Exists(DatabaseBootstrapper.DatabasePath) ? new FileInfo(DatabaseBootstrapper.DatabasePath).Length : 0;
        var backup = new BackupService();
        var plugins = await new PluginCatalogService().DiscoverAsync(ct);
        return new AdministrationOverview(
            await db.Movies.CountAsync(ct), await db.TvSeries.CountAsync(ct),
            await db.UserProfiles.CountAsync(ct), moviePaths.Count, episodePaths.Count,
            moviePaths.Count(FileMissing), episodePaths.Count(FileMissing), databaseBytes,
            backup.ListBackups().Count, plugins.Count, plugins.Count(x => x.IsEnabled && x.IsTrusted));
    }

    private static bool FileMissing(string path) => string.IsNullOrWhiteSpace(path) || !File.Exists(path);

    public async Task<string> RunDatabaseDiagnosticsAsync(CancellationToken ct = default)
    {
        var lines = new List<string> { $"Database: {DatabaseBootstrapper.DatabasePath}" };
        if (!File.Exists(DatabaseBootstrapper.DatabasePath))
            return string.Join(Environment.NewLine, lines.Append("ERROR: database file does not exist."));
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabaseBootstrapper.DatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        await connection.OpenAsync(ct);
        foreach (var pragma in new[] { "PRAGMA quick_check;", "PRAGMA foreign_key_check;" })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = pragma;
            await using var reader = await command.ExecuteReaderAsync(ct);
            var results = new List<string>();
            while (await reader.ReadAsync(ct))
            {
                var value = string.Join(" | ", Enumerable.Range(0, reader.FieldCount)
                    .Select(i => reader.IsDBNull(i) ? "" : reader.GetValue(i)?.ToString() ?? ""));
                results.Add(value);
                if (results.Count >= 50) break;
            }
            lines.Add(pragma + " " + (results.Count == 0 ? "OK (no errors)" :
                Environment.NewLine + string.Join(Environment.NewLine, results)));
        }
        lines.Add("No destructive repair was performed. Review findings and create a backup before any manual repair.");
        return string.Join(Environment.NewLine + Environment.NewLine, lines);
    }

    public async Task<AutomaticBackupSettings> LoadScheduleAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SchedulePath)!);
        if (!File.Exists(SchedulePath)) return new AutomaticBackupSettings();
        try
        {
            await using var stream = File.OpenRead(SchedulePath);
            return await JsonSerializer.DeserializeAsync<AutomaticBackupSettings>(stream, JsonOptions, ct)
                ?? new AutomaticBackupSettings();
        }
        catch (JsonException) { return new AutomaticBackupSettings(); }
    }

    public async Task SaveScheduleAsync(AutomaticBackupSettings settings, CancellationToken ct = default)
    {
        if (!TimeOnly.TryParse(settings.LocalTime, out var parsed))
            throw new ArgumentException("Backup time must use HH:mm.");
        settings.LocalTime = parsed.ToString("HH:mm");
        settings.KeepCount = Math.Clamp(settings.KeepCount, 1, 100);
        Directory.CreateDirectory(Path.GetDirectoryName(SchedulePath)!);
        var temp = SchedulePath + ".tmp";
        await using (var stream = File.Create(temp))
            await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, ct);
        File.Move(temp, SchedulePath, true);
    }

    public async Task<bool> RunScheduledBackupIfDueAsync(DateTime localNow, CancellationToken ct = default)
    {
        var settings = await LoadScheduleAsync(ct);
        if (!settings.Enabled || !TimeOnly.TryParse(settings.LocalTime, out var time) ||
            localNow.TimeOfDay < time.ToTimeSpan() || settings.LastRunDate == DateOnly.FromDateTime(localNow))
            return false;
        await BackupGate.WaitAsync(ct);
        try
        {
            settings = await LoadScheduleAsync(ct);
            if (!settings.Enabled || settings.LastRunDate == DateOnly.FromDateTime(localNow)) return false;
            var path = await new BackupService().CreateBackupAsync(null, ct);
            new BackupService().PruneOldBackups(settings.KeepCount);
            settings.LastRunDate = DateOnly.FromDateTime(localNow);
            await SaveScheduleAsync(settings, ct);
            System.Diagnostics.Debug.WriteLine($"Automatic backup completed: {path}");
            return true;
        }
        finally { BackupGate.Release(); }
    }
}
