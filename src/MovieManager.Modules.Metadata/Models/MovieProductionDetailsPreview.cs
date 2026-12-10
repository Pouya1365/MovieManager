namespace MovieManager.Modules.Metadata.Models;

/// <summary>TMDB production and classification metadata kept in memory until the user confirms import.</summary>
public sealed class MovieProductionDetailsPreview
{
    public int TmdbId { get; init; }
    public List<MovieGenrePreview> Genres { get; init; } = [];
    public List<MovieKeywordPreview> Keywords { get; init; } = [];
    public List<MovieCountryPreview> Countries { get; init; } = [];
    public List<MovieLanguagePreview> Languages { get; init; } = [];
    public List<MovieCertificationPreview> Certifications { get; init; } = [];
    public List<MovieFinancialPreview> Financials { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
    public DateTime RetrievedUtc { get; init; } = DateTime.UtcNow;
}

public sealed record MovieGenrePreview(int? TmdbId, string NameEnglish, string? NamePersian, bool IsSelected = true);
public sealed record MovieKeywordPreview(int? TmdbId, string NameEnglish, string? NamePersian, bool IsSelected = true);
public sealed record MovieCountryPreview(string IsoCode, string NameEnglish, string? NamePersian, bool IsSelected = true);
public sealed record MovieLanguagePreview(string IsoCode, string NameEnglish, string? NamePersian, bool IsOriginal, bool IsSelected = true);
public sealed record MovieCertificationPreview(string CountryCode, string RatingCode, string? Meaning, string Provider, bool IsSelected = true);
public sealed record MovieFinancialPreview(string FinancialType, decimal Amount, string CurrencyCode, string Provider, bool IsSelected = true);
