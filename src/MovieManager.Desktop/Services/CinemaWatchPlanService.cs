using System.IO;
using System.Text.Json;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Desktop.Services;

public sealed class CinemaWatchPlan
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int ProfileId { get; set; }
    public string Title { get; set; } = "";
    public DateTime StartLocal { get; set; }
    public int DurationMinutes { get; set; } = 120;
    public int ReminderMinutes { get; set; } = 15;
    public string Notes { get; set; } = "";
    public bool ReminderSent { get; set; }
}

public sealed class CinemaWatchPlanService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static string FileFor(int profileId) =>
        Path.Combine(DatabaseBootstrapper.DataDirectory, "Playback", $"watch-plan-{profileId}.json");

    public async Task<List<CinemaWatchPlan>> LoadAsync(int profileId, CancellationToken ct = default)
    {
        if (profileId <= 0) return [];
        await Gate.WaitAsync(ct);
        try
        {
            var path = FileFor(profileId);
            if (!File.Exists(path)) return [];
            try
            {
                await using var stream = File.OpenRead(path);
                return await JsonSerializer.DeserializeAsync<List<CinemaWatchPlan>>(stream, Options, ct) ?? [];
            }
            catch (JsonException)
            {
                File.Move(path, path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"), true);
                return [];
            }
        }
        finally { Gate.Release(); }
    }

    public async Task SaveAsync(int profileId, List<CinemaWatchPlan> plans, CancellationToken ct = default)
    {
        if (profileId <= 0) throw new ArgumentOutOfRangeException(nameof(profileId));
        await Gate.WaitAsync(ct);
        try
        {
            var path = FileFor(profileId);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            await using (var stream = File.Create(temp))
                await JsonSerializer.SerializeAsync(stream, plans, Options, ct);
            File.Move(temp, path, true);
        }
        finally { Gate.Release(); }
    }
}
