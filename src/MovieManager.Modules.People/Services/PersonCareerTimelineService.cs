using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.People.Services;

public sealed class PersonCareerTimelineService
{
    public async Task<PersonCareerTimeline> GetAsync(int personId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var person = await db.People.AsNoTracking()
            .Where(x => x.Id == personId)
            .Select(x => new { x.Id, x.Name, x.NameLocalized, x.BirthDate, x.DeathDate })
            .FirstOrDefaultAsync(ct) ?? throw new KeyNotFoundException("Person not found.");

        var credits = await db.MovieCredits.AsNoTracking()
            .Where(x => x.PersonId == personId)
            .Include(x => x.Movie)
            .OrderBy(x => x.Movie!.ReleaseYear)
            .ThenBy(x => x.Movie!.TitleOriginal)
            .ToListAsync(ct);

        var movieIds = credits.Where(x => x.Movie != null).Select(x => x.MovieId).Distinct().ToArray();
        var awards = movieIds.Length == 0
            ? new List<MovieAwardRecord>()
            : await db.MovieAwardRecords.AsNoTracking()
                .Where(x => movieIds.Contains(x.MovieId))
                .ToListAsync(ct);

        var displayName = string.IsNullOrWhiteSpace(person.NameLocalized) ? person.Name : person.NameLocalized;
        var personAwards = awards.Where(x => !string.IsNullOrWhiteSpace(x.Recipient) &&
            (x.Recipient!.Contains(person.Name, StringComparison.OrdinalIgnoreCase) ||
             x.Recipient.Contains(displayName, StringComparison.OrdinalIgnoreCase))).ToList();

        var rows = credits.Select(credit =>
        {
            var movie = credit.Movie;
            var movieAwards = personAwards.Where(a => a.MovieId == credit.MovieId).ToList();
            return new PersonCareerCredit
            {
                MovieId = credit.MovieId,
                MovieTitle = movie?.TitleLocalized ?? movie?.TitleOriginal ?? "Unknown title",
                OriginalTitle = movie?.TitleOriginal ?? "",
                ReleaseYear = movie?.ReleaseYear,
                CreditType = credit.CreditType,
                CharacterName = credit.CharacterName,
                Department = credit.Department,
                Job = credit.Job,
                AwardCount = movieAwards.Count,
                AwardSummary = movieAwards.Count == 0 ? "—" : string.Join("; ", movieAwards
                    .Select(a => $"{a.AwardOrganization ?? a.AwardText}: {a.Category ?? a.AwardText} ({a.Year ?? "year unknown"}){(a.IsWinner == true ? " · Winner" : a.IsWinner == false ? " · Nominee" : "")}"))
            };
        }).OrderBy(x => x.ReleaseYear ?? int.MaxValue).ThenBy(x => x.MovieTitle).ToList();

        var decadeRows = rows.Where(x => x.ReleaseYear.HasValue)
            .GroupBy(x => x.ReleaseYear!.Value / 10 * 10)
            .OrderBy(x => x.Key)
            .Select(x => new CareerDecadeRow { Decade = $"{x.Key}s", CreditCount = x.Count(), MovieCount = x.Select(y => y.MovieId).Distinct().Count() })
            .ToList();

        return new PersonCareerTimeline
        {
            PersonName = displayName,
            BirthDate = person.BirthDate,
            DeathDate = person.DeathDate,
            Credits = rows,
            Decades = decadeRows,
            TotalCredits = rows.Count,
            DistinctMovies = rows.Select(x => x.MovieId).Distinct().Count(),
            DistinctRoles = rows.Select(x => x.CreditType).Distinct().Count(),
            AwardRecords = personAwards.Count,
            Wins = personAwards.Count(x => x.IsWinner == true),
            Nominations = personAwards.Count(x => x.IsWinner == false)
        };
    }
}

public sealed class PersonCareerTimeline
{
    public string PersonName { get; init; } = "";
    public DateTime? BirthDate { get; init; }
    public DateTime? DeathDate { get; init; }
    public int TotalCredits { get; init; }
    public int DistinctMovies { get; init; }
    public int DistinctRoles { get; init; }
    public int AwardRecords { get; init; }
    public int Wins { get; init; }
    public int Nominations { get; init; }
    public IReadOnlyList<PersonCareerCredit> Credits { get; init; } = [];
    public IReadOnlyList<CareerDecadeRow> Decades { get; init; } = [];
}

public sealed class PersonCareerCredit
{
    public int MovieId { get; init; }
    public string MovieTitle { get; init; } = "";
    public string OriginalTitle { get; init; } = "";
    public int? ReleaseYear { get; init; }
    public string CreditType { get; init; } = "";
    public string? CharacterName { get; init; }
    public string? Department { get; init; }
    public string? Job { get; init; }
    public int AwardCount { get; init; }
    public string AwardSummary { get; init; } = "—";
}

public sealed class CareerDecadeRow
{
    public string Decade { get; init; } = "";
    public int CreditCount { get; init; }
    public int MovieCount { get; init; }
}
