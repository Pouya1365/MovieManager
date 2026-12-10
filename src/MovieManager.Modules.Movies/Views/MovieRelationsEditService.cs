using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Movies.Views;

/// <summary>
/// Applies only explicitly reviewed movie links. Existing shared reference entities are
/// never overwritten. The entire relationship edit runs in one SQLite transaction.
/// </summary>
public static class MovieRelationsEditService
{
    public static async Task SaveAsync(int movieId, MovieRelationsEditDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        await using var db = DatabaseBootstrapper.CreateContext();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await db.Movies.AnyAsync(x => x.Id == movieId, ct))
            throw new InvalidOperationException("فیلم انتخاب‌شده در دیتابیس پیدا نشد.");

        var existingCredits = await db.MovieCredits.Where(x => x.MovieId == movieId).ToListAsync(ct);
        var requestedCreditIds = draft.Credits.Where(x => x.CreditId > 0).Select(x => x.CreditId).ToHashSet();
        db.MovieCredits.RemoveRange(existingCredits.Where(x => !requestedCreditIds.Contains(x.Id)));
        foreach (var row in draft.Credits)
        {
            var personId = row.PersonId;
            if (personId == 0)
            {
                var name = row.Name.Trim();
                // Reuse a unique exact name instead of creating duplicates; ambiguous matches require selection by ID.
                var matches = await db.People.Where(x => x.Name == name || x.NameLocalized == name)
                    .Select(x => x.Id).Take(2).ToListAsync(ct);
                if (matches.Count > 1)
                    throw new InvalidOperationException($"برای «{name}» چند شخص وجود دارد؛ از دکمه افزودن شخص موجود و شناسه داخلی استفاده کنید.");
                if (matches.Count == 1) personId = matches[0];
                else
                {
                    var person = new Person { Name = name, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow };
                    db.People.Add(person); await db.SaveChangesAsync(ct);
                    personId = person.Id;
                }
            }
            else if (!await db.People.AnyAsync(x => x.Id == personId, ct))
                throw new InvalidOperationException($"شخص #{personId} در دیتابیس وجود ندارد.");

            var credit = row.CreditId > 0 ? existingCredits.FirstOrDefault(x => x.Id == row.CreditId) : null;
            if (row.CreditId > 0 && credit is null)
                throw new InvalidOperationException("در طول ویرایش، اطلاعات بازیگران تغییر کرده است؛ فرم را دوباره باز کنید.");
            if (credit is null)
            {
                credit = new MovieCredit { MovieId = movieId, CreatedUtc = DateTime.UtcNow };
                db.MovieCredits.Add(credit);
            }
            credit.PersonId = personId;
            credit.CreditType = row.CreditType.Trim();
            credit.CharacterName = Clean(row.CharacterName);
            credit.CharacterNamePersian = Clean(row.CharacterNamePersian);
            credit.Job = Clean(row.Job);
            credit.Department = Clean(row.Department);
            credit.SortOrder = row.SortOrder;
            credit.IsTopStar = string.Equals(credit.CreditType, "Cast", StringComparison.OrdinalIgnoreCase) && row.IsTopStar;
        }
        await db.SaveChangesAsync(ct);

        var existingCompanies = await db.MovieProductionCompanies.Where(x => x.MovieId == movieId).ToListAsync(ct);
        var companyIds = new HashSet<int>();
        var selectedCompanies = new List<(int Id, int Order)>();
        foreach (var row in draft.Companies)
        {
            var companyId = row.CompanyId;
            if (companyId == 0)
            {
                var name = row.Name.Trim();
                var matches = await db.ProductionCompanies.Where(x => x.NameEnglish == name || x.NamePersian == name)
                    .Select(x => x.Id).Take(2).ToListAsync(ct);
                if (matches.Count > 1)
                    throw new InvalidOperationException($"چند شرکت به نام «{name}» وجود دارد؛ شرکت را از فهرست موجود انتخاب کنید.");
                if (matches.Count == 1) companyId = matches[0];
                else
                {
                    var company = new ProductionCompany { NameEnglish = name };
                    db.ProductionCompanies.Add(company); await db.SaveChangesAsync(ct);
                    companyId = company.Id;
                }
            }
            else if (!await db.ProductionCompanies.AnyAsync(x => x.Id == companyId, ct))
                throw new InvalidOperationException($"شرکت #{companyId} موجود نیست.");
            if (!companyIds.Add(companyId)) throw new InvalidOperationException("شرکت تکراری انتخاب شده است.");
            selectedCompanies.Add((companyId, row.SortOrder));
        }
        db.MovieProductionCompanies.RemoveRange(existingCompanies.Where(x => !companyIds.Contains(x.ProductionCompanyId)));
        foreach (var (id, order) in selectedCompanies)
        {
            var link = existingCompanies.FirstOrDefault(x => x.ProductionCompanyId == id);
            if (link is null) db.MovieProductionCompanies.Add(new MovieProductionCompany { MovieId = movieId, ProductionCompanyId = id, SortOrder = order });
            else link.SortOrder = order;
        }
        await db.SaveChangesAsync(ct);

        var existingKeywords = await db.MovieKeywordLinks.Where(x => x.MovieId == movieId).ToListAsync(ct);
        var keywordIds = new HashSet<int>();
        foreach (var row in draft.Keywords)
        {
            var keywordId = row.KeywordId;
            if (keywordId == 0)
            {
                var name = row.Name.Trim();
                var matches = await db.MetadataKeywords.Where(x => x.NameEnglish == name || x.NamePersian == name)
                    .Select(x => x.Id).Take(2).ToListAsync(ct);
                if (matches.Count > 1)
                    throw new InvalidOperationException($"چند کلیدواژه به نام «{name}» موجود است؛ کلیدواژه را از فهرست انتخاب کنید.");
                if (matches.Count == 1) keywordId = matches[0];
                else
                {
                    var keyword = new MetadataKeyword { NameEnglish = name };
                    db.MetadataKeywords.Add(keyword); await db.SaveChangesAsync(ct);
                    keywordId = keyword.Id;
                }
            }
            else if (!await db.MetadataKeywords.AnyAsync(x => x.Id == keywordId, ct))
                throw new InvalidOperationException($"کلیدواژه #{keywordId} موجود نیست.");
            if (!keywordIds.Add(keywordId)) throw new InvalidOperationException("کلیدواژه تکراری انتخاب شده است.");
        }
        db.MovieKeywordLinks.RemoveRange(existingKeywords.Where(x => !keywordIds.Contains(x.MetadataKeywordId)));
        foreach (var id in keywordIds)
            if (!existingKeywords.Any(x => x.MetadataKeywordId == id))
                db.MovieKeywordLinks.Add(new MovieKeywordLink { MovieId = movieId, MetadataKeywordId = id });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
