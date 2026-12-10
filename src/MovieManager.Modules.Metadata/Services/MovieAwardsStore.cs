using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>Persists only award rows explicitly selected by the user in the review workflow.</summary>
public sealed class MovieAwardsStore
{
    public async Task<int> SaveSelectedAsync(int movieId, MovieAwardsPreview preview, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var selected = preview.Items.Where(x => x.IsSelected && !string.IsNullOrWhiteSpace(x.AwardText)).ToList();
        if (selected.Count == 0) return 0;

        await using var db = DatabaseBootstrapper.CreateContext();
        if (!await db.Movies.AnyAsync(x => x.Id == movieId, ct))
            throw new KeyNotFoundException("The movie must exist in the local library before awards can be saved.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var inserted = 0;
        foreach (var item in selected)
        {
            if (await UpsertAsync(db, movieId, item, preview, ct)) inserted++;
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return inserted;
    }

    // Shared by standalone award review and metadata import. Returns true only for new rows.
    internal static async Task<bool> UpsertAsync(MovieManagerDbContext db, int movieId,
        MovieAwardItemPreview item, MovieAwardsPreview preview, CancellationToken ct)
    {
        var awardText = item.AwardText.Trim();
        var sourceId = string.IsNullOrWhiteSpace(item.SourceNominationId) ? null : item.SourceNominationId.Trim();
        bool SameBase(MovieAwardRecord x) => x.MovieId == movieId && x.Provider == item.Provider &&
            x.AwardText == awardText && x.Year == item.Year && x.Category == item.Category && x.Recipient == item.Recipient;
        MovieAwardRecord? existing = null;
        if (sourceId is not null)
        {
            existing = db.MovieAwardRecords.Local.FirstOrDefault(x => x.MovieId == movieId &&
                x.Provider == item.Provider && x.SourceNominationId == sourceId);
            existing ??= await db.MovieAwardRecords.FirstOrDefaultAsync(x => x.MovieId == movieId &&
                x.Provider == item.Provider && x.SourceNominationId == sourceId, ct);
        }
        if (existing is null)
        {
            var stored = await db.MovieAwardRecords.Where(x => x.MovieId == movieId && x.Provider == item.Provider &&
                x.AwardText == awardText && x.Year == item.Year && x.Category == item.Category && x.Recipient == item.Recipient).ToListAsync(ct);
            var candidates = stored.Concat(db.MovieAwardRecords.Local).Distinct().Where(SameBase).ToList();
            if (sourceId is null)
            {
                // No source ID: use the visible fallback identity, never assign an ordinal.
                existing = candidates.FirstOrDefault(x => x.SourceNominationId == null &&
                    x.NominationDetail == item.NominationDetail && x.NominationOrdinal == 0);
                if (existing is null)
                {
                    var sourced = candidates.Where(x => x.SourceNominationId != null && x.NominationDetail == item.NominationDetail).ToList();
                    if (sourced.Count > 0) return false; // Cannot reliably identify a sourced nomination without its ID.
                }
            }
            else
            {
                var legacy = candidates.Where(x => x.SourceNominationId == null).ToList();
                var peers = preview.Items.Where(x => x.Provider == item.Provider && x.AwardText.Trim() == awardText &&
                    x.Year == item.Year && x.Category == item.Category && x.Recipient == item.Recipient).ToList();
                var exact = legacy.Where(x => x.NominationDetail == item.NominationDetail &&
                    (item.NominationDetail != null || peers.Count == 1)).ToList();
                if (exact.Count == 1 && (peers.Count == 1 || peers.Count(x => x.NominationDetail == item.NominationDetail) == 1))
                    existing = exact[0];
                else
                {
                    var compatible = legacy.Where(x => x.NominationDetail == null && x.Rank == item.Rank && x.IsWinner == item.IsWinner).ToList();
                    if (compatible.Count == 1 && peers.Count(x => x.Rank == item.Rank && x.IsWinner == item.IsWinner) == 1)
                        existing = compatible[0];
                }
                // Ambiguous legacy rows are retained; never guess their source ID or delete them.
            }
        }
        var inserted = existing is null;
        var record = existing ?? new MovieAwardRecord { MovieId = movieId, Provider = item.Provider };
        record.SourceNominationId = sourceId;
        record.AwardText = awardText;
        if (!string.IsNullOrWhiteSpace(item.AwardOrganization)) record.AwardOrganization = item.AwardOrganization;
        record.Category = item.Category;
        record.Year = item.Year;
        record.Recipient = item.Recipient;
        record.NominationDetail = item.NominationDetail;
        record.Rank = item.Rank;
        record.IsWinner = item.IsWinner;
        record.SourceUrl = preview.SourceUrl;
        record.RetrievedUtc = preview.RetrievedUtc;
        if (inserted) db.MovieAwardRecords.Add(record);
        return inserted;
    }

    public async Task<IReadOnlyList<MovieAwardRecord>> GetForMovieAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var awards = await db.MovieAwardRecords.AsNoTracking().Where(x => x.MovieId == movieId)
            .OrderByDescending(x => x.Year).ToListAsync(ct);
        return awards.OrderByDescending(x => x.Year).ThenBy(x => x.AwardOrganization).ToList();
    }
}
