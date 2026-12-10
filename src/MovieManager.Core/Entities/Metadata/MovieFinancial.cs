namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class MovieFinancial
{
    public int Id { get; set; }
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    // Budget, DomesticGross, InternationalGross, WorldwideGross
    public string FinancialType { get; set; } = "Budget";
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = "USD";
    public string SourceProvider { get; set; } = "TMDB";
    public DateTime? CapturedUtc { get; set; }
}
