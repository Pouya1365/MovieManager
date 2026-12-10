using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.People.Services;

public sealed record DuplicatePersonCandidate(
    int FirstId, string FirstName, int SecondId, string SecondName,
    int Score, string Reason, int FirstCredits, int SecondCredits);

public sealed class DuplicatePeopleService
{
    public async Task<IReadOnlyList<DuplicatePersonCandidate>> FindCandidatesAsync(
        CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var people = await db.People.AsNoTracking()
            .Include(x => x.MovieCredits)
            .OrderBy(x => x.Name)
            .ToListAsync(ct);

        var results = new List<DuplicatePersonCandidate>();
        for (var i = 0; i < people.Count; i++)
        {
            for (var j = i + 1; j < people.Count; j++)
            {
                var a = people[i];
                var b = people[j];
                var score = 0;
                var reasons = new List<string>();

                if (!string.IsNullOrWhiteSpace(a.ImdbId) &&
                    string.Equals(a.ImdbId.Trim(), b.ImdbId?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    score += 100;
                    reasons.Add("Same IMDb ID");
                }
                if (a.TmdbId.HasValue && a.TmdbId == b.TmdbId)
                {
                    score += 100;
                    reasons.Add("Same TMDB ID");
                }

                var originalA = Normalize(a.Name);
                var originalB = Normalize(b.Name);
                var localizedA = Normalize(a.NameLocalized);
                var localizedB = Normalize(b.NameLocalized);

                if (originalA.Length >= 3 && originalA == originalB)
                {
                    score += 65;
                    reasons.Add("Same original name");
                }
                if (localizedA.Length >= 3 &&
                    (localizedA == localizedB || localizedA == originalB || localizedB == originalA))
                {
                    score += 45;
                    reasons.Add("Matching localized name");
                }
                if (a.BirthDate.HasValue && b.BirthDate.HasValue &&
                    a.BirthDate.Value.Date == b.BirthDate.Value.Date)
                {
                    score += 30;
                    reasons.Add("Same birth date");
                }
                if (score < 65) continue;

                results.Add(new DuplicatePersonCandidate(
                    a.Id, a.NameLocalized ?? a.Name, b.Id, b.NameLocalized ?? b.Name,
                    score, string.Join(" · ", reasons), a.MovieCredits.Count, b.MovieCredits.Count));
            }
        }

        return results.OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.FirstCredits + x.SecondCredits)
            .Take(250).ToList();
    }

    public async Task MergeAsync(int keepPersonId, int mergePersonId, CancellationToken ct = default)
    {
        if (keepPersonId <= 0 || mergePersonId <= 0 || keepPersonId == mergePersonId)
            throw new ArgumentException("Choose two different people.");

        await using var db = DatabaseBootstrapper.CreateContext();
        var keep = await db.People.FirstOrDefaultAsync(x => x.Id == keepPersonId, ct)
            ?? throw new KeyNotFoundException("The person to keep was not found.");
        var merge = await db.People.FirstOrDefaultAsync(x => x.Id == mergePersonId, ct)
            ?? throw new KeyNotFoundException("The duplicate person was not found.");

        if (!string.IsNullOrWhiteSpace(keep.ImdbId) && !string.IsNullOrWhiteSpace(merge.ImdbId) &&
            !string.Equals(keep.ImdbId, merge.ImdbId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The two profiles have different IMDb IDs. Resolve the ID conflict before merging.");

        if (keep.TmdbId.HasValue && merge.TmdbId.HasValue && keep.TmdbId != merge.TmdbId)
            throw new InvalidOperationException("The two profiles have different TMDB IDs. Resolve the ID conflict before merging.");

        var keepCredits = await db.MovieCredits.Where(x => x.PersonId == keepPersonId).ToListAsync(ct);
        var mergeCredits = await db.MovieCredits.Where(x => x.PersonId == mergePersonId).ToListAsync(ct);

        foreach (var credit in mergeCredits)
        {
            var duplicate = keepCredits.Any(existing =>
                existing.MovieId == credit.MovieId &&
                existing.CreditType == credit.CreditType &&
                existing.CharacterName == credit.CharacterName &&
                existing.Department == credit.Department &&
                existing.Job == credit.Job);

            if (duplicate)
                db.MovieCredits.Remove(credit);
            else
            {
                credit.PersonId = keepPersonId;
                keepCredits.Add(credit);
            }
        }

        var keepAssets = await db.PosterAssets.Where(x =>
            x.CatalogType == "Person" && x.CatalogItemId == keepPersonId).ToListAsync(ct);
        var mergeAssets = await db.PosterAssets.Where(x =>
            x.CatalogType == "Person" && x.CatalogItemId == mergePersonId).ToListAsync(ct);
        var mergedPrimaryPath = merge.ProfilePath;

        foreach (var asset in mergeAssets)
        {
            var duplicate = !string.IsNullOrWhiteSpace(asset.Sha256) &&
                keepAssets.Any(x => string.Equals(x.Sha256, asset.Sha256, StringComparison.OrdinalIgnoreCase));
            if (duplicate)
            {
                if (string.Equals(mergedPrimaryPath, asset.LocalPath, StringComparison.OrdinalIgnoreCase))
                {
                    var matching = keepAssets.First(x => string.Equals(
                        x.Sha256, asset.Sha256, StringComparison.OrdinalIgnoreCase));
                    mergedPrimaryPath = matching.LocalPath;
                }
                db.PosterAssets.Remove(asset);
            }
            else
            {
                asset.CatalogItemId = keepPersonId;
                keepAssets.Add(asset);
            }
        }

        keep.NameLocalized = CopyIfMissing(keep.NameLocalized, merge.NameLocalized);
        keep.Biography = CopyIfMissing(keep.Biography, merge.Biography);
        keep.BiographyLocalized = CopyIfMissing(keep.BiographyLocalized, merge.BiographyLocalized);
        keep.PlaceOfBirth = CopyIfMissing(keep.PlaceOfBirth, merge.PlaceOfBirth);
        keep.PlaceOfDeath = CopyIfMissing(keep.PlaceOfDeath, merge.PlaceOfDeath);
        keep.DeathCause = CopyIfMissing(keep.DeathCause, merge.DeathCause);
        keep.DeathCauseLocalized = CopyIfMissing(keep.DeathCauseLocalized, merge.DeathCauseLocalized);
        keep.Height = CopyIfMissing(keep.Height, merge.Height);
        keep.ProfilePath = CopyIfMissing(keep.ProfilePath, mergedPrimaryPath);
        if (!keep.BirthDate.HasValue) keep.BirthDate = merge.BirthDate;
        if (!keep.DeathDate.HasValue) keep.DeathDate = merge.DeathDate;
        if (string.IsNullOrWhiteSpace(keep.ImdbId)) keep.ImdbId = merge.ImdbId;
        if (!keep.TmdbId.HasValue) keep.TmdbId = merge.TmdbId;
        keep.UpdatedUtc = DateTime.UtcNow;

        db.People.Remove(merge);
        await db.SaveChangesAsync(ct);
    }

    private static string? CopyIfMissing(string? destination, string? source) =>
        string.IsNullOrWhiteSpace(destination) && !string.IsNullOrWhiteSpace(source)
            ? source : destination;

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var chars = value.Trim().ToLowerInvariant()
            .Where(char.IsLetterOrDigit)
            .ToArray();
        return new string(chars);
    }
}
