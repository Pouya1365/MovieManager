using System.IO;
namespace MovieManager.Core.Entities;

public sealed class LibraryScanRun
{
    public int Id { get; set; }
    public int? LibraryRootId { get; set; }
    public string RootPath { get; set; } = "";
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedUtc { get; set; }
    public int FilesFound { get; set; }
    public int NewFiles { get; set; }
    public int MissingFiles { get; set; }
    public int DuplicateGroups { get; set; }
    public string Status { get; set; } = "Running";
    public string? ErrorMessage { get; set; }
}
