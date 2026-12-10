using System.IO;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

public sealed class MediaRepairService
{
    public async Task<IReadOnlyList<MediaRepairRow>> FindMissingAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var rows = new List<MediaRepairRow>();

        var files = await db.MovieFiles.AsNoTracking().Include(x => x.Movie).ToListAsync(ct);
        foreach (var file in files.Where(x => string.IsNullOrWhiteSpace(x.FilePath) || !File.Exists(x.FilePath)))
            rows.Add(new MediaRepairRow
            {
                Kind = "Movie file",
                Owner = file.Movie?.TitleLocalized ?? file.Movie?.TitleOriginal ?? $"Movie #{file.MovieId}",
                Asset = "Video",
                MissingPath = file.FilePath,
                RecordId = file.Id
            });

        var subtitleTracks = await db.SubtitleTracks.AsNoTracking().Include(x => x.MovieFile)
            .ThenInclude(x => x!.Movie).ToListAsync(ct);
        foreach (var subtitle in subtitleTracks.Where(x =>
                     string.IsNullOrWhiteSpace(x.FilePath) || !File.Exists(x.FilePath)))
            rows.Add(new MediaRepairRow
            {
                Kind = "Subtitle",
                Owner = subtitle.MovieFile?.Movie?.TitleLocalized ??
                        subtitle.MovieFile?.Movie?.TitleOriginal ?? $"Movie file #{subtitle.MovieFileId}",
                Asset = $"Subtitle · {subtitle.LanguageCode}",
                MissingPath = subtitle.FilePath,
                RecordId = subtitle.Id
            });

        var episodeSubtitles = await db.EpisodeSubtitleTracks.AsNoTracking()
            .Include(x => x.EpisodeFile).ThenInclude(x => x!.Episode)
            .ThenInclude(x => x!.Season).ThenInclude(x => x!.TvSeries).ToListAsync(ct);
        foreach (var subtitle in episodeSubtitles.Where(x =>
                     x.IsExternal && (string.IsNullOrWhiteSpace(x.FilePath) || !File.Exists(x.FilePath))))
            rows.Add(new MediaRepairRow
            {
                Kind = "Episode subtitle",
                Owner = subtitle.EpisodeFile?.Episode?.Name ??
                        subtitle.EpisodeFile?.Episode?.Season?.TvSeries?.TitleOriginal ?? $"Episode file #{subtitle.EpisodeFileId}",
                Asset = $"Subtitle · {subtitle.LanguageCode}",
                MissingPath = subtitle.FilePath ?? "",
                RecordId = subtitle.Id
            });

        var assets = await db.PosterAssets.AsNoTracking().ToListAsync(ct);
        foreach (var asset in assets.Where(x => string.IsNullOrWhiteSpace(x.LocalPath) || !File.Exists(x.LocalPath)))
        {
            var owner = await ResolveOwnerAsync(db, asset.CatalogType, asset.CatalogItemId, ct);
            rows.Add(new MediaRepairRow
            {
                Kind = "Artwork",
                Owner = owner,
                Asset = $"{asset.CatalogType} · {asset.AssetType}",
                MissingPath = asset.LocalPath,
                RecordId = asset.Id
            });
        }

        // Also catch primary artwork paths that were never registered as PosterAsset rows.
        var movies = await db.Movies.AsNoTracking().ToListAsync(ct);
        foreach (var movie in movies)
        {
            AddPrimary("Movie", movie.Id, movie.TitleLocalized ?? movie.TitleOriginal, "Poster", movie.PosterPath);
            AddPrimary("Movie", movie.Id, movie.TitleLocalized ?? movie.TitleOriginal, "Backdrop", movie.BackdropPath);
        }

        var series = await db.TvSeries.AsNoTracking().ToListAsync(ct);
        foreach (var item in series)
            AddPrimary("Series", item.Id, item.TitleLocalized ?? item.TitleOriginal, "Poster", item.PosterPath);

        var people = await db.People.AsNoTracking().ToListAsync(ct);
        foreach (var person in people)
            AddPrimary("Person", person.Id, person.NameLocalized ?? person.Name, "Profile", person.ProfilePath);

        return rows
            .GroupBy(x => $"{x.Kind}|{x.RecordId}|{x.Asset}|{x.MissingPath}", StringComparer.OrdinalIgnoreCase)
            .Select(x => x.First())
            .OrderBy(x => x.Kind).ThenBy(x => x.Owner).ToList();

        void AddPrimary(string type, int id, string owner, string asset, string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || File.Exists(path)) return;
            if (assets.Any(x => x.CatalogType == type && x.CatalogItemId == id &&
                                x.AssetType.Equals(asset, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(x.LocalPath, path, StringComparison.OrdinalIgnoreCase)))
                return;
            rows.Add(new MediaRepairRow
            {
                Kind = "Primary artwork",
                Owner = owner,
                Asset = $"{type} · {asset}",
                MissingPath = path,
                RecordId = id
            });
        }
    }

    public async Task RelinkAsync(MediaRepairRow row, string replacementPath, CancellationToken ct = default)
    {
        if (!File.Exists(replacementPath))
            throw new FileNotFoundException("The selected replacement file does not exist.", replacementPath);

        await using var db = DatabaseBootstrapper.CreateContext();
        if (row.Kind == "Movie file")
        {
            var file = await db.MovieFiles.FirstOrDefaultAsync(x => x.Id == row.RecordId, ct)
                ?? throw new KeyNotFoundException("Movie file record no longer exists.");
            if (!IsVideo(replacementPath))
                throw new InvalidOperationException("Select a supported video file.");
            file.FilePath = Path.GetFullPath(replacementPath);
            file.SizeBytes = new FileInfo(replacementPath).Length;
            file.Container = Path.GetExtension(replacementPath).TrimStart('.').ToLowerInvariant();
            file.LastScannedUtc = null;
        }
        else if (row.Kind == "Subtitle")
        {
            var subtitle = await db.SubtitleTracks.FirstOrDefaultAsync(x => x.Id == row.RecordId, ct)
                ?? throw new KeyNotFoundException("Subtitle record no longer exists.");
            if (!IsSubtitle(replacementPath))
                throw new InvalidOperationException("Select a supported subtitle file.");
            subtitle.FilePath = Path.GetFullPath(replacementPath);
        }
        else if (row.Kind == "Episode subtitle")
        {
            var subtitle = await db.EpisodeSubtitleTracks.FirstOrDefaultAsync(x => x.Id == row.RecordId, ct)
                ?? throw new KeyNotFoundException("Episode subtitle record no longer exists.");
            if (!IsSubtitle(replacementPath))
                throw new InvalidOperationException("Select a supported subtitle file.");
            subtitle.FilePath = Path.GetFullPath(replacementPath);
            subtitle.IsExternal = true;
        }
        else if (row.Kind == "Artwork")
        {
            var asset = await db.PosterAssets.FirstOrDefaultAsync(x => x.Id == row.RecordId, ct)
                ?? throw new KeyNotFoundException("Artwork record no longer exists.");
            ValidateImage(replacementPath);
            asset.LocalPath = Path.GetFullPath(replacementPath);
            asset.Width = null;
            asset.Height = null;
            asset.Sha256 = await ComputeHashAsync(replacementPath, ct);
            UpdatePrimaryPath(db, asset.CatalogType, asset.CatalogItemId, asset.AssetType, asset.LocalPath);
        }
        else if (row.Kind == "Primary artwork")
        {
            ValidateImage(replacementPath);
            UpdatePrimaryPath(db, ParseCatalogType(row.Asset), row.RecordId,
                ParseAssetType(row.Asset), Path.GetFullPath(replacementPath));
        }
        else
        {
            throw new InvalidOperationException("Unsupported repair item.");
        }

        await db.SaveChangesAsync(ct);
    }

    private static void UpdatePrimaryPath(MovieManagerDbContext db, string type, int id, string asset, string path)
    {
        if (type == "Movie")
        {
            var movie = db.Movies.Local.FirstOrDefault(x => x.Id == id);
            if (movie is null) movie = db.Movies.FirstOrDefault(x => x.Id == id);
            if (movie is not null)
            {
                if (asset.Equals("Poster", StringComparison.OrdinalIgnoreCase)) movie.PosterPath = path;
                if (asset.Equals("Backdrop", StringComparison.OrdinalIgnoreCase)) movie.BackdropPath = path;
            }
        }
        else if (type == "Series")
        {
            var item = db.TvSeries.Local.FirstOrDefault(x => x.Id == id);
            if (item is null) item = db.TvSeries.FirstOrDefault(x => x.Id == id);
            if (item is not null && asset.Equals("Poster", StringComparison.OrdinalIgnoreCase))
                item.PosterPath = path;
        }
        else if (type == "Person")
        {
            var person = db.People.Local.FirstOrDefault(x => x.Id == id);
            if (person is null) person = db.People.FirstOrDefault(x => x.Id == id);
            if (person is not null && asset.Equals("Profile", StringComparison.OrdinalIgnoreCase))
                person.ProfilePath = path;
        }
    }

    private static string ParseCatalogType(string asset)
    {
        var split = asset.Split(" · ", StringSplitOptions.TrimEntries);
        return split.Length > 0 ? split[0] : "";
    }

    private static string ParseAssetType(string asset)
    {
        var split = asset.Split(" · ", StringSplitOptions.TrimEntries);
        return split.Length > 1 ? split[1] : "";
    }

    private static async Task<string> ResolveOwnerAsync(MovieManagerDbContext db, string type, int id, CancellationToken ct)
    {
        if (type == "Movie")
            return await db.Movies.Where(x => x.Id == id)
                .Select(x => x.TitleLocalized ?? x.TitleOriginal).FirstOrDefaultAsync(ct) ?? $"Movie #{id}";
        if (type == "Series")
            return await db.TvSeries.Where(x => x.Id == id)
                .Select(x => x.TitleLocalized ?? x.TitleOriginal).FirstOrDefaultAsync(ct) ?? $"Series #{id}";
        if (type == "Person")
            return await db.People.Where(x => x.Id == id)
                .Select(x => x.NameLocalized ?? x.Name).FirstOrDefaultAsync(ct) ?? $"Person #{id}";
        return $"{type} #{id}";
    }

    private static bool IsVideo(string path) =>
        new[] { ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".m4v", ".ts", ".webm" }
            .Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static bool IsSubtitle(string path) =>
        new[] { ".srt", ".ass", ".ssa", ".sub", ".vtt", ".smi" }
            .Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static void ValidateImage(string path)
    {
        if (!new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp" }
            .Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Select a supported image file.");
    }

    private static async Task<string> ComputeHashAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var hash = await System.Security.Cryptography.SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash);
    }
}
