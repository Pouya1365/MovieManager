using System;
using System.Collections.Generic;
using System.IO;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class MediaMigrationCandidate
{
    public string MediaKind { get; init; } = "";
    public int FileId { get; init; }
    public string Title { get; init; } = "";
    public string SourcePath { get; init; } = "";
    public long SizeBytes { get; init; }
    public string SizeDisplay => SizeBytes >= 1024L * 1024 * 1024
        ? $"{SizeBytes / 1024d / 1024 / 1024:0.00} GB"
        : SizeBytes >= 1024L * 1024 ? $"{SizeBytes / 1024d / 1024:0.0} MB" : $"{SizeBytes:N0} B";
}

public sealed class MediaMigrationPlan
{
    public string OperationId { get; init; } = Guid.NewGuid().ToString("N");
    public string MediaKind { get; init; } = "";
    public int FileId { get; init; }
    public string Title { get; init; } = "";
    public string SourcePath { get; init; } = "";
    public string DestinationPath { get; init; } = "";
    public long SizeBytes { get; init; }
    public string SourceSha256 { get; init; } = "";
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public string Status { get; set; } = "Planned";
}

public sealed class MediaMigrationHistoryEntry
{
    public string OperationId { get; set; } = "";
    public string MediaKind { get; set; } = "";
    public int FileId { get; set; }
    public string Title { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string DestinationPath { get; set; } = "";
    public string SourceSha256 { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public string Status { get; set; } = "Planned";
    public string? Error { get; set; }
}


public sealed class MediaMigrationQueueItem
{
    public string QueueId { get; set; } = Guid.NewGuid().ToString("N");
    public string MediaKind { get; set; } = "";
    public int FileId { get; set; }
    public string Title { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public long SizeBytes { get; set; }
    public string DestinationRoot { get; set; } = "";
    public int Priority { get; set; }
    public int Attempts { get; set; }
    public string Status { get; set; } = "Pending";
    public string? Error { get; set; }
    public string? OperationId { get; set; }
}

public sealed class MediaMigrationQueueState
{
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public string Status { get; set; } = "Idle";
    public IReadOnlyList<MediaMigrationQueueItem> Items { get; set; } = [];
}
