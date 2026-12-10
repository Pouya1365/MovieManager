using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Persists subtitle delay independently for each profile and selected media-file version.
/// Values are seconds; positive values delay subtitles, negative values advance them in mpv.
/// </summary>
public sealed class SubtitleSyncPreferenceStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<double> LoadAsync(int profileId, int mediaFileId, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var rows = await ReadAsync(ct);
            var value = rows.FirstOrDefault(x => x.ProfileId == profileId && x.MediaFileId == mediaFileId);
            return value is not null && double.IsFinite(value.DelaySeconds)
                ? Math.Clamp(value.DelaySeconds, -30, 30)
                : Math.Clamp((await new MovieManager.Modules.Settings.Services.SettingsService().LoadAsync(ct)).DefaultSubtitleDelaySeconds, -30, 30);
        }
        finally { Gate.Release(); }
    }

    public async Task SaveAsync(int profileId, int mediaFileId, double delaySeconds,
        CancellationToken ct = default)
    {
        if (!double.IsFinite(delaySeconds) || delaySeconds < -30 || delaySeconds > 30)
            throw new ArgumentOutOfRangeException(nameof(delaySeconds),
                "Subtitle delay must be between -30 and +30 seconds.");

        await Gate.WaitAsync(ct);
        try
        {
            var rows = await ReadAsync(ct);
            rows.RemoveAll(x => x.ProfileId == profileId && x.MediaFileId == mediaFileId);
            rows.Add(new SubtitleSyncPreference(profileId, mediaFileId, delaySeconds, DateTime.UtcNow));

            var path = PreferencesPath();
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            var temporary = path + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(rows, JsonOptions), ct);
            File.Move(temporary, path, true);
        }
        finally { Gate.Release(); }
    }

    private static async Task<List<SubtitleSyncPreference>> ReadAsync(CancellationToken ct)
    {
        var path = PreferencesPath();
        if (!File.Exists(path)) return [];
        try
        {
            var json = await File.ReadAllTextAsync(path, ct);
            return JsonSerializer.Deserialize<List<SubtitleSyncPreference>>(json) ?? [];
        }
        catch (JsonException) { return []; }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private static string PreferencesPath() =>
        Path.Combine(DatabaseBootstrapper.DataDirectory, "Playback", "subtitle-sync-preferences.json");

    private sealed record SubtitleSyncPreference(
        int ProfileId, int MediaFileId, double DelaySeconds, DateTime UpdatedUtc);
}
