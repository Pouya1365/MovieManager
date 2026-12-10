using System;
using System.Collections.Generic;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class MediaCleanupCandidate
{
    public string Title { get; init; } = "";
    public string OriginalPath { get; init; } = "";
    public long SizeBytes { get; init; }
    public string Details { get; init; } = "";
    public string SizeDisplay => SizeBytes >= 1024L * 1024 * 1024
        ? $"{SizeBytes / 1024d / 1024 / 1024:0.00} GB"
        : SizeBytes >= 1024L * 1024 ? $"{SizeBytes / 1024d / 1024:0.0} MB" : $"{SizeBytes:N0} B";
}

public sealed class MediaQuarantineEntry
{
    public string OperationId { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string OriginalPath { get; set; } = "";
    public string QuarantinePath { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? RestoredUtc { get; set; }
    public string Status { get; set; } = "Quarantined";
    public string? Error { get; set; }
    public string SizeDisplay => SizeBytes >= 1024L * 1024 * 1024
        ? $"{SizeBytes / 1024d / 1024 / 1024:0.00} GB"
        : SizeBytes >= 1024L * 1024 ? $"{SizeBytes / 1024d / 1024:0.0} MB" : $"{SizeBytes:N0} B";
}
