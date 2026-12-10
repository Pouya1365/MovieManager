using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Services;

public sealed record ImdbTop250RankChange(int CurrentRank, int? PreviousRank)
{
    /// <summary>Positive means the title climbed toward rank 1; negative means it fell.</summary>
    public int? Movement => PreviousRank is null ? null : PreviousRank.Value - CurrentRank;
}

/// <summary>Stores immutable chart snapshots and compares the latest chart with the previous capture.</summary>
public sealed class ImdbTop250HistoryService(MovieManagerDbContext db)
{
    public async Task<IReadOnlyDictionary<string, ImdbTop250RankChange>> RecordAndCompareAsync(
        ImdbTop250Preview preview, CancellationToken cancellationToken = default)
    {
        if (preview.Entries.Count == 0)
            return new Dictionary<string, ImdbTop250RankChange>(StringComparer.OrdinalIgnoreCase);

        var capturedUtc = preview.RetrievedUtc.Kind == DateTimeKind.Utc
            ? preview.RetrievedUtc
            : preview.RetrievedUtc.ToUniversalTime();
        var ids = preview.Entries.Select(x => x.ImdbId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        // Read the most recent earlier rank for each chart title before inserting this capture.
        var previousRows = await db.ImdbTop250RankSnapshots
            .AsNoTracking()
            .Where(x => ids.Contains(x.ImdbId) && x.CapturedUtc < capturedUtc)
            .OrderByDescending(x => x.CapturedUtc)
            .Select(x => new { x.ImdbId, x.Rank })
            .ToListAsync(cancellationToken);
        var previous = previousRows
            .GroupBy(x => x.ImdbId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (int?)g.First().Rank, StringComparer.OrdinalIgnoreCase);

        var alreadyCaptured = await db.ImdbTop250RankSnapshots
            .AsNoTracking()
            .Where(x => x.CapturedUtc == capturedUtc && ids.Contains(x.ImdbId))
            .Select(x => x.ImdbId)
            .ToListAsync(cancellationToken);
        var existing = alreadyCaptured.ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in preview.Entries)
        {
            if (existing.Contains(entry.ImdbId)) continue;
            db.ImdbTop250RankSnapshots.Add(new ImdbTop250RankSnapshot
            {
                ImdbId = entry.ImdbId,
                Rank = entry.Rank,
                Title = entry.Title,
                Year = entry.Year,
                Rating = entry.Rating,
                VoteCount = entry.VoteCount,
                CapturedUtc = capturedUtc,
                SourceUrl = entry.SourceUrl
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        return preview.Entries.ToDictionary(
            x => x.ImdbId,
            x => new ImdbTop250RankChange(x.Rank, previous.GetValueOrDefault(x.ImdbId)),
            StringComparer.OrdinalIgnoreCase);
    }

    public Task<int> GetCaptureCountAsync(CancellationToken cancellationToken = default) =>
        db.ImdbTop250RankSnapshots.Select(x => x.CapturedUtc).Distinct().CountAsync(cancellationToken);
}
