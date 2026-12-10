using System.IO;
using System.Text.Json;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Media.Services;

public sealed class PlaybackSessionHistoryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int ProfileId { get; set; }
    public int ItemId { get; set; }
    public bool IsEpisode { get; set; }
    public string Title { get; set; } = "";
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? EndedUtc { get; set; }
    public double StartedPositionSeconds { get; set; }
    public double LastPositionSeconds { get; set; }
    public double DurationSeconds { get; set; }
    public double WatchedSeconds { get; set; }
    public string Status { get; set; } = "Playing";
}

public sealed class PlaybackSessionHistoryService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static readonly SemaphoreSlim Gate = new(1, 1);
    public static event EventHandler? HistoryChanged;
    private static string PathFor(int profileId) =>
        Path.Combine(DatabaseBootstrapper.DataDirectory, "Playback", $"history-{profileId}.json");

    public async Task<Guid> StartAsync(int profileId, int itemId, bool isEpisode, string title,
        double startPositionSeconds, CancellationToken ct = default)
    {
        var entry = new PlaybackSessionHistoryEntry
        {
            ProfileId = profileId, ItemId = itemId, IsEpisode = isEpisode, Title = title,
            StartedPositionSeconds = Math.Max(0, startPositionSeconds),
            LastPositionSeconds = Math.Max(0, startPositionSeconds)
        };
        await Gate.WaitAsync(ct);
        try
        {
            var entries = await ReadUnsafeAsync(profileId, ct);
            entries.Add(entry);
            if (entries.Count > 500) entries.RemoveRange(0, entries.Count - 500);
            await WriteUnsafeAsync(profileId, entries, ct);
        }
        finally { Gate.Release(); }
        HistoryChanged?.Invoke(null, EventArgs.Empty);
        return entry.Id;
    }

    public async Task FinishAsync(int profileId, Guid sessionId, double positionSeconds,
        double durationSeconds, bool completed, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var entries = await ReadUnsafeAsync(profileId, ct);
            var entry = entries.FirstOrDefault(x => x.Id == sessionId);
            if (entry is null) return;
            entry.EndedUtc = DateTime.UtcNow;
            entry.LastPositionSeconds = Math.Max(0, positionSeconds);
            entry.DurationSeconds = Math.Max(0, durationSeconds);
            entry.WatchedSeconds = Math.Clamp(positionSeconds - entry.StartedPositionSeconds, 0,
                entry.DurationSeconds > 0 ? entry.DurationSeconds : double.MaxValue);
            entry.Status = completed ? "Completed" : "Stopped";
            await WriteUnsafeAsync(profileId, entries, ct);
        }
        finally { Gate.Release(); }
        HistoryChanged?.Invoke(null, EventArgs.Empty);
    }

    public async Task<IReadOnlyList<PlaybackSessionHistoryEntry>> LoadRecentAsync(int profileId,
        int count = 100, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var entries = await ReadUnsafeAsync(profileId, ct);
            return entries.OrderByDescending(x => x.StartedUtc).Take(Math.Clamp(count, 1, 500)).ToList();
        }
        finally { Gate.Release(); }
    }

    private static async Task<List<PlaybackSessionHistoryEntry>> ReadUnsafeAsync(int profileId, CancellationToken ct)
    {
        var path = PathFor(profileId);
        if (!File.Exists(path)) return [];
        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<List<PlaybackSessionHistoryEntry>>(stream, Options, ct) ?? [];
        }
        catch (JsonException) { return []; }
    }

    private static async Task WriteUnsafeAsync(int profileId, List<PlaybackSessionHistoryEntry> entries, CancellationToken ct)
    {
        var path = PathFor(profileId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await using (var stream = File.Create(temp))
            await JsonSerializer.SerializeAsync(stream, entries, Options, ct);
        File.Move(temp, path, true);
    }
}
