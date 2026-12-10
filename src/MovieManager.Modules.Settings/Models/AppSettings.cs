namespace MovieManager.Modules.Settings.Models;

public sealed class AppSettings
{
    public string Language { get; set; } = "fa";
    public bool LibraryMonitoringEnabled { get; set; }
    public double DefaultSubtitleDelaySeconds { get; set; }
    public string DefaultPlaybackAudioLanguage { get; set; } = "auto";
    public string DefaultPlaybackSubtitleLanguage { get; set; } = "auto";
    public int DefaultPlaybackSubtitleFontSize { get; set; } = 36;
    public int DefaultPlaybackSubtitlePosition { get; set; } = 100;
    public string Theme { get; set; } = "CinemaNoir";
    public List<string> FavoriteThemes { get; set; } = new();
    public Dictionary<string,int> AdvancedAppearancePresets { get; set; } = new();
    public string AppLayout { get; set; } = "SidebarLeft";
    public string AppDensity { get; set; } = "Standard";
    public string DesignStyle { get; set; } = "CinemaPremium";
    public bool UseDesignPalette { get; set; }
    public string FfprobeExecutablePath { get; set; } =
        Environment.GetEnvironmentVariable("MOVIEMANAGER_FFPROBE_PATH") ?? "ffprobe.exe";
    public string OpenSubtitlesApiKey { get; set; } = "";
    public string OpenSubtitlesUsername { get; set; } = "";
    public string MpvExecutablePath { get; set; } = "mpv.exe";
    // The persisted setting takes priority over the legacy environment override.
    // Existing installations using MOVIEMANAGER_MEDIAINFO_PATH keep working until configured.
    public string MediaInfoCliPath { get; set; } =
        Environment.GetEnvironmentVariable("MOVIEMANAGER_MEDIAINFO_PATH") ?? "mediainfo.exe";
    public string FontFamily { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 13;
    public string PosterLayout { get; set; } = "Grid";
    public string PosterCardTheme { get; set; } = "Cinema";
    public string PeopleCardTheme { get; set; } = "Cinema";
    public string PeopleLayout { get; set; } = "Cards";
    public string PosterSize { get; set; } = "Medium";
    public double CardSpacing { get; set; } = 14;
    public int CardColumns { get; set; }
    public double CardCornerRadius { get; set; } = 10;
    public double CardShadow { get; set; } = 0.15;
    public double CardOpacity { get; set; } = 1;
    public bool CardHoverZoom { get; set; } = true;
    public bool CardTooltips { get; set; } = true;
    public bool CardShowTitle { get; set; } = true;
    public bool CardShowYear { get; set; } = true;
    public bool CardShowRating { get; set; } = true;
    public bool CardShowGenre { get; set; } = true;
    public string DataDirectory { get; set; } = "";
    public string ImageDirectory { get; set; } = "";
    public string CacheDirectory { get; set; } = "";
    public int CacheLimitMb { get; set; } = 1024;
    public bool AutoDownloadPosters { get; set; } = true;
    public bool AutoDownloadPeopleImages { get; set; } = true;
    public bool PreferPersianMetadata { get; set; } = true;
    public bool PreferPersianSubtitles { get; set; } = true;
    public bool ConfirmBeforeDelete { get; set; } = true;
    public bool StartMaximized { get; set; }
    public bool EnableAnimations { get; set; } = true;
    public bool CreateBackupBeforeRestore { get; set; } = true;
    public bool AutomaticBackupEnabled { get; set; } = true;
    public int AutomaticBackupIntervalDays { get; set; } = 7;
    public int BackupRetentionCount { get; set; } = 10;
    public DateTime? LastAutomaticBackupUtc { get; set; }
    public string TmdbApiKey { get; set; } = "";
    public string OllamaBaseUrl { get; set; } = "http://localhost:11434";
    public string OllamaModel { get; set; } = "qwen3.5:4b";
    public bool OllamaEnabled { get; set; } = true;
    public bool PersianVoiceAssistantEnabled { get; set; } = true;
    public string WhisperCliPath { get; set; } = "whisper-cli.exe";
    public string WhisperModelPath { get; set; } = "";
    public string PiperExecutablePath { get; set; } = "piper.exe";
    public string PersianPiperModelPath { get; set; } = "";
    public string ImdbScrapingMode { get; set; } = "Enabled";
    public string CustomThemeName { get; set; } = "Custom";
    public string CustomBackground { get; set; } = "#111218";
    public string CustomSurface { get; set; } = "#1B1D26";
    public string CustomText { get; set; } = "#F4F4F7";
    public string CustomAccent { get; set; } = "#8B5CF6";
}
