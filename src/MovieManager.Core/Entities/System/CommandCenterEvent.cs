namespace MovieManager.Core.Entities;
public sealed class CommandCenterEvent
{
    public long Id { get; set; }
    public string Severity { get; set; } = "Info";
    public string Area { get; set; } = "System";
    public string Message { get; set; } = "";
    public bool IsResolved { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ResolvedUtc { get; set; }
}
