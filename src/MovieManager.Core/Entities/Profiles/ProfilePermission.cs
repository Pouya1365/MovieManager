namespace MovieManager.Core.Entities;
public sealed class ProfilePermission
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public UserProfile? Profile { get; set; }
    public string ModuleKey { get; set; } = "Movies";
    public bool CanView { get; set; }
    public bool CanEdit { get; set; }
    public bool CanDelete { get; set; }
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
