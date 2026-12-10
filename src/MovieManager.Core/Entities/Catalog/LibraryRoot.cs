using System.IO;
namespace MovieManager.Core.Entities;

public sealed class LibraryRoot
{
    public int Id { get; set; }
    public string Path { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool IsEnabled { get; set; } = true;
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastScannedUtc { get; set; }
}
