using System.IO;
using System.Text.Json;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Media.Services;

public sealed class GlobalPlaybackQueueEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int ItemId { get; set; }
    public bool IsEpisode { get; set; }
    public string Title { get; set; } = "";
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class GlobalPlaybackQueueState
{
    public int ProfileId { get; set; }
    public int CurrentIndex { get; set; }
    public bool ResumeOnLaunch { get; set; } = true;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public List<GlobalPlaybackQueueEntry> Items { get; set; } = [];
}

/// <summary>Profile-scoped, durable queue storage. Queue state is written atomically as JSON.</summary>
public sealed class GlobalPlaybackQueueService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static readonly SemaphoreSlim Gate = new(1, 1);
    public static event EventHandler? QueueChanged;
    private static string QueuePath(int profileId) =>
        Path.Combine(DatabaseBootstrapper.DataDirectory, "Playback", $"queue-{profileId}.json");

    public async Task<GlobalPlaybackQueueState> LoadAsync(int profileId, CancellationToken ct = default)
    {
        if (profileId <= 0) throw new ArgumentOutOfRangeException(nameof(profileId));
        await Gate.WaitAsync(ct);
        try
        {
            var path = QueuePath(profileId);
            if (!File.Exists(path)) return new GlobalPlaybackQueueState { ProfileId = profileId };
            try
            {
                await using var stream = File.OpenRead(path);
                var state = await JsonSerializer.DeserializeAsync<GlobalPlaybackQueueState>(stream, Options, ct)
                    ?? new GlobalPlaybackQueueState();
                state.ProfileId = profileId;
                state.Items ??= [];
                state.CurrentIndex = Math.Clamp(state.CurrentIndex, 0, Math.Max(0, state.Items.Count - 1));
                return state;
            }
            catch (JsonException)
            {
                var backup = path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                File.Move(path, backup, true);
                return new GlobalPlaybackQueueState { ProfileId = profileId };
            }
        }
        finally { Gate.Release(); }
    }

    public async Task SaveAsync(GlobalPlaybackQueueState state, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.ProfileId <= 0) throw new ArgumentOutOfRangeException(nameof(state.ProfileId));
        await Gate.WaitAsync(ct);
        try
        {
            var path = QueuePath(state.ProfileId);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            state.Items ??= [];
            state.CurrentIndex = Math.Clamp(state.CurrentIndex, 0, Math.Max(0, state.Items.Count - 1));
            state.UpdatedUtc = DateTime.UtcNow;
            var temp = path + ".tmp";
            await using (var stream = File.Create(temp))
                await JsonSerializer.SerializeAsync(stream, state, Options, ct);
            File.Move(temp, path, true);
        }
        finally { Gate.Release(); }
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task AddAsync(GlobalPlaybackQueueState state, int itemId, bool isEpisode,
        string title, CancellationToken ct = default)
    {
        if (itemId <= 0) throw new ArgumentOutOfRangeException(nameof(itemId));
        state.Items.Add(new GlobalPlaybackQueueEntry
        {
            ItemId = itemId, IsEpisode = isEpisode,
            Title = string.IsNullOrWhiteSpace(title) ? (isEpisode ? $"Episode #{itemId}" : $"Movie #{itemId}") : title.Trim()
        });
        if (state.Items.Count == 1) state.CurrentIndex = 0;
        await SaveAsync(state, ct);
    }

    public async Task RemoveAsync(GlobalPlaybackQueueState state, Guid entryId, CancellationToken ct = default)
    {
        var index = state.Items.FindIndex(x => x.Id == entryId);
        if (index < 0) return;
        state.Items.RemoveAt(index);
        if (index < state.CurrentIndex) state.CurrentIndex--;
        if (state.Items.Count == 0) state.CurrentIndex = 0;
        else state.CurrentIndex = Math.Clamp(state.CurrentIndex, 0, state.Items.Count - 1);
        await SaveAsync(state, ct);
    }

    public async Task MoveAsync(GlobalPlaybackQueueState state, Guid entryId, int direction, CancellationToken ct = default)
    {
        var index = state.Items.FindIndex(x => x.Id == entryId);
        var target = index + Math.Sign(direction);
        if (index < 0 || target < 0 || target >= state.Items.Count) return;
        (state.Items[index], state.Items[target]) = (state.Items[target], state.Items[index]);
        if (state.CurrentIndex == index) state.CurrentIndex = target;
        else if (state.CurrentIndex == target) state.CurrentIndex = index;
        await SaveAsync(state, ct);
    }

    public async Task ClearAsync(GlobalPlaybackQueueState state, CancellationToken ct = default)
    {
        state.Items.Clear();
        state.CurrentIndex = 0;
        state.ResumeOnLaunch = false;
        await SaveAsync(state, ct);
    }
}
