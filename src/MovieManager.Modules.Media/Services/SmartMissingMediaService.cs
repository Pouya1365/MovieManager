using System.IO;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Media.Services;

public sealed record MissingMediaFinding(
    string Category,
    string Severity,
    string Title,
    string Details,
    string FilePath,
    string SuggestedAction);

public sealed class SmartMissingMediaReport
{
    public IReadOnlyList<MissingMediaFinding> Findings { get; init; } = [];
    public int MissingVideoCount => Findings.Count(x => x.Category.Contains("Video", StringComparison.OrdinalIgnoreCase));
    public int OfflineRootCount => Findings.Count(x => x.Category == "Offline storage");
    public int MissingSubtitleCount => Findings.Count(x => x.Category.Contains("Subtitle", StringComparison.OrdinalIgnoreCase));
    public int MissingArtworkCount => Findings.Count(x => x.Category.Contains("Artwork", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Read-only reconciliation of catalog entries and their indexed media assets.
/// It deliberately distinguishes disconnected roots from missing files and never mutates files or catalog rows.
/// </summary>
public sealed class SmartMissingMediaService
{
    public async Task<SmartMissingMediaReport> AuditAsync(CancellationToken cancellationToken = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var findings = new List<MissingMediaFinding>();

        var roots = await db.LibraryRoots.AsNoTracking()
            .Select(x => new RootSnapshot(x.Path, x.DisplayName, x.IsEnabled))
            .ToListAsync(cancellationToken);

        var movies = await db.Movies.AsNoTracking()
            .Select(x => new MovieSnapshot(x.Id, x.TitleLocalized, x.TitleOriginal))
            .ToListAsync(cancellationToken);
        var movieFileIds = await db.MovieFiles.AsNoTracking()
            .Select(x => new { x.Id, x.MovieId, x.FilePath })
            .ToListAsync(cancellationToken);
        var movieFileLookup = movieFileIds.ToDictionary(x => x.Id, x => x);
        var movieTitleLookup = movies.ToDictionary(x => x.Id, x => DisplayTitle(x.LocalizedTitle, x.OriginalTitle));
        var todayLocal = DateTime.Today;
        var movieSubtitles = await db.SubtitleTracks.AsNoTracking()
            .Select(x => new { x.MovieFileId, x.FilePath, x.LanguageCode })
            .ToListAsync(cancellationToken);

        var filesByMovie = movieFileIds.GroupBy(x => x.MovieId).ToDictionary(x => x.Key, x => x.ToList());
        foreach (var movie in movies)
        {
            var title = DisplayTitle(movie.LocalizedTitle, movie.OriginalTitle);
            if (!filesByMovie.TryGetValue(movie.Id, out var indexedFiles) || indexedFiles.Count == 0)
            {
                findings.Add(new MissingMediaFinding(
                    "Video not indexed", "Info", title,
                    "The movie exists in the catalog but has no indexed video file. This may be intentional for a metadata-only entry.",
                    "", "Scan the relevant library root or import a video file if this movie should be stored locally."));
                continue;
            }

            foreach (var file in indexedFiles)
            {
                if (File.Exists(file.FilePath)) continue;
                var offlineRoot = FindOfflineRoot(file.FilePath, roots);
                findings.Add(offlineRoot is null
                    ? new MissingMediaFinding("Missing video file", "Warning", title,
                        "An indexed movie file path does not currently exist.", file.FilePath,
                        "Check whether the file was moved or renamed. Run a library rescan before changing the catalog.")
                    : new MissingMediaFinding("Offline storage", "Notice", title,
                        $"The indexed path belongs to unavailable library root '{offlineRoot.DisplayName}'. This is not classified as a confirmed missing file.",
                        file.FilePath, "Reconnect the drive or network share, then refresh this report."));
            }
        }

        var episodes = await db.Episodes.AsNoTracking()
            .Where(x => x.AirDate != null && x.AirDate.Value.Date <= todayLocal)
            .Select(x => new EpisodeSnapshot(
                x.Id, x.SeasonId, x.EpisodeNumber, x.Name,
                x.Season == null ? null : x.Season.SeasonNumber,
                x.Season == null || x.Season.TvSeries == null ? null : x.Season.TvSeries.TitleLocalized,
                x.Season == null || x.Season.TvSeries == null ? null : x.Season.TvSeries.TitleOriginal,
                x.AirDate))
            .ToListAsync(cancellationToken);
        var episodeFiles = await db.EpisodeFiles.AsNoTracking()
            .Select(x => new EpisodeFileSnapshot(x.EpisodeId, x.FilePath))
            .ToListAsync(cancellationToken);
        var episodeSubtitles = await db.EpisodeSubtitleTracks.AsNoTracking()
            .Where(x => x.IsExternal && x.FilePath != null && x.FilePath != "")
            .Select(x => new { x.EpisodeFileId, x.FilePath, x.LanguageCode })
            .ToListAsync(cancellationToken);
        var episodeFileRows = await db.EpisodeFiles.AsNoTracking()
            .Select(x => new { x.Id, x.EpisodeId, x.FilePath })
            .ToListAsync(cancellationToken);
        var filesByEpisode = episodeFiles.GroupBy(x => x.EpisodeId).ToDictionary(x => x.Key, x => x.ToList());

        foreach (var episode in episodes)
        {
            var seriesTitle = DisplayTitle(episode.SeriesLocalized, episode.SeriesOriginal);
            var title = $"{seriesTitle} · S{episode.SeasonNumber ?? 0:00}E{episode.EpisodeNumber:00}" +
                        (string.IsNullOrWhiteSpace(episode.Name) ? "" : $" · {episode.Name}");
            if (!filesByEpisode.TryGetValue(episode.Id, out var indexedFiles) || indexedFiles.Count == 0)
            {
                findings.Add(new MissingMediaFinding(
                    "Episode video not indexed", "Info", title,
                    $"This episode aired on {episode.AirDate:yyyy-MM-dd} but has no indexed video file.",
                    "", "Scan the series library root or import the episode if it is part of your collection."));
                continue;
            }

            foreach (var file in indexedFiles)
            {
                if (File.Exists(file.FilePath)) continue;
                var offlineRoot = FindOfflineRoot(file.FilePath, roots);
                findings.Add(offlineRoot is null
                    ? new MissingMediaFinding("Missing episode video", "Warning", title,
                        "An indexed episode file path does not currently exist.", file.FilePath,
                        "Check for a moved or renamed file, then rescan the series folder.")
                    : new MissingMediaFinding("Offline storage", "Notice", title,
                        $"The indexed path belongs to unavailable library root '{offlineRoot.DisplayName}'.", file.FilePath,
                        "Reconnect the drive or network share, then refresh this report."));
            }
        }

        // Only explicitly indexed external subtitle files are checked. Embedded subtitle streams are not misreported.
        foreach (var subtitle in movieSubtitles)
        {
            if (string.IsNullOrWhiteSpace(subtitle.FilePath) || File.Exists(subtitle.FilePath)) continue;
            if (!movieFileLookup.TryGetValue(subtitle.MovieFileId, out var movieFile) ||
                !movieTitleLookup.TryGetValue(movieFile.MovieId, out var movieTitle)) continue;
            var offlineRoot = FindOfflineRoot(subtitle.FilePath, roots);
            findings.Add(offlineRoot is null
                ? new MissingMediaFinding("Missing external subtitle", "Notice", movieTitle,
                    $"Indexed {subtitle.LanguageCode} subtitle file does not exist.", subtitle.FilePath,
                    "Search for a matching subtitle or relink the correct subtitle file.")
                : new MissingMediaFinding("Offline storage", "Notice", movieTitle,
                    "Subtitle path belongs to an unavailable library root.", subtitle.FilePath,
                    "Reconnect the storage before checking this subtitle again."));
        }

        var episodeFileLookup = episodeFileRows.ToDictionary(x => x.Id, x => x);
        var episodeLookup = episodes.ToDictionary(x => x.Id, x => x);
        foreach (var subtitle in episodeSubtitles)
        {
            if (string.IsNullOrWhiteSpace(subtitle.FilePath) || File.Exists(subtitle.FilePath)) continue;
            if (!episodeFileLookup.TryGetValue(subtitle.EpisodeFileId, out var episodeFile)) continue;
            if (episodeFile is null) continue;
            if (!episodeLookup.TryGetValue(episodeFile.EpisodeId, out var episode)) continue;
            var title = $"{DisplayTitle(episode.SeriesLocalized, episode.SeriesOriginal)} · S{episode.SeasonNumber ?? 0:00}E{episode.EpisodeNumber:00}";
            var offlineRoot = FindOfflineRoot(subtitle.FilePath, roots);
            findings.Add(offlineRoot is null
                ? new MissingMediaFinding("Missing episode subtitle", "Notice", title,
                    $"Indexed external {subtitle.LanguageCode} subtitle file does not exist.", subtitle.FilePath,
                    "Search for a matching subtitle or relink the correct subtitle file.")
                : new MissingMediaFinding("Offline storage", "Notice", title,
                    "Subtitle path belongs to an unavailable library root.", subtitle.FilePath,
                    "Reconnect the storage before checking this subtitle again."));
        }

        var series = await db.TvSeries.AsNoTracking()
            .Select(x => new { x.Id, x.TitleLocalized, x.TitleOriginal })
            .ToListAsync(cancellationToken);
        var seriesTitleLookup = series.ToDictionary(x => x.Id, x => DisplayTitle(x.TitleLocalized, x.TitleOriginal));

        var posterAssets = await db.PosterAssets.AsNoTracking()
            .Where(x => x.LocalPath != null && x.LocalPath != "")
            .Select(x => new { x.CatalogType, x.CatalogItemId, x.AssetType, x.LocalPath })
            .ToListAsync(cancellationToken);
        foreach (var asset in posterAssets)
        {
            if (File.Exists(asset.LocalPath)) continue;
            string? title = null;
            if (asset.CatalogType.Equals("Movie", StringComparison.OrdinalIgnoreCase) && movieTitleLookup.TryGetValue(asset.CatalogItemId, out var movieTitle))
                title = movieTitle;
            else if ((asset.CatalogType.Equals("Series", StringComparison.OrdinalIgnoreCase) ||
                      asset.CatalogType.Equals("TvSeries", StringComparison.OrdinalIgnoreCase)) &&
                     seriesTitleLookup.TryGetValue(asset.CatalogItemId, out var seriesTitle))
                title = seriesTitle;
            if (title is null) continue;
            var offlineRoot = FindOfflineRoot(asset.LocalPath, roots);
            findings.Add(offlineRoot is null
                ? new MissingMediaFinding("Missing artwork file", "Notice", title,
                    $"Indexed local {asset.AssetType} asset does not exist.", asset.LocalPath,
                    "Re-download the artwork from its recorded source or remove the stale artwork reference after review.")
                : new MissingMediaFinding("Offline storage", "Notice", title,
                    "Artwork path belongs to an unavailable library root.", asset.LocalPath,
                    "Reconnect the storage before checking this artwork again."));
        }

        return new SmartMissingMediaReport
        {
            Findings = findings.OrderByDescending(x => SeverityOrder(x.Severity))
                .ThenBy(x => x.Category, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }

    private static RootSnapshot? FindOfflineRoot(string path, IReadOnlyList<RootSnapshot> roots)
    {
        var match = roots.Where(x => IsWithin(path, x.Path))
            .OrderByDescending(x => x.Path.Length).FirstOrDefault();
        if (match is null) return null;
        return !Directory.Exists(match.Path) ? match : null;
    }

    private static bool IsWithin(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) return false;
        try
        {
            var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return fullPath.Equals(fullRoot, StringComparison.OrdinalIgnoreCase) ||
                   fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        { return path.StartsWith(root, StringComparison.OrdinalIgnoreCase); }
    }

    private static string DisplayTitle(string? localized, string? original) =>
        !string.IsNullOrWhiteSpace(localized) ? localized! : original ?? "Untitled";

    private static int SeverityOrder(string severity) => severity switch
    { "Warning" => 3, "Notice" => 2, _ => 1 };

    private sealed record RootSnapshot(string Path, string DisplayName, bool IsEnabled);
    private sealed record MovieSnapshot(int Id, string? LocalizedTitle, string OriginalTitle);
    private sealed record EpisodeSnapshot(int Id, int SeasonId, int EpisodeNumber, string? Name, int? SeasonNumber,
        string? SeriesLocalized, string? SeriesOriginal, DateTime? AirDate);
    private sealed record EpisodeFileSnapshot(int EpisodeId, string FilePath);
}
