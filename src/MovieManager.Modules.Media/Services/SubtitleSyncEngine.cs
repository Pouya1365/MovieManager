using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Fits a subtitle-time to media-time affine mapping from user-verified synchronization anchors.
/// The mapping is mediaTime = subtitleTime / speedFactor + delaySeconds.
/// </summary>
public sealed class SubtitleSyncEngine
{
    public SubtitleSyncAnalysis Analyze(IReadOnlyList<SubtitleSyncAnchor> anchors, double? mediaDurationSeconds = null)
    {
        var points = anchors.Where(x => x is not null).ToList();
        if (points.Count < 2)
            return SubtitleSyncAnalysis.Invalid("At least two verified synchronization anchors are required to detect drift.");

        if (points.Any(x => !double.IsFinite(x.SubtitleSeconds) || !double.IsFinite(x.MediaSeconds) ||
                            x.SubtitleSeconds < 0 || x.MediaSeconds < 0))
            return SubtitleSyncAnalysis.Invalid("Anchor timestamps must be finite, non-negative values.");

        if (mediaDurationSeconds is > 0 &&
            points.Any(x => x.MediaSeconds > mediaDurationSeconds.Value + 1))
            return SubtitleSyncAnalysis.Invalid("A media anchor exceeds the known media duration.");

        var distinctSubtitleTimes = points.Select(x => Math.Round(x.SubtitleSeconds, 3)).Distinct().Count();
        if (distinctSubtitleTimes < 2)
            return SubtitleSyncAnalysis.Invalid("Subtitle anchor timestamps must be different.");

        var meanX = points.Average(x => x.SubtitleSeconds);
        var meanY = points.Average(x => x.MediaSeconds);
        var denominator = points.Sum(x => Math.Pow(x.SubtitleSeconds - meanX, 2));
        if (denominator < 0.000001)
            return SubtitleSyncAnalysis.Invalid("Anchor timestamps are too close to calculate drift.");

        var slope = points.Sum(x => (x.SubtitleSeconds - meanX) * (x.MediaSeconds - meanY)) / denominator;
        var intercept = meanY - slope * meanX;
        if (!double.IsFinite(slope) || !double.IsFinite(intercept) || slope <= 0)
            return SubtitleSyncAnalysis.Invalid("The supplied anchors do not produce a valid forward-running subtitle timeline.");

        var speedFactor = 1d / slope;
        if (speedFactor is < 0.90 or > 1.10)
            return SubtitleSyncAnalysis.Invalid(
                $"The calculated subtitle speed ({speedFactor:P2}) is outside the safe 90%–110% correction range. Check the anchors.");

        if (intercept is < -30 or > 30)
            return SubtitleSyncAnalysis.Invalid("The calculated fixed offset is outside the safe −30s to +30s range.");

        var residuals = points.Select(x => Math.Abs(x.MediaSeconds - (slope * x.SubtitleSeconds + intercept))).ToArray();
        var meanAbsoluteError = residuals.Average();
        var maxError = residuals.Max();
        if (maxError > 2.5)
            return SubtitleSyncAnalysis.Invalid(
                $"Anchor disagreement is too large (maximum residual {maxError:0.00}s). Re-check the spoken lines and timestamps.");

        var driftSecondsPerHour = (slope - 1d) * 3600d;
        var hasDrift = Math.Abs(speedFactor - 1d) >= 0.0005;
        var description = hasDrift
            ? $"Progressive drift detected: approximately {driftSecondsPerHour:+0.0;-0.0;0.0}s per media hour."
            : "No meaningful progressive drift detected; a fixed offset is sufficient.";

        return new SubtitleSyncAnalysis(
            true, intercept, speedFactor, slope, driftSecondsPerHour,
            meanAbsoluteError, maxError, hasDrift, description,
            $"Fit from {points.Count} verified anchors. Estimated fixed delay: {intercept:+0.000;-0.000;0.000}s; subtitle speed: {speedFactor:P3}.");
    }

    public async Task<string> CreateSubtitleKeyAsync(string? externalPath, string trackId, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(externalPath) && File.Exists(externalPath))
        {
            try
            {
                await using var stream = new FileStream(externalPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (stream.Length <= 64L * 1024 * 1024)
                    return "sha256:" + Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // A path/metadata identity below still scopes the profile without reading the file.
            }
        }

        if (!string.IsNullOrWhiteSpace(externalPath))
        {
            try
            {
                var info = new FileInfo(externalPath);
                var identity = Path.GetFullPath(externalPath) + "|" +
                    (info.Exists ? info.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) : "missing") + "|" +
                    (info.Exists ? info.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) : "0");
                return "path:" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Fall through to the player track identity when the external path is malformed.
            }
        }
        return "track:" + (string.IsNullOrWhiteSpace(trackId) ? "unknown" : trackId.Trim());
    }
}

/// <summary>Persists sync calibration per profile, media-file version and subtitle identity.</summary>
public sealed class SubtitleSyncProfileStore
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public async Task<SubtitleSyncProfile?> LoadAsync(int profileId, int mediaFileId, string subtitleKey,
        CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var rows = await ReadAsync(ct);
            return rows.LastOrDefault(x => x.ProfileId == profileId &&
                x.MediaFileId == mediaFileId &&
                string.Equals(x.SubtitleKey, subtitleKey, StringComparison.Ordinal));
        }
        finally { Gate.Release(); }
    }

    public async Task SaveAsync(SubtitleSyncProfile profile, CancellationToken ct = default)
    {
        if (profile.ProfileId <= 0 || profile.MediaFileId <= 0 || string.IsNullOrWhiteSpace(profile.SubtitleKey))
            throw new ArgumentException("A profile, media file and subtitle identity are required.", nameof(profile));
        if (!double.IsFinite(profile.DelaySeconds) || profile.DelaySeconds is < -30 or > 30 ||
            !double.IsFinite(profile.SpeedFactor) || profile.SpeedFactor is < 0.90 or > 1.10)
            throw new ArgumentOutOfRangeException(nameof(profile), "Sync values exceed safe limits.");

        await Gate.WaitAsync(ct);
        try
        {
            var rows = await ReadAsync(ct);
            rows.RemoveAll(x => x.ProfileId == profile.ProfileId &&
                x.MediaFileId == profile.MediaFileId &&
                string.Equals(x.SubtitleKey, profile.SubtitleKey, StringComparison.Ordinal));
            rows.Add(profile with { UpdatedUtc = DateTime.UtcNow });

            var path = PreferencesPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(rows, JsonOptions), ct);
            File.Move(temporary, path, true);
        }
        finally { Gate.Release(); }
    }

    public async Task DeleteAsync(int profileId, int mediaFileId, string subtitleKey,
        CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var rows = await ReadAsync(ct);
            rows.RemoveAll(x => x.ProfileId == profileId && x.MediaFileId == mediaFileId &&
                string.Equals(x.SubtitleKey, subtitleKey, StringComparison.Ordinal));
            var path = PreferencesPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(rows, JsonOptions), ct);
            File.Move(temporary, path, true);
        }
        finally { Gate.Release(); }
    }

    private static async Task<List<SubtitleSyncProfile>> ReadAsync(CancellationToken ct)
    {
        var path = PreferencesPath();
        if (!File.Exists(path)) return [];
        try
        {
            var rows = JsonSerializer.Deserialize<List<SubtitleSyncProfile>>(
                await File.ReadAllTextAsync(path, ct));
            return rows?.Where(x => x is not null && x.ProfileId > 0 && x.MediaFileId > 0 &&
                !string.IsNullOrWhiteSpace(x.SubtitleKey) &&
                double.IsFinite(x.DelaySeconds) && x.DelaySeconds is >= -30 and <= 30 &&
                double.IsFinite(x.SpeedFactor) && x.SpeedFactor is >= 0.90 and <= 1.10).ToList() ?? [];
        }
        catch (JsonException) { return []; }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private static string PreferencesPath() =>
        Path.Combine(DatabaseBootstrapper.DataDirectory, "Playback", "subtitle-sync-profiles.json");
}
