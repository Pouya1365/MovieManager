using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Infrastructure.Repositories;

public sealed class PeopleRepository
{
    public async Task<IReadOnlyList<Person>> SearchAsync(string? query = null, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var people = db.People.AsNoTracking().Include(x => x.MovieCredits);
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            people = people.Where(x => x.Name.Contains(term)
                || (x.NameLocalized != null && x.NameLocalized.Contains(term))
                || (x.ImdbId != null && x.ImdbId.Contains(term))).Include(x => x.MovieCredits);
        }

        return await people.OrderBy(x => x.Name).ToListAsync(ct);
    }

    public async Task<Person?> GetAsync(int id, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.People.AsNoTracking()
            .Include(x => x.MovieCredits)
            .ThenInclude(x => x.Movie)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
    }

    public async Task SaveAsync(Person person, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(person.Name))
            throw new ArgumentException("Person name is required.", nameof(person));

        await using var db = DatabaseBootstrapper.CreateContext();
        var duplicate = await db.People.AnyAsync(x => x.Id != person.Id &&
            ((person.ImdbId != null && x.ImdbId == person.ImdbId) ||
             (person.TmdbId.HasValue && x.TmdbId == person.TmdbId)), ct);
        if (duplicate)
            throw new InvalidOperationException("This IMDb or TMDB person ID is already assigned.");

        if (person.Id == 0)
        {
            person.Name = person.Name.Trim();
            person.CreatedUtc = person.UpdatedUtc = DateTime.UtcNow;
            db.People.Add(person);
        }
        else
        {
            var current = await db.People.FirstOrDefaultAsync(x => x.Id == person.Id, ct)
                ?? throw new KeyNotFoundException("Person not found.");
            current.Name = person.Name.Trim();
            current.NameLocalized = person.NameLocalized;
            current.Biography = person.Biography;
            current.BiographyLocalized = person.BiographyLocalized;
            current.BirthDate = person.BirthDate;
            current.DeathDate = person.DeathDate;
            current.PlaceOfBirth = person.PlaceOfBirth;
            current.PlaceOfDeath = person.PlaceOfDeath;
            current.DeathCause = person.DeathCause;
            current.DeathCauseLocalized = person.DeathCauseLocalized;
            current.Height = person.Height;
            current.ProfilePath = person.ProfilePath;
            current.ImdbId = person.ImdbId;
            current.TmdbId = person.TmdbId;
            current.UpdatedUtc = DateTime.UtcNow;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var person = await db.People.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (person is null) return;
        db.People.Remove(person);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<Movie>> SearchMoviesAsync(string? query = null, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movies = db.Movies.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query))
            movies = movies.Where(x => x.TitleOriginal.Contains(query) ||
                (x.TitleLocalized != null && x.TitleLocalized.Contains(query)));
        return await movies.OrderBy(x => x.TitleOriginal).Take(250).ToListAsync(ct);
    }

    public async Task AddCreditAsync(MovieCredit credit, CancellationToken ct = default)
    {
        if (credit.MovieId <= 0 || credit.PersonId <= 0)
            throw new ArgumentException("A movie and a person must be selected.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var duplicate = await db.MovieCredits.AnyAsync(x => x.MovieId == credit.MovieId &&
            x.PersonId == credit.PersonId && x.CreditType == credit.CreditType &&
            x.CharacterName == credit.CharacterName, ct);
        if (duplicate) throw new InvalidOperationException("This credit already exists.");
        db.MovieCredits.Add(credit);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteCreditAsync(int creditId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var credit = await db.MovieCredits.FindAsync([creditId], ct);
        if (credit is null) return;
        db.MovieCredits.Remove(credit);
        await db.SaveChangesAsync(ct);
    }
}
