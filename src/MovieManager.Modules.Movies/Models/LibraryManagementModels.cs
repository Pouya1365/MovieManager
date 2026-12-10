using System.IO;

namespace MovieManager.Modules.Movies.Models;

public sealed record LibraryRootRow(int Id, string DisplayName, string Path, bool IsEnabled, DateTime? LastScannedUtc);

public sealed class LibraryScanResultRow
{
    public string FileName => Path.GetFileName(FilePath);
    public string FilePath { get; init; } = "";
    public string Status { get; init; } = "";
    public string? Sha256 { get; init; }
    public long? SizeBytes { get; init; }
    public string SizeDisplay => SizeBytes.HasValue
        ? SizeBytes.Value >= 1024L * 1024 * 1024
            ? $"{SizeBytes.Value / 1024d / 1024 / 1024:0.00} GB"
            : $"{SizeBytes.Value / 1024d / 1024:0.0} MB"
        : "—";
    public string HashDisplay => string.IsNullOrWhiteSpace(Sha256)
        ? "Not calculated" : Sha256[..Math.Min(12, Sha256.Length)] + "…";
}
