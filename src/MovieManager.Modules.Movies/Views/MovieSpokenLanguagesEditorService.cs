using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Movies.Views;

/// <summary>
/// Loads and updates the full spoken-language list independently of the original-language field.
/// Called only when the user explicitly changes the list in the metadata editor.
/// </summary>
internal static class MovieSpokenLanguagesEditorService
{
    public static async Task<string> GetAsync(int movieId)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var codes = await db.MovieLanguageLinks.AsNoTracking()
            .Where(x => x.MovieId == movieId)
            .Select(x => x.LanguageCode)
            .OrderBy(x => x)
            .ToListAsync();
        return string.Join(", ", codes.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    public static async Task SaveAsync(int movieId, string codes)
    {
        var requested = codes
            .Split(new[] { ',', '،', ';', '|', ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (requested.Any(x => x.Length is < 2 or > 3 || !x.All(c => c is >= 'a' and <= 'z')))
            throw new ArgumentException("زبان‌های گفتاری باید کد ISO دو یا سه حرفی مانند en, fa, fr باشند.");

        await using var db = DatabaseBootstrapper.CreateContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var movie = await db.Movies.AsNoTracking().Where(x => x.Id == movieId)
            .FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("فیلم برای ذخیره زبان‌ها پیدا نشد.");
        var original = movie.OriginalLanguage?.Trim().ToLowerInvariant();
        var wanted = new HashSet<string>(requested, StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(original)) wanted.Add(original);

        var existing = await db.MovieLanguageLinks.Where(x => x.MovieId == movieId).ToListAsync();
        db.MovieLanguageLinks.RemoveRange(existing.Where(x => !wanted.Contains(x.LanguageCode)));
        foreach (var code in wanted)
        {
            var language = await db.SpokenLanguages.FirstOrDefaultAsync(x => x.IsoCode == code);
            if (language is null)
            {
                db.SpokenLanguages.Add(new SpokenLanguage { IsoCode = code, NameEnglish = code });
                await db.SaveChangesAsync();
            }
            var link = existing.FirstOrDefault(x => string.Equals(x.LanguageCode, code, StringComparison.OrdinalIgnoreCase));
            if (link is null)
                db.MovieLanguageLinks.Add(new MovieLanguageLink
                {
                    MovieId = movieId, LanguageCode = code, IsOriginal = code == original
                });
            else
                link.IsOriginal = code == original;
        }
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }
}
