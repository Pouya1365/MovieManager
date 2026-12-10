namespace MovieManager.Core.Entities;
public static class AuditActorContext
{
    public static int? ProfileId { get; set; }
    public static string SourceProvider { get; set; } = "Manual";
    public static string? SuppressedEntityType { get; set; }
}
