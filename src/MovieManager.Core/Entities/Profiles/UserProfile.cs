using System.IO;
namespace MovieManager.Core.Entities;

public sealed class UserProfile
{
    public int Id { get; set; }
    public string SyncKey { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = "Default";
    public string? AvatarPath { get; set; }
    public string PreferredLanguage { get; set; } = "fa";
    public string PreferredTheme { get; set; } = "Dark";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    // Safe fallback for controls that bind the entity without an explicit display template.
    // WPF otherwise falls back to the CLR type name (MovieManager.Core.Entities.UserProfile).
    public override string ToString() =>
        string.IsNullOrWhiteSpace(DisplayName) ? $"Profile #{Id}" : DisplayName;
}
