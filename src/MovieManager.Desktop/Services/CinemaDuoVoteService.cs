using System.IO;
using System.Text.Json;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Desktop.Services;

public sealed class CinemaDuoVote
{
    public int ProfileOneId { get; set; }
    public int ProfileTwoId { get; set; }
    public int MovieId { get; set; }
    public int VoterProfileId { get; set; }
    public bool Approves { get; set; }
    public DateTime VotedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class CinemaDuoVoteService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private string VotePath => Path.Combine(DatabaseBootstrapper.DataDirectory, "Playback", "cinema-duo-votes.json");

    public async Task SaveVoteAsync(int firstProfileId, int secondProfileId, int movieId,
        int voterProfileId, bool approves, CancellationToken ct = default)
    {
        if (firstProfileId <= 0 || secondProfileId <= 0 || firstProfileId == secondProfileId ||
            movieId <= 0 || (voterProfileId != firstProfileId && voterProfileId != secondProfileId))
            throw new ArgumentException("Invalid shared movie vote.");
        await Gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(VotePath)!);
            List<CinemaDuoVote> votes = [];
            if (File.Exists(VotePath))
            {
                try
                {
                    await using var input = File.OpenRead(VotePath);
                    votes = await JsonSerializer.DeserializeAsync<List<CinemaDuoVote>>(input, Options, ct) ?? [];
                }
                catch (JsonException) { votes = []; }
            }
            var existing = votes.FirstOrDefault(x => x.ProfileOneId == firstProfileId &&
                x.ProfileTwoId == secondProfileId && x.MovieId == movieId && x.VoterProfileId == voterProfileId);
            if (existing is null)
                votes.Add(new CinemaDuoVote { ProfileOneId = firstProfileId, ProfileTwoId = secondProfileId,
                    MovieId = movieId, VoterProfileId = voterProfileId, Approves = approves });
            else { existing.Approves = approves; existing.VotedUtc = DateTime.UtcNow; }
            var temp = VotePath + ".tmp";
            await using (var output = File.Create(temp))
                await JsonSerializer.SerializeAsync(output, votes, Options, ct);
            File.Move(temp, VotePath, true);
        }
        finally { Gate.Release(); }
    }
}
