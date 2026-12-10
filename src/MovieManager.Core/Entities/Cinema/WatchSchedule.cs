namespace MovieManager.Core.Entities;
public sealed class WatchSchedule
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public string Title { get; set; } = "";
    public string CatalogType { get; set; } = "Movie";
    public int? CatalogItemId { get; set; }
    public DateTime PlannedStartUtc { get; set; }
    public int DurationMinutes { get; set; } = 120;
    public string Status { get; set; } = "Planned";
    public string? Notes { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
