namespace MovieManager.Modules.Settings.Models;

// Compatible with MediaLifecyclePolicy used by the media module.
public sealed class MediaLifecyclePreferences
{
    public int HotDays { get; set; } = 30;
    public int ColdDays { get; set; } = 180;
    public int ArchiveAfterDays { get; set; } = 365;
    public int KeepNewestVersions { get; set; } = 1;
    public string? ArchiveRoot { get; set; }
}
