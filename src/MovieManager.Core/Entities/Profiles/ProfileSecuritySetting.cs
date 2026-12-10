namespace MovieManager.Core.Entities;
public sealed class ProfileSecuritySetting
{
    public int ProfileId { get; set; }
    public UserProfile? Profile { get; set; }
    public string Role { get; set; } = "Standard"; // Administrator, Standard, ReadOnly
    public bool IsEnabled { get; set; } = true;
    public string? PinSalt { get; set; }
    public string? PinHash { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
