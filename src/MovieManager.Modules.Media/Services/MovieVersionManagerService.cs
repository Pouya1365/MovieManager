using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;
using MovieManager.Modules.Profiles.Services;

namespace MovieManager.Modules.Media.Services;

public sealed class MovieVersionManagerService
{
    private const string PreferenceType = "PreferredMovieFile";

    public async Task<MovieVersionCompareResult> GetComparisonAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movie = await db.Movies.AsNoTracking().FirstOrDefaultAsync(x => x.Id == movieId, ct)
            ?? throw new KeyNotFoundException("Movie was not found.");

        var profile = ActiveProfileContext.Current;
        if (profile is null)
            profile = await db.UserProfiles.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        if (profile is null)
            throw new InvalidOperationException("Create or select a user profile before managing preferred versions.");

        var preferenceKey = $"movie:{movieId}";
        var preferredFileId = await db.ProfileFavorites.AsNoTracking()
            .Where(x => x.ProfileId == profile.Id && x.FavoriteType == PreferenceType && x.Value == preferenceKey)
            .Select(x => x.TargetId).FirstOrDefaultAsync(ct);

        var files = await (
            from file in db.MovieFiles.AsNoTracking()
            where file.MovieId == movieId
            join version in db.MovieVersions.AsNoTracking()
                on file.MovieVersionId equals (int?)version.Id into versionJoin
            from version in versionJoin.DefaultIfEmpty()
            select new
            {
                file.Id, file.MovieVersionId, file.FilePath, file.SizeBytes, file.Resolution,
                file.VideoCodec, VersionLabel = version == null ? "Theatrical" : version.Label,
                Edition = version == null ? null : version.Edition,
                DynamicRange = version == null ? "Unknown" : version.DynamicRange
            }).ToListAsync(ct);

        var rows = new List<MovieVersionCompareRow>();
        foreach (var file in files)
        {
            var audio = await db.AudioTracks.AsNoTracking().Where(x => x.MovieFileId == file.Id)
                .Select(x => (x.LanguageCode ?? "und") + " · " + (x.Codec ?? "unknown") +
                    (x.IsDubbed ? " · Dub" : "")).ToListAsync(ct);
            var subtitles = await db.SubtitleTracks.AsNoTracking().Where(x => x.MovieFileId == file.Id)
                .Select(x => x.LanguageCode + (x.IsForced ? " · Forced" : "")).ToListAsync(ct);

            rows.Add(new MovieVersionCompareRow
            {
                FileId = file.Id,
                MovieVersionId = file.MovieVersionId,
                FilePath = file.FilePath,
                VersionLabel = file.VersionLabel,
                Edition = file.Edition,
                Resolution = file.Resolution ?? "Unknown",
                VideoCodec = file.VideoCodec ?? "Unknown",
                DynamicRange = file.DynamicRange ?? "Unknown",
                SizeBytes = file.SizeBytes ?? 0,
                AudioTracks = string.Join(", ", audio),
                SubtitleTracks = string.Join(", ", subtitles),
                TechnicalScore = Score(file.Resolution, file.VideoCodec, file.DynamicRange, file.SizeBytes),
                IsPreferred = preferredFileId == file.Id
            });
        }

        return new MovieVersionCompareResult(movieId,
            movie.TitleLocalized ?? movie.TitleOriginal, profile.DisplayName,
            rows.OrderByDescending(x => x.IsPreferred).ThenByDescending(x => x.TechnicalScore).ToList());
    }

    public async Task SetPreferredAsync(int movieId, int fileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var profile = ActiveProfileContext.Current;
        if (profile is null)
            profile = await db.UserProfiles.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        if (profile is null)
            throw new InvalidOperationException("No user profile is available.");

        var exists = await db.MovieFiles.AnyAsync(x => x.Id == fileId && x.MovieId == movieId, ct);
        if (!exists) throw new InvalidOperationException("The selected file does not belong to this movie.");

        var key = $"movie:{movieId}";
        var existing = await db.ProfileFavorites.FirstOrDefaultAsync(x =>
            x.ProfileId == profile.Id && x.FavoriteType == PreferenceType && x.Value == key, ct);

        if (existing is null)
        {
            db.ProfileFavorites.Add(new MovieManager.Core.Entities.ProfileFavorite
            {
                ProfileId = profile.Id, FavoriteType = PreferenceType,
                Value = key, TargetId = fileId
            });
        }
        else
        {
            existing.TargetId = fileId;
        }

        await db.SaveChangesAsync(ct);
    }

    private static int Score(string? resolution, string? codec, string? range, long? size)
    {
        var score = resolution?.ToUpperInvariant() switch
        {
            "4K" or "2160P" => 48, "1440P" => 38, "1080P" => 30,
            "720P" => 20, "576P" => 12, "480P" => 6, _ => 0
        };
        if ((range ?? "").Contains("HDR", StringComparison.OrdinalIgnoreCase) ||
            (range ?? "").Contains("Dolby Vision", StringComparison.OrdinalIgnoreCase)) score += 12;
        if ((codec ?? "").Contains("av1", StringComparison.OrdinalIgnoreCase)) score += 10;
        else if ((codec ?? "").Contains("hevc", StringComparison.OrdinalIgnoreCase) ||
                 (codec ?? "").Contains("h265", StringComparison.OrdinalIgnoreCase)) score += 8;
        else if ((codec ?? "").Contains("h264", StringComparison.OrdinalIgnoreCase)) score += 5;
        if (size > 20L * 1024 * 1024 * 1024) score += 8;
        else if (size > 8L * 1024 * 1024 * 1024) score += 5;
        else if (size > 3L * 1024 * 1024 * 1024) score += 2;
        return Math.Clamp(score, 0, 100);
    }
}
