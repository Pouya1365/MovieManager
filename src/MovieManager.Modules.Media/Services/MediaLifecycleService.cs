using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Creates a non-destructive lifecycle plan. It never moves or deletes media files.
/// Age is measured from the catalog's indexed/imported timestamp, not filesystem last-access time.
/// </summary>
public sealed class MediaLifecycleService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string PolicyPath => Path.Combine(DatabaseBootstrapper.DataDirectory,
        "Settings", "media-lifecycle-policy.json");

    public async Task<MediaLifecyclePolicy> LoadPolicyAsync(CancellationToken ct = default)
    {
        if (!File.Exists(PolicyPath)) return new MediaLifecyclePolicy();
        try
        {
            var json = await File.ReadAllTextAsync(PolicyPath, ct);
            return JsonSerializer.Deserialize<MediaLifecyclePolicy>(json) ?? new MediaLifecyclePolicy();
        }
        catch (JsonException) { return new MediaLifecyclePolicy(); }
    }

    public async Task SavePolicyAsync(MediaLifecyclePolicy policy, CancellationToken ct = default)
    {
        Validate(policy);
        var directory = Path.GetDirectoryName(PolicyPath)!;
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(PolicyPath, JsonSerializer.Serialize(policy, JsonOptions), ct);
    }

    public async Task<IReadOnlyList<string>> GetStorageRootsAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.LibraryRoots.AsNoTracking().Where(x => x.IsEnabled)
            .OrderBy(x => x.DisplayName).Select(x => x.Path).ToListAsync(ct);
    }

    public async Task<MediaLifecyclePlan> BuildPlanAsync(
        MediaLifecyclePolicy policy, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        Validate(policy);
        await using var db = DatabaseBootstrapper.CreateContext();
        var records = new List<LifecycleSource>();

        progress?.Report("Loading movie file versions…");
        records.AddRange(await db.MovieFiles.AsNoTracking().Select(x => new LifecycleSource
        {
            MediaKind = "Movie",
            Title = x.Movie!.TitleLocalized ?? x.Movie.TitleOriginal,
            GroupKey = $"Movie:{x.MovieId}",
            FilePath = x.FilePath,
            SizeBytes = x.SizeBytes ?? 0,
            IndexedUtc = x.LastScannedUtc ?? DateTime.MinValue
        }).ToListAsync(ct));

        progress?.Report("Loading episode file versions…");
        records.AddRange(await db.EpisodeFiles.AsNoTracking().Select(x => new LifecycleSource
        {
            MediaKind = "Episode",
            Title = (x.Episode!.Season!.TvSeries!.TitleLocalized ??
                     x.Episode.Season.TvSeries.TitleOriginal) +
                    $" · S{x.Episode.Season.SeasonNumber:00}E{x.Episode.EpisodeNumber:00}" +
                    (string.IsNullOrWhiteSpace(x.Episode.Name) ? "" : $" · {x.Episode.Name}"),
            GroupKey = $"Episode:{x.EpisodeId}",
            FilePath = x.FilePath,
            SizeBytes = x.SizeBytes ?? 0,
            IndexedUtc = x.ImportedUtc
        }).ToListAsync(ct));

        var now = DateTime.UtcNow;
        var rows = new List<MediaLifecycleRow>();
        foreach (var group in records.GroupBy(x => x.GroupKey, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var ordered = group.OrderByDescending(x => x.IndexedUtc).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                var source = ordered[i];
                var ageDays = source.IndexedUtc == DateTime.MinValue
                    ? int.MaxValue : Math.Max(0, (int)(now - source.IndexedUtc).TotalDays);
                var tier = ageDays <= policy.HotDays ? "Hot"
                    : ageDays >= policy.ColdDays ? "Cold" : "Warm";
                var archiveCandidate = ageDays >= policy.ArchiveAfterDays &&
                                       i >= policy.KeepNewestVersions;
                var recommendation = archiveCandidate
                    ? "Archive candidate; review subtitles, references and backup before moving."
                    : i < policy.KeepNewestVersions
                        ? "Retain as one of the newest catalog versions."
                        : tier == "Cold"
                            ? "Cold storage candidate; retain unless a reviewed archive plan is approved."
                            : "Retain in current storage tier.";

                var proposed = "";
                if (archiveCandidate && !string.IsNullOrWhiteSpace(policy.ArchiveRoot))
                {
                    var safeName = Path.GetFileName(source.FilePath);
                    proposed = Path.Combine(policy.ArchiveRoot, source.MediaKind,
                        SanitizeSegment(source.Title), safeName);
                }

                rows.Add(new MediaLifecycleRow
                {
                    MediaKind = source.MediaKind,
                    Title = source.Title,
                    FilePath = source.FilePath,
                    GroupKey = source.GroupKey,
                    IndexedUtc = source.IndexedUtc,
                    VersionNumber = i + 1,
                    SizeBytes = source.SizeBytes,
                    LifecycleTier = tier,
                    Recommendation = recommendation,
                    ProposedArchivePath = proposed,
                    IsArchiveCandidate = archiveCandidate
                });
            }
        }

        progress?.Report("Lifecycle plan ready. No media files were changed.");
        return new MediaLifecyclePlan
        {
            GeneratedUtc = now,
            DestinationRoot = policy.ArchiveRoot ?? "",
            Rows = rows.OrderByDescending(x => x.IsArchiveCandidate)
                .ThenBy(x => x.LifecycleTier, StringComparer.Ordinal)
                .ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase).ToList()
        };
    }

    private static void Validate(MediaLifecyclePolicy policy)
    {
        if (policy.HotDays < 0 || policy.ColdDays <= policy.HotDays ||
            policy.ArchiveAfterDays < policy.ColdDays || policy.KeepNewestVersions < 1)
            throw new ArgumentException("Policy must satisfy: 0 ≤ Hot days < Cold days ≤ Archive days, and keep at least one newest version.");
        if (!string.IsNullOrWhiteSpace(policy.ArchiveRoot) && !Path.IsPathFullyQualified(policy.ArchiveRoot))
            throw new ArgumentException("Archive destination must be an absolute path.");
    }

    private static string SanitizeSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(value.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(safe) ? "Unknown" : safe;
    }

    private sealed class LifecycleSource
    {
        public string MediaKind { get; init; } = "";
        public string Title { get; init; } = "";
        public string GroupKey { get; init; } = "";
        public string FilePath { get; init; } = "";
        public long SizeBytes { get; init; }
        public DateTime IndexedUtc { get; init; }
    }
}
