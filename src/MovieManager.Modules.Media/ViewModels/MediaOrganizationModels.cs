using System;
using System.Collections.Generic;
using System.Linq;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class MediaOrganizationItem
{
    public string MediaKind { get; init; } = "";
    public int FileId { get; init; }
    public string Title { get; init; } = "";
    public int? Year { get; init; }
    public int? SeasonNumber { get; init; }
    public int? EpisodeNumber { get; init; }
    public string EpisodeName { get; init; } = "";
    public string SourcePath { get; init; } = "";
    public long SizeBytes { get; init; }
    public int SubtitleCount { get; init; }
    public string Status { get; set; } = "Ready";
    public string SuggestedPath { get; set; } = "";
    public string SizeDisplay => SizeBytes >= 1024L * 1024 * 1024
        ? $"{SizeBytes / 1024d / 1024 / 1024:0.00} GB"
        : SizeBytes >= 1024L * 1024 ? $"{SizeBytes / 1024d / 1024:0.0} MB" : $"{SizeBytes:N0} B";
}

public sealed class MediaOrganizationFile
{
    public string Kind { get; set; } = "Video";
    public string OriginalPath { get; set; } = "";
    public string DestinationPath { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long SizeBytes { get; set; }
}

public sealed class MediaOrganizationPlan
{
    public string OperationId { get; set; } = Guid.NewGuid().ToString("N");
    public string MediaKind { get; set; } = "";
    public int FileId { get; set; }
    public string Title { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string DestinationPath { get; set; } = "";
    public long SizeBytes { get; set; }
    public List<MediaOrganizationFile> Files { get; set; } = [];
}

public sealed class MediaOrganizationHistoryEntry
{
    public string OperationId { get; set; } = "";
    public string MediaKind { get; set; } = "";
    public int FileId { get; set; }
    public string Title { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string Status { get; set; } = "Planned";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedUtc { get; set; }
    public string? Error { get; set; }
    public List<MediaOrganizationFile> Files { get; set; } = [];
}

public sealed class MediaOrganizationReport
{
    public IReadOnlyList<MediaOrganizationItem> Items { get; init; } = [];
    public int ReadyCount => Items.Count(x => x.Status == "Ready");
    public int MissingCount => Items.Count(x => x.Status == "Missing");
    public long TotalBytes => Items.Sum(x => x.SizeBytes);
}
