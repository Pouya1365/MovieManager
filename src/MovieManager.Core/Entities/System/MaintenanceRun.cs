namespace MovieManager.Core.Entities;
public sealed class MaintenanceRun
{
    public long Id { get; set; }
    public string JobKey { get; set; } = "";
    public string Status { get; set; } = "Completed";
    public string Summary { get; set; } = "";
    public string? DetailsJson { get; set; }
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedUtc { get; set; }
}
