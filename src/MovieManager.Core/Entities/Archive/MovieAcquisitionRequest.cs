namespace MovieManager.Core.Entities;
public sealed class MovieAcquisitionRequest
{
    public long Id { get; set; }
    public int ProfileId { get; set; }
    public int MovieId { get; set; }
    public string Status { get; set; } = "Wanted";
    public string Priority { get; set; } = "Normal";
    public string? PreferredEdition { get; set; }
    public decimal? TargetPrice { get; set; }
    public string? CurrencyCode { get; set; }
    public DateTime? TargetDateUtc { get; set; }
    public string? SourceUrl { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
