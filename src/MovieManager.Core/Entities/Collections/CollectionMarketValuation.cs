namespace MovieManager.Core.Entities;
public sealed class CollectionMarketValuation
{
    public long Id { get; set; }
    public int ProfileId { get; set; }
    public int? CollectionId { get; set; }
    public string CatalogType { get; set; } = "Collection";
    public int? CatalogItemId { get; set; }
    public decimal EstimatedValue { get; set; }
    public decimal? PurchaseCost { get; set; }
    public string CurrencyCode { get; set; } = "USD";
    public string ConditionGrade { get; set; } = "Unknown";
    public string ValuationMethod { get; set; } = "ManualEstimate";
    public string? SourceName { get; set; }
    public string? SourceUrl { get; set; }
    public DateTime ValuedUtc { get; set; } = DateTime.UtcNow;
    public string? Notes { get; set; }
}
