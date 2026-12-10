namespace MovieManager.Modules.Media.ViewModels;

public sealed record PlaybackLaunchInfo(
    int MovieId,
    string MovieTitle,
    int ProfileId,
    string ProfileName,
    int MovieFileId,
    string FilePath,
    string VersionLabel,
    double ResumeSeconds,
    IReadOnlyList<PlaybackSubtitle> ExternalSubtitles,
    bool IsEpisode = false,
    int? EpisodeId = null,
    int? NextEpisodeId = null,
    string? SeriesTitle = null,
    int? SeasonNumber = null,
    int? EpisodeNumber = null,
    double? IntroStartSeconds = null,
    double? IntroEndSeconds = null,
    double? RecapStartSeconds = null,
    double? RecapEndSeconds = null);

public sealed record PlaybackProgress(
    int ProfileId,
    int MovieId,
    int MovieFileId,
    double PositionSeconds,
    double DurationSeconds,
    DateTime UpdatedUtc,
    int? EpisodeId = null);

public sealed record PlaybackSubtitle(string FilePath, string LanguageCode, bool IsDefault);

public sealed record PlaybackPreferences(
    int ProfileId,
    string AudioLanguage,
    string SubtitleLanguage,
    string? AudioTrackId = null,
    string? SubtitleTrackId = null,
    double SubtitleDelaySeconds = 0,
    int SubtitleFontSize = 36,
    int SubtitlePosition = 100);

public sealed record SeriesEpisodeChoice(
    int EpisodeId, int SeasonNumber, int EpisodeNumber, string Title, bool IsWatched, bool HasMedia);
