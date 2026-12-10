using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Series.Models;

namespace MovieManager.Modules.Series.Services;

public sealed class EpisodeMediaManagerService
{
    public async Task<IReadOnlyList<EpisodeMediaFileRow>> GetFilesAsync(int episodeId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        return await db.EpisodeFiles.AsNoTracking().Where(x => x.EpisodeId == episodeId)
            .OrderByDescending(x => x.IsPreferred).ThenByDescending(x => x.Resolution)
            .Select(x => new EpisodeMediaFileRow
            {
                Id = x.Id, FilePath = x.FilePath, Resolution = x.Resolution,
                VideoCodec = x.VideoCodec, SizeBytes = x.SizeBytes,
                VersionLabel = x.VersionLabel, IsPreferred = x.IsPreferred
            }).ToListAsync(ct);
    }

    public async Task<(IReadOnlyList<EpisodeSubtitleTrackRow> Subtitles,
        IReadOnlyList<EpisodeAudioTrackRow> Audio)> GetTracksAsync(int episodeFileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var subtitles = await db.EpisodeSubtitleTracks.AsNoTracking().Where(x => x.EpisodeFileId == episodeFileId)
            .OrderByDescending(x => x.IsDefault).Select(x => new EpisodeSubtitleTrackRow
            {
                Id = x.Id, LanguageCode = x.LanguageCode, Label = x.Label,
                IsDefault = x.IsDefault, IsForced = x.IsForced, IsExternal = x.IsExternal, FilePath = x.FilePath
            }).ToListAsync(ct);
        var audio = await db.EpisodeAudioTracks.AsNoTracking().Where(x => x.EpisodeFileId == episodeFileId)
            .OrderByDescending(x => x.IsDefault).Select(x => new EpisodeAudioTrackRow
            {
                Id = x.Id, LanguageCode = x.LanguageCode, Label = x.Label,
                IsDubbed = x.IsDubbed, IsDefault = x.IsDefault
            }).ToListAsync(ct);
        return (subtitles, audio);
    }

    public async Task SetPreferredAsync(int episodeId, int episodeFileId, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var files = await db.EpisodeFiles.Where(x => x.EpisodeId == episodeId).ToListAsync(ct);
        if (files.All(x => x.Id != episodeFileId)) throw new InvalidOperationException("Selected version does not belong to this episode.");
        foreach (var file in files) file.IsPreferred = file.Id == episodeFileId;
        await db.SaveChangesAsync(ct);
    }

    public async Task SaveVersionLabelAsync(int episodeId, int episodeFileId, string label, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(label)) throw new ArgumentException("Version label cannot be empty.");
        await using var db = DatabaseBootstrapper.CreateContext();
        var file = await db.EpisodeFiles.FirstOrDefaultAsync(x => x.Id == episodeFileId && x.EpisodeId == episodeId, ct)
            ?? throw new KeyNotFoundException("Episode file not found.");
        file.VersionLabel = label.Trim();
        await db.SaveChangesAsync(ct);
    }

    public async Task SaveTracksAsync(int episodeFileId,
        IReadOnlyCollection<EpisodeSubtitleTrackRow> subtitles,
        IReadOnlyCollection<EpisodeAudioTrackRow> audio, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var subtitleEntities = await db.EpisodeSubtitleTracks.Where(x => x.EpisodeFileId == episodeFileId).ToListAsync(ct);
        var audioEntities = await db.EpisodeAudioTracks.Where(x => x.EpisodeFileId == episodeFileId).ToListAsync(ct);

        foreach (var entity in subtitleEntities)
        {
            var row = subtitles.FirstOrDefault(x => x.Id == entity.Id);
            if (row is null) continue;
            entity.LanguageCode = string.IsNullOrWhiteSpace(row.LanguageCode) ? "und" : row.LanguageCode.Trim().ToLowerInvariant();
            entity.Label = row.Label?.Trim();
            entity.IsForced = row.IsForced;
            entity.IsDefault = row.IsDefault;
        }
        foreach (var entity in audioEntities)
        {
            var row = audio.FirstOrDefault(x => x.Id == entity.Id);
            if (row is null) continue;
            entity.LanguageCode = string.IsNullOrWhiteSpace(row.LanguageCode) ? "und" : row.LanguageCode.Trim().ToLowerInvariant();
            entity.Label = row.Label?.Trim();
            entity.IsDubbed = row.IsDubbed;
            entity.IsDefault = row.IsDefault;
        }

        // At most one default subtitle and one default audio track per media file.
        var defaultSubtitles = subtitleEntities.Where(x => x.IsDefault).ToList();
        foreach (var item in defaultSubtitles.Skip(1)) item.IsDefault = false;
        var defaultAudio = audioEntities.Where(x => x.IsDefault).ToList();
        foreach (var item in defaultAudio.Skip(1)) item.IsDefault = false;

        await db.SaveChangesAsync(ct);
    }
}
