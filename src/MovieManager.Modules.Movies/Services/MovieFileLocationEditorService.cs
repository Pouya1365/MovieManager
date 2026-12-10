using System.IO;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Movies.Services;

/// <summary>Stores actual video-file locations without copying the video or requiring ffprobe.</summary>
public static class MovieFileLocationEditorService
{
    public sealed record FilePathChange(
        int Id, string Path, string? ReleaseGroupName, string? ReleaseSource,
        string? ReleaseEdition, string? ReleaseQuality, string? ReleaseNotes,
        string? VideoFormat,
        string? ContainerFormat,
        string? HdrFormat,
        string? DolbyVisionProfile,
        string? VideoProfile,
        string? BitDepth,
        string? ChromaSubsampling,
        string? ColorPrimaries,
        string? ColorRange,
        string? TransferCharacteristics,
        string? FrameRate,
        string? AudioFormat,
        string? AudioProfile,
        string? AudioChannels,
        string? AudioSampleRate,
        string? SubtitleFormat,
        string? SubtitleLanguage,
        string? VideoBitrate,
        string? OverallBitrate,
        string? AudioBitrate,
        string? ChapterCount,
        string? MaxCll,
        string? MaxFall,
        string? EncoderLibrary,
        string? MediaInfoReportJson, DateTime? MediaInfoScannedUtc,
        bool ArchiveEdited = false, int? ArchiveStorageId = null, int? ArchiveContainerId = null,
        string? ArchiveFolderPath = null, string? ArchiveSlotLabel = null,
        string? ArchiveInventoryNumber = null);

    public static async Task SaveAsync(int movieId, IReadOnlyList<FilePathChange> paths,
        CancellationToken cancellationToken = default)
    {
        if (movieId <= 0) throw new ArgumentOutOfRangeException(nameof(movieId));
        var normalized = new List<FilePathChange>();
        var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in paths)
        {
            if (string.IsNullOrWhiteSpace(entry.Path) || !System.IO.Path.IsPathFullyQualified(entry.Path))
                throw new InvalidOperationException("آدرس فایل باید یک مسیر کامل روی هارد یا شبکه باشد.");
            var fullPath = System.IO.Path.GetFullPath(entry.Path);
            if (!distinct.Add(fullPath))
                throw new InvalidOperationException("یک مسیر ویدئو نمی‌تواند دو بار برای یک فیلم ثبت شود.");
            normalized.Add(entry with
            {
                Path = fullPath,
                ReleaseGroupName = Clean(entry.ReleaseGroupName),
                ReleaseSource = Clean(entry.ReleaseSource),
                ReleaseEdition = Clean(entry.ReleaseEdition),
                ReleaseQuality = Clean(entry.ReleaseQuality),
                ReleaseNotes = Clean(entry.ReleaseNotes, 1000),
                VideoFormat = Clean(entry.VideoFormat, 250),
                ContainerFormat = Clean(entry.ContainerFormat, 250),
                ColorRange = Clean(entry.ColorRange, 250),
                AudioProfile = Clean(entry.AudioProfile, 250),
                AudioSampleRate = Clean(entry.AudioSampleRate, 250),
                SubtitleLanguage = Clean(entry.SubtitleLanguage, 250),
                HdrFormat = Clean(entry.HdrFormat, 250),
                DolbyVisionProfile = Clean(entry.DolbyVisionProfile, 250),
                VideoProfile = Clean(entry.VideoProfile, 250),
                BitDepth = Clean(entry.BitDepth, 250),
                ChromaSubsampling = Clean(entry.ChromaSubsampling, 250),
                ColorPrimaries = Clean(entry.ColorPrimaries, 250),
                TransferCharacteristics = Clean(entry.TransferCharacteristics, 250),
                FrameRate = Clean(entry.FrameRate, 250),
                VideoBitrate = Clean(entry.VideoBitrate, 250),
                OverallBitrate = Clean(entry.OverallBitrate, 250),
                AudioFormat = Clean(entry.AudioFormat, 250),
                AudioChannels = Clean(entry.AudioChannels, 250),
                AudioBitrate = Clean(entry.AudioBitrate, 250),
                SubtitleFormat = Clean(entry.SubtitleFormat, 250),
                ChapterCount = Clean(entry.ChapterCount, 250),
                MaxCll = Clean(entry.MaxCll, 250),
                MaxFall = Clean(entry.MaxFall, 250),
                EncoderLibrary = Clean(entry.EncoderLibrary, 250),
                MediaInfoReportJson = Clean(entry.MediaInfoReportJson, 4000000)
            });
        }

        if (normalized.Any(x => x.ArchiveEdited))
            await MovieArchiveLocationEditorService.EnsureCanEditArchiveAsync();
        await using var db = DatabaseBootstrapper.CreateContext();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await db.Movies.AnyAsync(x => x.Id == movieId, cancellationToken))
            throw new InvalidOperationException("فیلم در کتابخانه پیدا نشد.");
        var existing = await db.MovieFiles.Where(x => x.MovieId == movieId).ToListAsync(cancellationToken);
        // SQLite path comparisons are not assumed case-insensitive. Compare paths in memory to
        // prevent a file accidentally being attached to two different movie records.
        var usedElsewhere = await db.MovieFiles.AsNoTracking().Where(x => x.MovieId != movieId)
            .Select(x => x.FilePath).ToListAsync(cancellationToken);
        foreach (var change in normalized)
        {
            if (usedElsewhere.Any(path => string.Equals(path, change.Path, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("این فایل ویدئویی قبلاً به فیلم دیگری متصل شده است: " + change.Path);
            if (change.Id == 0)
            {
                var added = new MovieFile
                {
                    MovieId = movieId, FilePath = change.Path,
                    ReleaseGroupName = change.ReleaseGroupName,
                    ReleaseSource = change.ReleaseSource,
                    ReleaseEdition = change.ReleaseEdition,
                    ReleaseQuality = change.ReleaseQuality,
                    ReleaseNotes = change.ReleaseNotes,
                    VideoFormat = change.VideoFormat,
                    ContainerFormat = change.ContainerFormat,
                    ColorRange = change.ColorRange,
                    AudioProfile = change.AudioProfile,
                    AudioSampleRate = change.AudioSampleRate,
                    SubtitleLanguage = change.SubtitleLanguage,
                    HdrFormat = change.HdrFormat,
                    DolbyVisionProfile = change.DolbyVisionProfile,
                    VideoProfile = change.VideoProfile,
                    BitDepth = change.BitDepth,
                    ChromaSubsampling = change.ChromaSubsampling,
                    ColorPrimaries = change.ColorPrimaries,
                    TransferCharacteristics = change.TransferCharacteristics,
                    FrameRate = change.FrameRate,
                    VideoBitrate = change.VideoBitrate,
                    OverallBitrate = change.OverallBitrate,
                    AudioFormat = change.AudioFormat,
                    AudioChannels = change.AudioChannels,
                    AudioBitrate = change.AudioBitrate,
                    SubtitleFormat = change.SubtitleFormat,
                    ChapterCount = change.ChapterCount,
                    MaxCll = change.MaxCll,
                    MaxFall = change.MaxFall,
                    EncoderLibrary = change.EncoderLibrary,
                    MediaInfoReportJson = change.MediaInfoReportJson,
                    MediaInfoScannedUtc = change.MediaInfoScannedUtc
                };
                if (File.Exists(change.Path)) added.SizeBytes = new FileInfo(change.Path).Length;
                db.MovieFiles.Add(added);
                continue;
            }
            var current = existing.FirstOrDefault(x => x.Id == change.Id)
                ?? throw new InvalidOperationException("رکورد فایل انتخاب‌شده دیگر متعلق به این فیلم نیست.");
            current.ReleaseGroupName = change.ReleaseGroupName;
            current.ReleaseSource = change.ReleaseSource;
            current.ReleaseEdition = change.ReleaseEdition;
            current.ReleaseQuality = change.ReleaseQuality;
            current.ReleaseNotes = change.ReleaseNotes;
            current.VideoFormat = change.VideoFormat;
            current.ContainerFormat = change.ContainerFormat;
            current.ColorRange = change.ColorRange;
            current.AudioProfile = change.AudioProfile;
            current.AudioSampleRate = change.AudioSampleRate;
            current.SubtitleLanguage = change.SubtitleLanguage;
            current.HdrFormat = change.HdrFormat;
            current.DolbyVisionProfile = change.DolbyVisionProfile;
            current.VideoProfile = change.VideoProfile;
            current.BitDepth = change.BitDepth;
            current.ChromaSubsampling = change.ChromaSubsampling;
            current.ColorPrimaries = change.ColorPrimaries;
            current.TransferCharacteristics = change.TransferCharacteristics;
            current.FrameRate = change.FrameRate;
            current.VideoBitrate = change.VideoBitrate;
            current.OverallBitrate = change.OverallBitrate;
            current.AudioFormat = change.AudioFormat;
            current.AudioChannels = change.AudioChannels;
            current.AudioBitrate = change.AudioBitrate;
            current.SubtitleFormat = change.SubtitleFormat;
            current.ChapterCount = change.ChapterCount;
            current.MaxCll = change.MaxCll;
            current.MaxFall = change.MaxFall;
            current.EncoderLibrary = change.EncoderLibrary;
            current.MediaInfoReportJson = change.MediaInfoReportJson;
            current.MediaInfoScannedUtc = change.MediaInfoScannedUtc;
            if (!string.Equals(current.FilePath, change.Path, StringComparison.OrdinalIgnoreCase))
            {
                current.FilePath = change.Path;
                // Previous probe details describe the old video, not this replacement file.
                current.LastScannedUtc = null;
                current.VideoFormat = null;
                current.ContainerFormat = null;
                current.ColorRange = null;
                current.AudioProfile = null;
                current.AudioSampleRate = null;
                current.SubtitleLanguage = null;
                current.HdrFormat = null;
                current.DolbyVisionProfile = null;
                current.VideoProfile = null;
                current.BitDepth = null;
                current.ChromaSubsampling = null;
                current.ColorPrimaries = null;
                current.TransferCharacteristics = null;
                current.FrameRate = null;
                current.VideoBitrate = null;
                current.OverallBitrate = null;
                current.AudioFormat = null;
                current.AudioChannels = null;
                current.AudioBitrate = null;
                current.SubtitleFormat = null;
                current.ChapterCount = null;
                current.MaxCll = null;
                current.MaxFall = null;
                current.EncoderLibrary = null;
                current.MediaInfoReportJson = null;
                current.MediaInfoScannedUtc = null;
                current.Container = null;
                current.Resolution = null;
                current.VideoCodec = null;
                current.AudioCodec = null;
                current.SizeBytes = File.Exists(change.Path) ? new FileInfo(change.Path).Length : null;
                // Keep manually curated audio/subtitle records intact.
            }
        }
        // MovieFiles IDs (including newly created files) are now available.
        await db.SaveChangesAsync(cancellationToken);
        foreach (var change in normalized.Where(x => x.ArchiveEdited))
        {
            var file = change.Id > 0
                ? existing.First(x => x.Id == change.Id)
                : db.MovieFiles.Local.FirstOrDefault(x => x.MovieId == movieId &&
                    string.Equals(x.FilePath, change.Path, StringComparison.OrdinalIgnoreCase));
            if (file is null) throw new InvalidOperationException("فایل برای انتساب آرشیو یافت نشد.");
            var location = await db.ArchiveItemLocations.FirstOrDefaultAsync(x => x.MovieFileId == file.Id, cancellationToken);
            // Clearing the disk selector explicitly removes only this file's archive assignment.
            if (!change.ArchiveStorageId.HasValue)
            {
                if (location is not null) db.ArchiveItemLocations.Remove(location);
                continue;
            }
            var storageId = change.ArchiveStorageId.Value;
            if (!await db.ArchiveStorageUnits.AnyAsync(x => x.Id == storageId && x.IsActive, cancellationToken))
                throw new InvalidOperationException("هارد انتخاب‌شده در فهرست آرشیو وجود ندارد.");
            if (change.ArchiveContainerId.HasValue && !await db.ArchiveContainers.AnyAsync(
                x => x.Id == change.ArchiveContainerId.Value && x.StorageUnitId == storageId, cancellationToken))
                throw new InvalidOperationException("محفظه به هارد انتخاب‌شده تعلق ندارد.");
            var number = Clean(change.ArchiveInventoryNumber, 100) ?? location?.InventoryNumber;
            if (number is null)
            {
                // A per-file generated number avoids collisions with manually assigned labels
                // while the unique database index remains the final authority.
                number = "MOV-" + file.Id.ToString("D6");
                if (await db.ArchiveItemLocations.AnyAsync(x => x.InventoryNumber == number &&
                    (location == null || x.Id != location.Id), cancellationToken))
                {
                    var next = (await db.ArchiveItemLocations.MaxAsync(x => (int?)x.Id, cancellationToken) ?? 0) + 1;
                    number = "MOV-" + next.ToString("D6") + "-" + file.Id;
                }
            }
            if (await db.ArchiveItemLocations.AnyAsync(x => x.InventoryNumber == number &&
                (location == null || x.Id != location.Id), cancellationToken))
                throw new InvalidOperationException("شماره آرشیو تکراری است: " + number);
            if (location is null)
            {
                location = new ArchiveItemLocation { MovieFileId = file.Id };
                db.ArchiveItemLocations.Add(location);
            }
            location.StorageUnitId = storageId;
            location.ContainerId = change.ArchiveContainerId;
            location.FolderPath = Clean(change.ArchiveFolderPath, 1000);
            location.SlotLabel = Clean(change.ArchiveSlotLabel, 200);
            location.InventoryNumber = number;
        }
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    private static string? Clean(string? value, int maxLength = 200)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return null;
        if (trimmed.Length > maxLength)
            throw new InvalidOperationException($"طول اطلاعات نسخه نباید بیشتر از {maxLength} حرف باشد.");
        return trimmed;
    }
}
