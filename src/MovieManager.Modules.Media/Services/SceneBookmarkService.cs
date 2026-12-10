using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Media.Services;

/// <summary>Stores private scene markers against the exact physical file being played.</summary>
public sealed class SceneBookmarkService
{
    public async Task<int> AddAsync(int profileId, int mediaFileId, bool isEpisode, double positionSeconds,
        string category = "Favorite Scene", string? note = null, CancellationToken ct = default)
    {
        if (positionSeconds < 0 || double.IsNaN(positionSeconds) || double.IsInfinity(positionSeconds))
            throw new ArgumentOutOfRangeException(nameof(positionSeconds));
        await using var db = DatabaseBootstrapper.CreateContext();
        if (isEpisode)
        {
            var file = await db.EpisodeFiles.AsNoTracking().Where(x => x.Id == mediaFileId)
                .Select(x => new { x.DurationMinutes }).FirstOrDefaultAsync(ct)
                ?? throw new KeyNotFoundException("The currently playing episode file is no longer in the library.");
            if (file.DurationMinutes is int duration && positionSeconds > duration * 60d)
                throw new ArgumentOutOfRangeException(nameof(positionSeconds), "Bookmark exceeds episode duration.");
        }
        else
        {
            var file = await db.MovieFiles.AsNoTracking().Where(x => x.Id == mediaFileId)
                .Select(x => new { Runtime = x.Movie!.RuntimeMinutes }).FirstOrDefaultAsync(ct)
                ?? throw new KeyNotFoundException("The currently playing movie file is no longer in the library.");
            if (file.Runtime is int duration && positionSeconds > duration * 60d)
                throw new ArgumentOutOfRangeException(nameof(positionSeconds), "Bookmark exceeds movie runtime.");
        }
        var bookmark = new SceneBookmark
        {
            ProfileId = profileId,
            MovieFileId = isEpisode ? null : mediaFileId,
            EpisodeFileId = isEpisode ? mediaFileId : null,
            PositionSeconds = positionSeconds,
            Category = string.IsNullOrWhiteSpace(category) ? "Favorite Scene" : category.Trim(),
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            CreatedUtc = DateTime.UtcNow
        };
        db.SceneBookmarks.Add(bookmark);
        await db.SaveChangesAsync(ct);
        return bookmark.Id;
    }
    public async Task<IReadOnlyList<SceneBookmarkChoice>> GetForMediaFileAsync(
        int profileId, int mediaFileId, bool isEpisode, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var query = db.SceneBookmarks.AsNoTracking().Where(x => x.ProfileId == profileId);
        query = isEpisode
            ? query.Where(x => x.EpisodeFileId == mediaFileId)
            : query.Where(x => x.MovieFileId == mediaFileId);

        var rows = await query.OrderBy(x => x.PositionSeconds)
            .Select(x => new { x.PositionSeconds, x.Category, x.Note })
            .ToListAsync(ct);
        return rows.Select(x =>
        {
            var time = TimeSpan.FromSeconds(x.PositionSeconds).ToString(@"hh\:mm\:ss");
            var note = string.IsNullOrWhiteSpace(x.Note) ? string.Empty : x.Note + " · ";
            return new SceneBookmarkChoice(x.PositionSeconds, $"{x.Category} · {note}{time}");
        }).ToList();
    }

}

public sealed record SceneBookmarkChoice(double PositionSeconds, string Label);
