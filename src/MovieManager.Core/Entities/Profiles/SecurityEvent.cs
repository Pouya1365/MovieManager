namespace MovieManager.Core.Entities;
public sealed class SecurityEvent
{
    public long Id { get; set; }
    public int? ProfileId { get; set; }
    public string EventType { get; set; } = "Info";
    public string Description { get; set; } = "";
    public string? DetailsJson { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
