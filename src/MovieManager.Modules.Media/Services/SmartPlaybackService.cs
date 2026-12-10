using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Sync;
using MovieManager.Modules.Media.ViewModels;
using MovieManager.Modules.Profiles.Services;

namespace MovieManager.Modules.Media.Services;

public sealed class SmartPlaybackService
{
    private const string PreferenceType = "PreferredMovieFile";
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    public async Task<PlaybackLaunchInfo> ResolveMovieAsync(int movieId, CancellationToken ct = default, int? specificFileId = null)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var movie = await db.Movies.AsNoTracking().FirstOrDefaultAsync(x => x.Id == movieId, ct)
            ?? throw new KeyNotFoundException("Movie was not found.");

        var profile = ActiveProfileContext.Current;
        if (profile is null)
            profile = await db.UserProfiles.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        if (profile is null)
            throw new InvalidOperationException("Create or select a user profile before playback.");

        var files = await db.MovieFiles.AsNoTracking().Where(x => x.MovieId == movieId)
            .Select(x => new { x.Id, x.FilePath, x.MovieVersionId, x.Resolution, x.VideoCodec, x.SizeBytes })
            .ToListAsync(ct);

        var available = files.Where(x => File.Exists(x.FilePath)).ToList();
        if (available.Count == 0)
            throw new FileNotFoundException("No available movie file was found. Check the library paths.");

        var preferenceKey = $"movie:{movieId}";
        var preferredFileId = await db.ProfileFavorites.AsNoTracking()
            .Where(x => x.ProfileId == profile.Id && x.FavoriteType == PreferenceType && x.Value == preferenceKey)
            .Select(x => x.TargetId).FirstOrDefaultAsync(ct);

        var selected = specificFileId.HasValue
            ? available.FirstOrDefault(x => x.Id == specificFileId.Value)
            : null;
        if (specificFileId.HasValue && selected is null)
            throw new FileNotFoundException("The exact media file attached to this bookmark is no longer available.");
        selected ??= (preferredFileId.HasValue
                ? available.FirstOrDefault(x => x.Id == preferredFileId.Value)
                : null)
            ?? available.OrderByDescending(x => ResolutionRank(x.Resolution))
                .ThenByDescending(x => x.SizeBytes ?? 0).First();

        var versionLabel = selected.MovieVersionId.HasValue
            ? await db.MovieVersions.AsNoTracking().Where(x => x.Id == selected.MovieVersionId.Value)
                .Select(x => x.Label).FirstOrDefaultAsync(ct) ?? "Theatrical"
            : "Theatrical";

        var subtitleTracks = await db.SubtitleTracks.AsNoTracking()
            .Where(x => x.MovieFileId == selected.Id && x.FilePath != "")
            .OrderByDescending(x => x.IsDefault)
            .Select(x => new { x.FilePath, x.LanguageCode, x.IsDefault })
            .ToListAsync(ct);
        var subtitlePaths = subtitleTracks
            .Where(x => !string.IsNullOrWhiteSpace(x.FilePath))
            .Select(x => new PlaybackSubtitle(x.FilePath, x.LanguageCode, x.IsDefault))
            .ToList();

        var progress = await LoadProgressAsync(profile.Id, movieId, selected.Id, ct);

        return new PlaybackLaunchInfo(movieId,
            movie.TitleLocalized ?? movie.TitleOriginal,
            profile.Id, profile.DisplayName,
            selected.Id, selected.FilePath, versionLabel,
            progress?.PositionSeconds ?? 0, subtitlePaths);
    }

    public async Task<PlaybackLaunchInfo> ResolveEpisodeAsync(int episodeId, CancellationToken ct = default, int? specificFileId = null)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var episode = await db.Episodes.AsNoTracking()
            .Where(x => x.Id == episodeId)
            .Select(x => new
            {
                x.Id, x.EpisodeNumber, x.Name, x.SeasonId,
                x.IntroStartSeconds, x.IntroEndSeconds, x.RecapStartSeconds, x.RecapEndSeconds,
                SeasonNumber = x.Season!.SeasonNumber,
                SeriesId = x.Season.TvSeriesId,
                SeriesTitle = x.Season!.TvSeries!.TitleLocalized ?? x.Season!.TvSeries!.TitleOriginal
            })
            .FirstOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException("Episode was not found.");

        var profile = ActiveProfileContext.Current;
        if (profile is null)
            profile = await db.UserProfiles.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        if (profile is null)
            throw new InvalidOperationException("Create or select a user profile before playback.");

        var files = await db.EpisodeFiles.AsNoTracking()
            .Where(x => x.EpisodeId == episodeId)
            .Select(x => new { x.Id, x.FilePath, x.VersionLabel, x.Resolution, x.SizeBytes, x.IsPreferred })
            .ToListAsync(ct);
        var available = files.Where(x => File.Exists(x.FilePath)).ToList();
        if (available.Count == 0)
            throw new FileNotFoundException("No available episode file was found. Check the episode media paths.");

        var selected = specificFileId.HasValue ? available.FirstOrDefault(x => x.Id == specificFileId.Value) : null;
        if (specificFileId.HasValue && selected is null)
            throw new FileNotFoundException("The exact episode file attached to this bookmark is no longer available.");
        selected ??= available.OrderByDescending(x => x.IsPreferred)
            .ThenByDescending(x => ResolutionRank(x.Resolution))
            .ThenByDescending(x => x.SizeBytes ?? 0)
            .First();

        var subtitles = await db.EpisodeSubtitleTracks.AsNoTracking()
            .Where(x => x.EpisodeFileId == selected.Id && x.FilePath != null && x.FilePath != "")
            .OrderByDescending(x => x.IsDefault)
            .Select(x => new PlaybackSubtitle(x.FilePath!, x.LanguageCode, x.IsDefault))
            .ToListAsync(ct);

        var progress = await LoadProgressAsync(profile.Id, 0, selected.Id, ct, episodeId);
        var nextCandidates = await db.Episodes.AsNoTracking()
            .Where(x => x.Season!.TvSeriesId == episode.SeriesId &&
                (x.Season.SeasonNumber > episode.SeasonNumber ||
                 (x.Season.SeasonNumber == episode.SeasonNumber && x.EpisodeNumber > episode.EpisodeNumber)))
            .OrderBy(x => x.Season!.SeasonNumber)
            .ThenBy(x => x.EpisodeNumber)
            .Select(x => x.Id)
            .ToListAsync(ct);
        int? nextEpisodeId = null;
        foreach (var candidateId in nextCandidates)
        {
            var candidatePaths = await db.EpisodeFiles.AsNoTracking()
                .Where(x => x.EpisodeId == candidateId)
                .Select(x => x.FilePath).ToListAsync(ct);
            if (candidatePaths.Any(File.Exists))
            {
                nextEpisodeId = candidateId;
                break;
            }
        }

        return new PlaybackLaunchInfo(
            episodeId,
            $"{episode.SeriesTitle} · S{episode.SeasonNumber:00}E{episode.EpisodeNumber:00} · {episode.Name}",
            profile.Id,
            profile.DisplayName,
            selected.Id,
            selected.FilePath,
            selected.VersionLabel,
            progress?.PositionSeconds ?? 0,
            subtitles,
            true,
            episodeId,
            nextEpisodeId,
            episode.SeriesTitle,
            episode.SeasonNumber,
            episode.EpisodeNumber,
            episode.IntroStartSeconds,
            episode.IntroEndSeconds,
            episode.RecapStartSeconds,
            episode.RecapEndSeconds);
    }

    public async Task SetEpisodeMarkerAsync(int episodeId, string marker, double seconds,
        CancellationToken ct = default)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
            throw new ArgumentOutOfRangeException(nameof(seconds));

        await using var db = DatabaseBootstrapper.CreateContext();
        var episode = await db.Episodes.FirstOrDefaultAsync(x => x.Id == episodeId, ct)
            ?? throw new KeyNotFoundException("Episode was not found.");

        switch (marker)
        {
            case "IntroStart":
                if (episode.IntroEndSeconds.HasValue && seconds >= episode.IntroEndSeconds.Value)
                    throw new InvalidOperationException("Intro start must be earlier than intro end.");
                episode.IntroStartSeconds = seconds;
                break;
            case "IntroEnd":
                if (episode.IntroStartSeconds.HasValue && seconds <= episode.IntroStartSeconds.Value)
                    throw new InvalidOperationException("Intro end must be later than intro start.");
                episode.IntroEndSeconds = seconds;
                break;
            case "RecapStart":
                if (episode.RecapEndSeconds.HasValue && seconds >= episode.RecapEndSeconds.Value)
                    throw new InvalidOperationException("Recap start must be earlier than recap end.");
                episode.RecapStartSeconds = seconds;
                break;
            case "RecapEnd":
                if (episode.RecapStartSeconds.HasValue && seconds <= episode.RecapStartSeconds.Value)
                    throw new InvalidOperationException("Recap end must be later than recap start.");
                episode.RecapEndSeconds = seconds;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(marker));
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<SeriesEpisodeChoice>> GetSeriesEpisodesAsync(int episodeId,
        CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var seriesId = await db.Episodes.AsNoTracking()
            .Where(x => x.Id == episodeId)
            .Select(x => (int?)x.Season!.TvSeriesId)
            .FirstOrDefaultAsync(ct);
        if (!seriesId.HasValue) return [];

        var rows = await db.Episodes.AsNoTracking()
            .Where(x => x.Season!.TvSeriesId == seriesId.Value)
            .OrderBy(x => x.Season!.SeasonNumber)
            .ThenBy(x => x.EpisodeNumber)
            .Select(x => new
            {
                x.Id,
                SeasonNumber = x.Season!.SeasonNumber,
                x.EpisodeNumber,
                x.Name,
                x.IsWatched
            })
            .ToListAsync(ct);
        var episodeIds = rows.Select(x => x.Id).ToList();
        var files = await db.EpisodeFiles.AsNoTracking()
            .Where(x => episodeIds.Contains(x.EpisodeId))
            .Select(x => new { x.EpisodeId, x.FilePath })
            .ToListAsync(ct);
        var availableIds = files.Where(x => File.Exists(x.FilePath))
            .Select(x => x.EpisodeId).ToHashSet();

        var profileId = ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue)
            profileId = await db.UserProfiles.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct);
        HashSet<int> watchedIds = profileId.HasValue
            ? await db.ProfileCatalogWatchStates.AsNoTracking()
                .Where(x => x.ProfileId == profileId.Value && x.CatalogType == "Episode" &&
                    x.IsWatched && episodeIds.Contains(x.CatalogItemId))
                .Select(x => x.CatalogItemId).ToHashSetAsync(ct)
            : [];

        return rows.Select(x => new SeriesEpisodeChoice(
            x.Id, x.SeasonNumber, x.EpisodeNumber,
            x.Name ?? $"Episode {x.EpisodeNumber}", watchedIds.Contains(x.Id),
            availableIds.Contains(x.Id))).ToList();
    }

    public Process StartMpv(string executablePath, PlaybackLaunchInfo info,
        string audioLanguage, string subtitleLanguage, string pipeName,
        IntPtr? embeddedVideoHandle = null)
    {
        if (!File.Exists(info.FilePath))
            throw new FileNotFoundException("The selected media file no longer exists.", info.FilePath);

        var start = new ProcessStartInfo
        {
            FileName = string.IsNullOrWhiteSpace(executablePath) ? "mpv.exe" : executablePath,
            UseShellExecute = false,
            CreateNoWindow = false
        };

        start.ArgumentList.Add("--force-window=yes");
        start.ArgumentList.Add("--keep-open=no");
        start.ArgumentList.Add("--no-border");
        if (embeddedVideoHandle is { } videoHandle && videoHandle != IntPtr.Zero)
            start.ArgumentList.Add("--wid=" + videoHandle.ToInt64().ToString(
                System.Globalization.CultureInfo.InvariantCulture));
        var logDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MovieManager", "Logs");
        Directory.CreateDirectory(logDirectory);
        var mpvLogPath = Path.Combine(logDirectory, $"mpv-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log");

        start.ArgumentList.Add("--input-ipc-server=\\\\.\\pipe\\" + pipeName);
        start.ArgumentList.Add("--log-file=" + mpvLogPath);
        start.ArgumentList.Add("--msg-level=all=info");
        start.ArgumentList.Add("--save-position-on-quit=no");
        start.ArgumentList.Add("--osd-level=1");
        start.ArgumentList.Add("--title=" + info.MovieTitle);
        if (audioLanguage is "fa" or "en")
            start.ArgumentList.Add("--alang=" + LanguagePreference(audioLanguage));
        if (subtitleLanguage == "off")
            start.ArgumentList.Add("--sid=no");
        else if (subtitleLanguage is "fa" or "en")
            start.ArgumentList.Add("--slang=" + LanguagePreference(subtitleLanguage));

        var externalSubtitle = ChooseSubtitle(info.ExternalSubtitles, subtitleLanguage);
        if (externalSubtitle is not null)
            start.ArgumentList.Add("--sub-file=" + externalSubtitle);

        if (info.ResumeSeconds >= 5)
            start.ArgumentList.Add("--start=" + info.ResumeSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));

        start.ArgumentList.Add(info.FilePath);
        return Process.Start(start) ?? throw new InvalidOperationException("MPV could not be started.");
    }

    public async Task<PlaybackPreferences> LoadPreferencesAsync(int profileId, CancellationToken ct = default)
    {
        var path = PreferencesPath();
        if (!File.Exists(path)) return await GlobalDefaultsAsync(profileId, ct);
        try
        {
            var json = await File.ReadAllTextAsync(path, ct);
            var all = JsonSerializer.Deserialize<List<PlaybackPreferences>>(json) ?? [];
            return all.FirstOrDefault(x => x.ProfileId == profileId)
                ?? await GlobalDefaultsAsync(profileId, ct);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return await GlobalDefaultsAsync(profileId, ct);
        }
    }

    private static async Task<PlaybackPreferences> GlobalDefaultsAsync(int profileId, CancellationToken ct)
    {
        var settings = await new MovieManager.Modules.Settings.Services.SettingsService().LoadAsync(ct);
        return new PlaybackPreferences(profileId,
            settings.DefaultPlaybackAudioLanguage, settings.DefaultPlaybackSubtitleLanguage,
            SubtitleDelaySeconds: Math.Clamp(settings.DefaultSubtitleDelaySeconds, -30, 30),
            SubtitleFontSize: Math.Clamp(settings.DefaultPlaybackSubtitleFontSize, 16, 60),
            SubtitlePosition: Math.Clamp(settings.DefaultPlaybackSubtitlePosition, 0, 100));
    }

    public async Task SavePreferencesAsync(PlaybackPreferences preferences, CancellationToken ct = default)
    {
        var directory = Path.Combine(DatabaseBootstrapper.DataDirectory, "Playback");
        Directory.CreateDirectory(directory);
        var path = PreferencesPath();
        var all = new List<PlaybackPreferences>();
        if (File.Exists(path))
        {
            try
            {
                all = JsonSerializer.Deserialize<List<PlaybackPreferences>>(
                    await File.ReadAllTextAsync(path, ct)) ?? [];
            }
            catch (JsonException) { }
        }

        all.RemoveAll(x => x.ProfileId == preferences.ProfileId);
        all.Add(preferences);
        var temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(all, _jsonOptions), ct);
        File.Move(temporary, path, true);
    }

    private static string PreferencesPath() =>
        Path.Combine(DatabaseBootstrapper.DataDirectory, "Playback", "profile-preferences.json");

    public async Task SaveProgressAsync(PlaybackProgress progress, CancellationToken ct = default)
    {
        if (progress.PositionSeconds < 0 || double.IsNaN(progress.PositionSeconds) ||
            double.IsInfinity(progress.PositionSeconds))
            return;

        var directory = Path.Combine(DatabaseBootstrapper.DataDirectory, "Playback");
        Directory.CreateDirectory(directory);
        var path = ProgressPath(directory, progress.ProfileId, progress.MovieId, progress.EpisodeId);
        var temporary = path + ".tmp";
        var json = JsonSerializer.Serialize(progress, _jsonOptions);
        await File.WriteAllTextAsync(temporary, json, ct);
        File.Move(temporary, path, true);

        await using var db = DatabaseBootstrapper.CreateContext();
        var catalogType = progress.EpisodeId.HasValue ? "Episode" : "Movie";
        var itemId = progress.EpisodeId ?? progress.MovieId;
        var state = await db.ProfileCatalogWatchStates.FirstOrDefaultAsync(x =>
            x.ProfileId == progress.ProfileId && x.CatalogType == catalogType &&
            x.CatalogItemId == itemId, ct);
        if (state is null)
        {
            state = new MovieManager.Core.Entities.ProfileCatalogWatchState
            {
                ProfileId = progress.ProfileId,
                CatalogType = catalogType,
                CatalogItemId = itemId
            };
            db.ProfileCatalogWatchStates.Add(state);
        }
        state.MediaFileId = progress.MovieFileId;
        state.TotalWatchedSeconds += Math.Clamp(progress.PositionSeconds - state.PositionSeconds, 0, 15);
        state.PositionSeconds = progress.PositionSeconds;
        state.DurationSeconds = progress.DurationSeconds;
        if (!state.IsWatched && progress.PositionSeconds > 30)
            state.Status = "Watching";
        state.LastPlayedUtc = progress.UpdatedUtc;
        await db.SaveChangesAsync(ct);
    }

    public async Task RecordCompletedWatchAsync(PlaybackProgress progress, CancellationToken ct = default)
    {
        if (progress.DurationSeconds <= 0 ||
            progress.PositionSeconds / progress.DurationSeconds < 0.90)
            return;

        await using var db = DatabaseBootstrapper.CreateContext();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var catalogType = progress.EpisodeId.HasValue ? "Episode" : "Movie";
        var itemId = progress.EpisodeId ?? progress.MovieId;
        var state = await db.ProfileCatalogWatchStates.FirstOrDefaultAsync(x =>
            x.ProfileId == progress.ProfileId && x.CatalogType == catalogType &&
            x.CatalogItemId == itemId, ct);
        if (state is null)
        {
            state = new MovieManager.Core.Entities.ProfileCatalogWatchState
            {
                ProfileId = progress.ProfileId,
                CatalogType = catalogType,
                CatalogItemId = itemId
            };
            db.ProfileCatalogWatchStates.Add(state);
        }

        var now = DateTime.UtcNow;
        state.MediaFileId = progress.MovieFileId;
        state.IsWatched = true;
        state.Status = "Watched";
        state.TotalWatchedSeconds += Math.Max(0, progress.DurationSeconds - state.PositionSeconds);
        state.PositionSeconds = progress.DurationSeconds;
        state.DurationSeconds = progress.DurationSeconds;
        state.LastPlayedUtc = now;
        state.WatchedAtUtc = now;
        db.ProfileWatchHistory.Add(new MovieManager.Core.Entities.ProfileWatchHistory
        {
            ProfileId = progress.ProfileId,
            CatalogType = catalogType,
            CatalogItemId = itemId,
            WatchedAtUtc = now,
            DurationSeconds = progress.DurationSeconds
        });

        MovieManager.Core.Entities.WatchHistory? historyRecord = null;
        if (progress.EpisodeId is null)
        {
            var alreadyRecorded = await db.WatchHistory.AnyAsync(x =>
                x.MovieId == progress.MovieId && x.ProfileId == progress.ProfileId &&
                x.WatchedAtUtc >= now.AddHours(-12), ct);
            if (!alreadyRecorded)
            {
                historyRecord = new MovieManager.Core.Entities.WatchHistory
                {
                    MovieId = progress.MovieId,
                    ProfileId = progress.ProfileId,
                    WatchedAtUtc = now
                };
                db.WatchHistory.Add(historyRecord);
            }
        }

        await db.SaveChangesAsync(ct);
        var statePayload = await SyncDomainJournal.SnapshotAsync(db, state, ct);
        await SyncDomainJournal.RecordAsync(db, "ProfileCatalogWatchState",
            SyncDomainJournal.WatchStateKey(statePayload), "Upsert", statePayload, ct);
        if (historyRecord is not null)
        {
            var historyPayload = await SyncDomainJournal.SnapshotAsync(db, historyRecord, ct);
            await SyncDomainJournal.RecordAsync(db, "WatchHistory",
                SyncDomainJournal.WatchHistoryKey(historyPayload), "Upsert", historyPayload, ct);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await ClearProgressAsync(progress.ProfileId, progress.MovieId, ct, progress.EpisodeId);
    }

    public async Task ClearProgressAsync(int profileId, int movieId, CancellationToken ct = default,
        int? episodeId = null)
    {
        var path = ProgressPath(Path.Combine(DatabaseBootstrapper.DataDirectory, "Playback"),
            profileId, movieId, episodeId);
        if (File.Exists(path)) await Task.Run(() => File.Delete(path), ct);
    }

    private async Task<PlaybackProgress?> LoadProgressAsync(int profileId, int movieId,
        int fileId, CancellationToken ct, int? episodeId = null)
    {
        var catalogType = episodeId.HasValue ? "Episode" : "Movie";
        var itemId = episodeId ?? movieId;
        await using (var db = DatabaseBootstrapper.CreateContext())
        {
            var state = await db.ProfileCatalogWatchStates.AsNoTracking()
                .FirstOrDefaultAsync(x => x.ProfileId == profileId &&
                    x.CatalogType == catalogType && x.CatalogItemId == itemId, ct);
            if (state is not null)
            {
                if (state.IsWatched || state.MediaFileId != fileId ||
                    state.DurationSeconds > 0 && state.PositionSeconds >= state.DurationSeconds - 30)
                    return null;
                return new PlaybackProgress(profileId, movieId, fileId,
                    state.PositionSeconds, state.DurationSeconds, state.LastPlayedUtc, episodeId);
            }
        }

        // One-time compatibility fallback for resume files created before Phase 50.
        var path = ProgressPath(Path.Combine(DatabaseBootstrapper.DataDirectory, "Playback"),
            profileId, movieId, episodeId);
        if (!File.Exists(path)) return null;
        try
        {
            var json = await File.ReadAllTextAsync(path, ct);
            var progress = JsonSerializer.Deserialize<PlaybackProgress>(json);
            if (progress is null || progress.MovieFileId != fileId ||
                progress.EpisodeId != episodeId) return null;
            if (progress.DurationSeconds > 0 &&
                progress.PositionSeconds >= progress.DurationSeconds - 30)
            {
                await ClearProgressAsync(profileId, movieId, ct, episodeId);
                return null;
            }
            return progress;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string ProgressPath(string directory, int profileId, int movieId, int? episodeId = null) =>
        Path.Combine(directory, episodeId.HasValue
            ? $"profile-{profileId}-episode-{episodeId.Value}.json"
            : $"profile-{profileId}-movie-{movieId}.json");

    private static string LanguagePreference(string value) => value switch
    {
        "fa" => "fa,per,fas,en",
        "en" => "en,fa,per,fas",
        _ => ""
    };

    private static string? ChooseSubtitle(IReadOnlyList<PlaybackSubtitle> subtitles, string language)
    {
        if (language == "off") return null;
        var existing = subtitles.Where(x => File.Exists(x.FilePath)).OrderByDescending(x => x.IsDefault).ToList();
        if (language is "fa" or "en")
            return existing.FirstOrDefault(x => x.LanguageCode.Equals(language,
                StringComparison.OrdinalIgnoreCase))?.FilePath
                ?? existing.FirstOrDefault()?.FilePath;
        return existing.FirstOrDefault()?.FilePath;
    }

    private static int ResolutionRank(string? resolution) => resolution?.ToUpperInvariant() switch
    {
        "4K" or "2160P" => 5, "1440P" => 4, "1080P" => 3,
        "720P" => 2, "576P" => 1, "480P" => 0, _ => -1
    };
}
