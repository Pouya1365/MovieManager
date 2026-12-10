using System.IO;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Combines the existing media-quality and media-integrity analyzers into one
/// read-only library audit. Exact duplicate hashing is an explicit second operation.
/// </summary>
public sealed class MediaLibraryIntelligenceService
{
    private readonly MediaQualityService _quality = new();
    private readonly MediaIntegrityService _integrity = new();

    public async Task<MediaLibraryIntelligenceReport> AuditAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        progress?.Report("Analyzing registered movie and episode media...");
        var quality = await _quality.AnalyzeAsync(progress, ct);
        ct.ThrowIfCancellationRequested();

        progress?.Report("Auditing video, subtitle and artwork paths...");
        var integrity = await _integrity.ScanAsync(progress, ct);

        var rows = new List<MediaLibraryIntelligenceRow>(
            quality.Rows.Count + integrity.Rows.Count);

        foreach (var item in quality.Rows)
        {
            rows.Add(new MediaLibraryIntelligenceRow
            {
                Category = item.MediaKind,
                Status = item.AnalysisStatus,
                Owner = item.Title,
                FilePath = item.FilePath,
                Details = $"{item.Resolution} · {item.VideoCodec} · {item.AudioCodec} · " +
                          $"{item.DynamicRange} · {item.BitDepth?.ToString() ?? "?"}-bit · " +
                          $"{item.AudioStreamCount} audio track(s) · {item.SubtitleStreamCount} subtitle track(s)" +
                          (string.IsNullOrWhiteSpace(item.AudioTrackDetails) ? "" : " · Audio: " + item.AudioTrackDetails) +
                          (string.IsNullOrWhiteSpace(item.SubtitleTrackDetails) ? "" : " · Subtitles: " + item.SubtitleTrackDetails),
                Quality = item.QualityLabel,
                QualityScore = item.QualityScore,
                Recommendation = item.RecommendationLabel,
                RecommendationReason = item.RecommendationReason,
                AlternativeSavingsBytes = item.PotentialSavingsBytes,
                SizeBytes = item.FileSizeBytes
            });
        }

        foreach (var item in integrity.Rows)
        {
            rows.Add(new MediaLibraryIntelligenceRow
            {
                Category = item.Kind,
                Status = item.Status,
                Owner = item.Owner,
                FilePath = item.FilePath,
                Details = item.Details,
                SizeBytes = item.ActualSizeBytes ?? item.RecordedSizeBytes ?? 0
            });
        }

        var mediaRows = quality.Rows;
        var assetRows = integrity.Rows;
        var totalAssets = assetRows.Count;
        var unhealthy = integrity.MissingCount + integrity.ChangedCount +
                        integrity.UnavailableCount + integrity.DuplicatePathCount;
        var healthScore = totalAssets == 0 ? 0 :
            Math.Clamp((int)Math.Round(100d * (totalAssets - unhealthy) / totalAssets), 0, 100);

        var totalBytes = assetRows
            .Where(x => x.Status == "Healthy" && x.ActualSizeBytes.HasValue)
            .Sum(x => Math.Max(0, x.ActualSizeBytes!.Value));

        return new MediaLibraryIntelligenceReport
        {
            Rows = rows,
            MediaFileCount = mediaRows.Count,
            AnalyzedFileCount = quality.AnalyzedCount,
            HealthyAssetCount = integrity.HealthyCount,
            MissingAssetCount = integrity.MissingCount,
            ChangedAssetCount = integrity.ChangedCount,
            UnavailableAssetCount = integrity.UnavailableCount + integrity.DuplicatePathCount,
            InvalidMediaCount = quality.InvalidCount,
            TotalIndexedBytes = totalBytes,
            HealthScore = healthScore,
            HasAssetData = totalAssets > 0
        };
    }

    public async Task<MediaLibraryDuplicateReport> FindExactDuplicatesAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var groups = await _quality.FindExactDuplicatesAsync(progress, ct);
        var rows = groups.SelectMany(group => group.FilePaths.Select((path, index) =>
            new MediaLibraryIntelligenceRow
            {
                Category = "Exact duplicate",
                Status = "Duplicate content",
                Owner = Path.GetFileName(path),
                FilePath = path,
                Details = $"SHA-256: {group.Sha256} · {group.Count} byte-identical copies",
                SizeBytes = group.SizeBytes,
                PotentialSavingsBytes = index == 0 ? 0 : group.SizeBytes
            })).ToList();

        return new MediaLibraryDuplicateReport
        {
            Rows = rows,
            GroupCount = groups.Count,
            DuplicateFileCount = groups.Sum(x => x.Count),
            ReclaimableBytes = groups.Sum(x => x.SizeBytes * Math.Max(0, x.Count - 1))
        };
    }
}
