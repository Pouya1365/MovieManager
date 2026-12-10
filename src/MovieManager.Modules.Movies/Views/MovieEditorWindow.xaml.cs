using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.IO;
using System.Diagnostics;
using Microsoft.Win32;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Repositories;
using MovieManager.Modules.Metadata.Models;
using MovieManager.Modules.Metadata.Providers;
using MovieManager.Modules.Metadata.Services;
using MovieManager.Modules.Metadata.Views;
using MovieManager.Modules.Settings.Services;
using MovieManager.Modules.Movies.Services;

namespace MovieManager.Modules.Movies.Views;

public partial class MovieEditorWindow : Window
{
    private static readonly HttpClient MetadataHttp = new() { Timeout = TimeSpan.FromSeconds(45) };
    private readonly int? _movieId;
    private readonly MovieRepository _repository = new();
    private readonly MovieAwardsStore _movieAwardsStore = new();
    private readonly MovieAwardCountersService _awardCountersService = new();
    private bool _awardCountersFetching;
    private bool _awardsLoading;
    private bool _awardsLoaded;
    private string _savedImdbId = "";

    private readonly List<MovieFilePathEntry> _movieFilePaths = new();
    private List<MovieArchiveLocationEditorService.StorageChoice> _archiveStorages = new();
    private int _archiveContainerRequestVersion;
    private bool _suspendArchiveSelection;
    public bool MovieFilePathsWereEdited { get; private set; }
    private readonly HashSet<string> _baselinePaths = new(StringComparer.OrdinalIgnoreCase);

    // Only explicit file choices and new/changed paths; ignore removed draft paths.
    public Task CaptureSelectedBaselinesAsync() => Movie is null ? Task.CompletedTask :
        MoviePostSaveActions.RunBaselinesAsync(Movie.Id, _movieFilePaths
            .Where(x => _baselinePaths.Contains(x.Path)).Select(x => x.Path).ToArray());
    private string _ffprobeExecutable = Environment.GetEnvironmentVariable("MOVIEMANAGER_FFPROBE_PATH") ?? "ffprobe";
    private async Task LoadFfprobeSettingAsync()
    {
        try
        {
            var configured = (await new MovieManager.Modules.Settings.Services.SettingsService().LoadAsync()).FfprobeExecutablePath;
            if (!string.IsNullOrWhiteSpace(configured)) _ffprobeExecutable = configured;
        }
        catch { /* Preserve the existing PATH fallback. */ }
    }
    private string? _scanAfterSavePath;
    private bool _scanAfterSave;
    private DateTime? _currentMediaInfoScannedUtc;

    // Called by both Add and Edit hosts after the movie has a database identity.
    // The optional technical scan runs AFTER release metadata has safely been persisted.
    public async Task SaveMovieFilePathsAsync()
    {
        if (Movie is null) return;
        if (MovieFilePathsWereEdited)
            await MovieFileLocationEditorService.SaveAsync(Movie.Id,
                _movieFilePaths.Select(x => new MovieFileLocationEditorService.FilePathChange(
                    x.Id, x.Path, x.ReleaseGroupName, x.ReleaseSource, x.ReleaseEdition,
                    x.ReleaseQuality, x.ReleaseNotes,
x.VideoFormat, x.ContainerFormat, x.HdrFormat, x.DolbyVisionProfile, x.VideoProfile, x.BitDepth, x.ChromaSubsampling, x.ColorPrimaries, x.ColorRange, x.TransferCharacteristics, x.FrameRate, x.AudioFormat, x.AudioProfile, x.AudioChannels, x.AudioSampleRate, x.SubtitleFormat, x.SubtitleLanguage, x.VideoBitrate, x.OverallBitrate, x.AudioBitrate, x.ChapterCount, x.MaxCll, x.MaxFall, x.EncoderLibrary, x.MediaInfoReportJson, x.MediaInfoScannedUtc,
                    x.ArchiveEdited, x.ArchiveStorageId, x.ArchiveContainerId,
                    x.ArchiveFolderPath, x.ArchiveSlotLabel, x.ArchiveInventoryNumber)).ToArray());
        if (!_scanAfterSave || string.IsNullOrWhiteSpace(_scanAfterSavePath)) return;
        try
        {
            if (!File.Exists(_scanAfterSavePath))
                throw new FileNotFoundException("فایل در دسترس نیست؛ محل ذخیره شد اما اسکن فنی انجام نشد.", _scanAfterSavePath);
            await new MovieMediaTrackScanService().ScanAndSaveAsync(Movie.Id, _scanAfterSavePath, _ffprobeExecutable);
        
        }
        catch (FileNotFoundException ex) when (string.Equals(ex.FileName, _ffprobeExecutable, StringComparison.OrdinalIgnoreCase))
        {
            var picker = new OpenFileDialog
            {
                Title = "برای اسکن فنی، ffprobe.exe را از پوشه FFmpeg انتخاب کن",
                Filter = "FFprobe|ffprobe.exe|فایل اجرایی|*.exe", CheckFileExists = true
            };
            if (picker.ShowDialog() == true)
            {
                _ffprobeExecutable = picker.FileName;
                try { 
                    await new MovieMediaTrackScanService().ScanAndSaveAsync(Movie.Id, _scanAfterSavePath, _ffprobeExecutable);
                }
                catch (Exception failure) { ShowOptionalScanWarning(failure.Message); }
            }
            else ShowOptionalScanWarning("مسیر فیلم ثبت شد. برای اسکن صدا و زیرنویس بعداً ffprobe را نصب یا انتخاب کن.");
        }
        catch (Exception ex) { ShowOptionalScanWarning(ex.Message); }
    }

    private static void ShowOptionalScanWarning(string message) =>
        MessageBox.Show("اطلاعات مسیر و نسخه ذخیره شدند، اما اسکن اختیاری کامل نشد:\n" + message,
            "اسکن اختیاری فیلم", MessageBoxButton.OK, MessageBoxImage.Warning);

    private sealed class MovieFilePathEntry
    {
        public int Id { get; set; }
        public int? ArchiveStorageId { get; set; }
        public int? ArchiveContainerId { get; set; }
        public string? ArchiveFolderPath { get; set; }
        public string? ArchiveSlotLabel { get; set; }
        public string? ArchiveInventoryNumber { get; set; }
        public bool ArchiveEdited { get; set; }
        public string? ArchiveStorageLabel { get; set; }
        public string Path { get; set; } = "";
        public string? ReleaseGroupName { get; set; }
        public string? ReleaseSource { get; set; }
        public string? ReleaseEdition { get; set; }
        public string? ReleaseQuality { get; set; }
        public string? ReleaseNotes { get; set; }
        public string? VideoFormat { get; set; }
        public string? ContainerFormat { get; set; }
        public string? HdrFormat { get; set; }
        public string? DolbyVisionProfile { get; set; }
        public string? VideoProfile { get; set; }
        public string? BitDepth { get; set; }
        public string? ChromaSubsampling { get; set; }
        public string? ColorPrimaries { get; set; }
        public string? ColorRange { get; set; }
        public string? TransferCharacteristics { get; set; }
        public string? FrameRate { get; set; }
        public string? AudioFormat { get; set; }
        public string? AudioProfile { get; set; }
        public string? AudioChannels { get; set; }
        public string? AudioSampleRate { get; set; }
        public string? SubtitleFormat { get; set; }
        public string? SubtitleLanguage { get; set; }
        public string? VideoBitrate { get; set; }
        public string? OverallBitrate { get; set; }
        public string? AudioBitrate { get; set; }
        public string? ChapterCount { get; set; }
        public string? MaxCll { get; set; }
        public string? MaxFall { get; set; }
        public string? EncoderLibrary { get; set; }
        public string? MediaInfoReportJson { get; set; }
        public DateTime? MediaInfoScannedUtc { get; set; }
        public string Availability => File.Exists(Path) ? "روی هارد موجود است" : "در دسترس نیست";
        public string? Resolution { get; set; }
        public string? VideoCodec { get; set; }
        public string? AudioCodec { get; set; }
        public string? Container { get; set; }
        public string TechnicalDescription => string.Join(" / ",
            new[] { Resolution, VideoCodec, AudioCodec, Container }.Where(x => !string.IsNullOrWhiteSpace(x)));
    }


    public Movie? Movie { get; private set; }
    public bool MetadataWasRefreshed { get; private set; }
    private MovieRelationsEditDraft? _relatedMetadataDraft;
    public bool RelatedMetadataWasEdited => _relatedMetadataDraft is not null;

    public Task SaveRelatedMetadataAsync() => _relatedMetadataDraft is null || !_movieId.HasValue
        ? Task.CompletedTask : MovieRelationsEditService.SaveAsync(_movieId.Value, _relatedMetadataDraft);
    public MovieBudgetEdit? BudgetEdit { get; private set; }
    public MovieBudgetEdit? WorldwideGrossEdit { get; private set; }
    private MovieBudgetEdit? _originalBudget;
    private MovieBudgetEdit? _originalWorldwideGross;
    private string? _originalPersianPoster;
    private string? _originalPrimaryPoster;
    private string _originalSpokenLanguages = "";
    private int? _originalImdbTopRank;
    public bool ImdbTopRankWasEdited { get; private set; }
    public int? ImdbTopRankEdit { get; private set; }
    public Task SaveImdbTopRankAsync() => Movie is null || !ImdbTopRankWasEdited
        ? Task.CompletedTask : MovieImdbRankEditorService.SaveManualAsync(Movie.Id, ImdbTopRankEdit);

    private int _artworkRequestVersion;
    public bool SpokenLanguagesWasEdited { get; private set; }
    public Task SaveSpokenLanguagesAsync() => Movie is null || !SpokenLanguagesWasEdited
        ? Task.CompletedTask
        : MovieSpokenLanguagesEditorService.SaveAsync(Movie.Id, SpokenLanguagesBox.Text);
    public bool PersianPosterWasEdited { get; private set; }
    public string? PersianPosterEdit { get; private set; }

    public MovieEditorWindow() => InitializeAndFocus();

    public MovieEditorWindow(Movie movie)
    {
        ArgumentNullException.ThrowIfNull(movie);
        _movieId = movie.Id;
        InitializeAndFocus();
        HeaderText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Edit movie metadata");
        PopulateEditor(movie);
    }

    private void InitializeAndFocus()
    {
        InitializeComponent();
        _ = LoadFfprobeSettingAsync();
        CountryCodesBox.TextChanged += (_, _) => RefreshCountrySummary();
        OriginalLanguageBox.TextChanged += (_, _) => RefreshLanguageSummary();
        SpokenLanguagesBox.TextChanged += (_, _) => RefreshLanguageSummary();
        RefreshMetadataButton.IsEnabled = _movieId.HasValue;
        RefreshImdbButton.IsEnabled = _movieId.HasValue;
        EditRelationsButton.IsEnabled = _movieId.HasValue;
        ReviewAwardsButton.IsEnabled = _movieId.HasValue;
        RefreshAwardCountersButton.IsEnabled = _movieId.HasValue;
        Loaded += async (_, _) =>
        {
            SaveMovieButton.IsEnabled = false;
            try
            {
                await LoadArchiveChoicesAsync();
            }
            catch (Exception ex)
            {
                MovieArchiveStatusText.Text = "بارگذاری هاردهای آرشیو ممکن نشد: " + ex.Message;
            }
            try
            {
                await LoadExistingReleaseGroupsAsync();
            }
            catch { /* A missing or unavailable database must not block the editor. */ }
            try
            {
                if (_movieId.HasValue)
                {
                    _originalBudget = await _repository.GetBudgetAsync(_movieId.Value);
                    _originalWorldwideGross = await _repository.GetWorldwideGrossAsync(_movieId.Value);
                    await LoadPersianPosterAsync();
                    await LoadProductionMetadataAsync();
                    _originalImdbTopRank = await MovieImdbRankEditorService.GetAsync(_movieId.Value);
                    ImdbTopRankBox.Text = _originalImdbTopRank?.ToString(CultureInfo.InvariantCulture) ?? "";
                    BudgetBox.Text = _originalBudget is null ? "" : string.Format(CultureInfo.InvariantCulture, "{0:0.############################}", _originalBudget.Amount);
                    BudgetCurrencyBox.Text = _originalBudget?.CurrencyCode ?? "USD";
                    RevenueBox.Text = _originalWorldwideGross is null ? "" : string.Format(CultureInfo.InvariantCulture, "{0:0.############################}", _originalWorldwideGross.Amount);
                    RevenueCurrencyBox.Text = _originalWorldwideGross?.CurrencyCode ?? "USD";
                }
                SaveMovieButton.IsEnabled = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show("بودجهٔ قبلی بارگذاری نشد؛ برای جلوگیری از تغییر ناخواسته، فرم را ببندید و دوباره باز کنید.\n" + ex.Message);
            }
            await ApplyDesignPresentationAsync();
            OriginalTitleBox.Focus();
            await LoadAwardCountersOnOpenAsync();
        };
    }

    // Award summary is independent of manually approved individual award records.
    // A cached snapshot is preferred; IMDb is visited at most once for a missing summary.
    private async Task LoadAwardCountersOnOpenAsync()
    {
        if (!_movieId.HasValue) return;
        var imdbId = _savedImdbId;
        if (string.IsNullOrWhiteSpace(imdbId))
        {
            AwardCountersStatusText.Text = "این فیلم شناسه IMDb ندارد.";
            return;
        }
        try
        {
            var cached = await _awardCountersService.LoadCachedAsync(_movieId.Value, imdbId);
            if (cached is { HasAny: true })
            {
                ShowAwardCounters(cached);
                AwardCountersStatusText.Text = "آمار ثبت‌شده IMDb؛ برای بررسی مجدد از دکمه به‌روزرسانی استفاده کنید.";
                return;
            }
        }
        catch (Exception ex)
        {
            AwardCountersStatusText.Text = "خواندن آمار ذخیره‌شده ناموفق بود: " + ex.Message;
        }
        await RefreshAwardCountersAsync(imdbId);
    }

    private async void RefreshAwardCounters_Click(object sender, RoutedEventArgs e)
    {
        if (!_movieId.HasValue) return;
        var imdbId = ImdbBox.Text.Trim();
        if (!string.Equals(imdbId, _savedImdbId, StringComparison.OrdinalIgnoreCase))
        {
            AwardCountersStatusText.Text = "شناسه IMDb تغییر کرده است؛ ابتدا تغییرات فیلم را ذخیره و دوباره باز کنید.";
            return;
        }
        await RefreshAwardCountersAsync(imdbId);
    }

    private async Task RefreshAwardCountersAsync(string imdbId)
    {
        if (!_movieId.HasValue || _awardCountersFetching || string.IsNullOrWhiteSpace(imdbId)) return;
        _awardCountersFetching = true;
        RefreshAwardCountersButton.IsEnabled = false;
        try
        {
            AwardCountersStatusText.Text = "در حال دریافت آمار IMDb…";
            var counters = await _awardCountersService.RefreshAsync(_movieId.Value, imdbId);
            ShowAwardCounters(counters);
            AwardCountersStatusText.Text = "آمار از IMDb دریافت و برای استفاده بعدی ذخیره شد. «—» یعنی IMDb آن شمارنده را مشخص نکرده است.";
        }
        catch (Exception ex)
        {
            // Do not erase cached numbers when network or IMDb is temporarily unavailable.
            AwardCountersStatusText.Text = "دریافت آمار IMDb ناموفق بود: " + ex.Message;
        }
        finally
        {
            _awardCountersFetching = false;
            RefreshAwardCountersButton.IsEnabled = true;
        }
    }

    private void ShowAwardCounters(MovieAwardCounters counters)
    {
        static string Display(int? count) => count?.ToString(CultureInfo.InvariantCulture) ?? "—";
        OscarWinsCountText.Text = Display(counters.OscarWins);
        OscarNominationsCountText.Text = Display(counters.OscarNominations);
        AllAwardWinsCountText.Text = Display(counters.TotalWins);
        AllAwardNominationsCountText.Text = Display(counters.TotalNominations);
    }

    private async void EditorTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // SelectionChanged also bubbles from the DataGrid and ComboBoxes inside a tab.
        if (!ReferenceEquals(e.OriginalSource, EditorTabs) ||
            !ReferenceEquals(EditorTabs.SelectedItem, AwardsTab) || _awardsLoaded)
            return;
        await LoadSavedAwardsAsync();
    }

    private async Task LoadSavedAwardsAsync()
    {
        if (_awardsLoading) return;
        if (!_movieId.HasValue)
        {
            SavedAwardsGrid.ItemsSource = null;
            AwardsStatusText.Text = "ابتدا فیلم را ذخیره کنید تا امکان ثبت و نمایش جوایز فراهم شود.";
            return;
        }
        _awardsLoading = true;
        try
        {
            AwardsStatusText.Text = "در حال خواندن جوایز ثبت‌شده…";
            var saved = await _movieAwardsStore.GetForMovieAsync(_movieId.Value);
            SavedAwardsGrid.ItemsSource = saved.Select(record => new SavedAwardRow
            {
                Year = record.Year ?? "—",
                AwardOrganization = record.AwardOrganization ?? "—",
                AwardText = record.AwardText,
                Category = record.Category ?? "—",
                Recipient = record.Recipient ?? "—",
                Outcome = record.IsWinner == true ? "برنده" : record.IsWinner == false ? "نامزد" : "نامشخص",
                Provider = record.Provider
            }).ToList();
            _awardsLoaded = true;
            AwardsStatusText.Text = saved.Count == 0
                ? "هنوز جایزه‌ای برای این فیلم در کتابخانه ثبت نشده است. روی «دریافت و مدیریت جوایز IMDb» بزنید. ممکن است IMDb جزئیات را به‌صورت ساختاریافته در دسترس نگذارد."
                : $"{saved.Count} مورد جایزه یا نامزدی ذخیره‌شده برای این فیلم نمایش داده می‌شود.";
        }
        catch (Exception ex)
        {
            _awardsLoaded = false;
            SavedAwardsGrid.ItemsSource = null;
            AwardsStatusText.Text = "خواندن جوایز ناموفق بود: " + ex.Message;
        }
        finally { _awardsLoading = false; }
    }

    private async void ReloadAwards_Click(object sender, RoutedEventArgs e)
    {
        _awardsLoaded = false;
        await LoadSavedAwardsAsync();
    }

    private async void ReviewAwards_Click(object sender, RoutedEventArgs e)
    {
        if (!_movieId.HasValue)
        {
            AwardsStatusText.Text = "ابتدا فیلم را ذخیره کنید، سپس جوایز IMDb را دریافت کنید.";
            return;
        }
        var currentImdbId = ImdbBox.Text.Trim();
        if (!string.Equals(currentImdbId, _savedImdbId, StringComparison.OrdinalIgnoreCase))
        {
            AwardsStatusText.Text = "شناسه IMDb در فرم تغییر کرده است. ابتدا تغییرات فیلم را ذخیره کنید و دوباره وارد ویرایش شوید تا جوایز به فیلم اشتباه متصل نشوند.";
            return;
        }
        try
        {
            var dialog = new AwardsReviewWindow(_movieId.Value, currentImdbId) { Owner = this };
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            AwardsStatusText.Text = "بازکردن مدیریت جوایز ناموفق بود: " + ex.Message;
            return;
        }
        _awardsLoaded = false;
        await LoadSavedAwardsAsync();
    }

    public sealed class SavedAwardRow
    {
        public string Year { get; init; } = "";
        public string AwardOrganization { get; init; } = "";
        public string AwardText { get; init; } = "";
        public string Category { get; init; } = "";
        public string Recipient { get; init; } = "";
        public string Outcome { get; init; } = "";
        public string Provider { get; init; } = "";
    }

    private void PopulateEditor(Movie movie)
    {
        _movieFilePaths.Clear();
        foreach (var file in movie.Files.OrderBy(x => x.FilePath))
            _movieFilePaths.Add(new MovieFilePathEntry
            {
                Id = file.Id, Path = file.FilePath,
                ReleaseGroupName = file.ReleaseGroupName, ReleaseSource = file.ReleaseSource,
                ReleaseEdition = file.ReleaseEdition, ReleaseQuality = file.ReleaseQuality,
                ReleaseNotes = file.ReleaseNotes, Resolution = file.Resolution,
                VideoCodec = file.VideoCodec, AudioCodec = file.AudioCodec, Container = file.Container,
                VideoFormat = file.VideoFormat, ContainerFormat = file.ContainerFormat, HdrFormat = file.HdrFormat, DolbyVisionProfile = file.DolbyVisionProfile, VideoProfile = file.VideoProfile, BitDepth = file.BitDepth, ChromaSubsampling = file.ChromaSubsampling, ColorPrimaries = file.ColorPrimaries, ColorRange = file.ColorRange, TransferCharacteristics = file.TransferCharacteristics, FrameRate = file.FrameRate, AudioFormat = file.AudioFormat, AudioProfile = file.AudioProfile, AudioChannels = file.AudioChannels, AudioSampleRate = file.AudioSampleRate, SubtitleFormat = file.SubtitleFormat, SubtitleLanguage = file.SubtitleLanguage, VideoBitrate = file.VideoBitrate, OverallBitrate = file.OverallBitrate, AudioBitrate = file.AudioBitrate, ChapterCount = file.ChapterCount, MaxCll = file.MaxCll, MaxFall = file.MaxFall, EncoderLibrary = file.EncoderLibrary, MediaInfoReportJson = file.MediaInfoReportJson, MediaInfoScannedUtc = file.MediaInfoScannedUtc
            });
        InitializeReleaseGroupOptions();
        RefreshMovieFilePaths();
        OriginalTitleBox.Text = movie.TitleOriginal;
        PersianTitleBox.Text = movie.TitleLocalized ?? "";
        YearBox.Text = movie.ReleaseYear?.ToString(CultureInfo.InvariantCulture) ?? "";
        RuntimeBox.Text = movie.RuntimeMinutes?.ToString(CultureInfo.InvariantCulture) ?? "";
        ImdbBox.Text = movie.ImdbId ?? "";
        _savedImdbId = movie.ImdbId ?? "";
        TmdbBox.Text = movie.TmdbId?.ToString(CultureInfo.InvariantCulture) ?? "";
        OriginalLanguageBox.Text = movie.OriginalLanguage ?? "";
        CountryCodesBox.Text = movie.CountryCodes ?? "";
        GenresBox.Text = string.Join(MovieMetadataLabels.IsPersian ? "، " : ", ",
            SplitList(FormatGenres(movie.GenresJson)).Select(MovieMetadataLabels.Genre));
        AgeRatingBox.Text = movie.AgeRating ?? "";
        OverviewOriginalBox.Text = movie.OverviewOriginal ?? "";
        OverviewLocalizedBox.Text = movie.OverviewLocalized ?? "";
        _originalPrimaryPoster = movie.PosterPath;
        PosterPathBox.Text = _originalPrimaryPoster ?? "";
        BackdropPathBox.Text = movie.BackdropPath ?? "";
        RefreshArtworkPreviews();
        ImdbRatingBox.Text = FormatNumber(movie.ImdbRating);
        TmdbRatingBox.Text = FormatNumber(movie.TmdbRating);
        RtCriticBox.Text = FormatNumber(movie.RottenTomatoesCriticScore);
        RtAudienceBox.Text = FormatNumber(movie.RottenTomatoesAudienceScore);
        RatingBox.Text = FormatNumber(movie.PersonalRating);
        NotesBox.Text = movie.PersonalNotes ?? "";
        StatusBox.SelectedIndex = movie.WatchStatus switch { "Watching" => 1, "Watched" => 2, _ => 0 };
    }

    private void RefreshMovieFilePaths(MovieFilePathEntry? focus = null)
    {
        MovieFilesEditorGrid.ItemsSource = null;
        MovieFilesEditorGrid.ItemsSource = _movieFilePaths.OrderBy(x => x.Path).ToList();
        if (focus is not null) MovieFilesEditorGrid.SelectedItem = focus;
    }

    private void MovieFilesEditorGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MovieFilesEditorGrid.SelectedItem is MovieFilePathEntry selected)
        {
            MovieFilePathBox.Text = selected.Path;
            _suspendArchiveSelection = true;
            MovieArchiveStorageBox.SelectedValue = selected.ArchiveStorageId;
            _suspendArchiveSelection = false;
            _ = RefreshArchiveContainersAsync(selected.ArchiveStorageId, selected.ArchiveContainerId);
            MovieArchiveFolderBox.Text = selected.ArchiveFolderPath ?? "";
            MovieArchiveSlotBox.Text = selected.ArchiveSlotLabel ?? "";
            MovieArchiveNumberBox.Text = selected.ArchiveInventoryNumber ?? "";
            MovieArchiveStatusText.Text = selected.ArchiveStorageId.HasValue
                ? "محل آرشیو قبلی بارگذاری شد؛ می‌توانی آن را اصلاح کنی."
                : "این فایل هنوز به هارد آرشیو متصل نشده است.";
            SelectReleaseOption(FileReleaseGroupBox, selected.ReleaseGroupName);
            SelectReleaseOption(FileReleaseSourceBox, selected.ReleaseSource);
            SelectReleaseOption(FileReleaseEditionBox, selected.ReleaseEdition);
            SelectReleaseOption(FileReleaseQualityBox, selected.ReleaseQuality);
            FileReleaseNotesBox.Text = selected.ReleaseNotes ?? "";
            SelectReleaseOption(MediaInfoVideoFormatBox, selected.VideoFormat);
            SelectReleaseOption(MediaInfoContainerFormatBox, selected.ContainerFormat);
            SelectReleaseOption(MediaInfoHdrFormatBox, selected.HdrFormat);
            SelectReleaseOption(MediaInfoDolbyVisionProfileBox, selected.DolbyVisionProfile);
            SelectReleaseOption(MediaInfoVideoProfileBox, selected.VideoProfile);
            SelectReleaseOption(MediaInfoBitDepthBox, selected.BitDepth);
            SelectReleaseOption(MediaInfoChromaSubsamplingBox, selected.ChromaSubsampling);
            SelectReleaseOption(MediaInfoColorPrimariesBox, selected.ColorPrimaries);
            SelectReleaseOption(MediaInfoColorRangeBox, selected.ColorRange);
            SelectReleaseOption(MediaInfoTransferCharacteristicsBox, selected.TransferCharacteristics);
            SelectReleaseOption(MediaInfoFrameRateBox, selected.FrameRate);
            SelectReleaseOption(MediaInfoAudioFormatBox, selected.AudioFormat);
            SelectReleaseOption(MediaInfoAudioProfileBox, selected.AudioProfile);
            SelectReleaseOption(MediaInfoAudioChannelsBox, selected.AudioChannels);
            SelectReleaseOption(MediaInfoAudioSampleRateBox, selected.AudioSampleRate);
            SelectReleaseOption(MediaInfoSubtitleFormatBox, selected.SubtitleFormat);
            SelectReleaseOption(MediaInfoSubtitleLanguageBox, selected.SubtitleLanguage);
            MediaInfoVideoBitrateBox.Text = selected.VideoBitrate ?? "";
            MediaInfoOverallBitrateBox.Text = selected.OverallBitrate ?? "";
            MediaInfoAudioBitrateBox.Text = selected.AudioBitrate ?? "";
            MediaInfoChapterCountBox.Text = selected.ChapterCount ?? "";
            MediaInfoMaxCllBox.Text = selected.MaxCll ?? "";
            MediaInfoMaxFallBox.Text = selected.MaxFall ?? "";
            MediaInfoEncoderLibraryBox.Text = selected.EncoderLibrary ?? "";
            MediaInfoReportJsonBox.Text = selected.MediaInfoReportJson ?? "";
            _currentMediaInfoScannedUtc = selected.MediaInfoScannedUtc;
            MediaInfoScanSummaryText.Text = selected.MediaInfoScannedUtc.HasValue ? "گزارش اسکن‌شده MediaInfo: " + selected.MediaInfoScannedUtc.Value.ToLocalTime().ToString("g") : "فایل هنوز با MediaInfo اسکن نشده است.";
            TechnicalScanSummaryText.Text = selected.TechnicalDescription.Length == 0
                ? "برای این نسخه هنوز مشخصات فنی در دیتابیس ثبت نشده است."
                : "مشخصات ثبت‌شده: " + selected.TechnicalDescription;
            MovieFilePathStatusText.Text = selected.Availability + " — می‌توانی آدرس انتخاب‌شده را اصلاح کنی.";
        }
    }

    private async Task LoadArchiveChoicesAsync(int? selectStorageId = null)
    {
        _archiveStorages = await MovieArchiveLocationEditorService.GetStorageAsync();
        _suspendArchiveSelection = true;
        MovieArchiveStorageBox.ItemsSource = _archiveStorages;
        MovieArchiveStorageBox.SelectedValue = selectStorageId;
        _suspendArchiveSelection = false;
        if (_movieId.HasValue)
        {
            foreach (var assignment in await MovieArchiveLocationEditorService.GetForMovieAsync(_movieId.Value))
            {
                var file = _movieFilePaths.FirstOrDefault(x => x.Id == assignment.MovieFileId);
                if (file is null || file.ArchiveEdited) continue;
                file.ArchiveStorageId = assignment.StorageUnitId;
                file.ArchiveContainerId = assignment.ContainerId;
                file.ArchiveFolderPath = assignment.FolderPath;
                file.ArchiveSlotLabel = assignment.SlotLabel;
                file.ArchiveInventoryNumber = assignment.InventoryNumber;
                file.ArchiveStorageLabel = _archiveStorages.FirstOrDefault(s => s.Id == assignment.StorageUnitId)?.Label;
            }
            var chosen = MovieFilesEditorGrid.SelectedItem as MovieFilePathEntry;
            RefreshMovieFilePaths(chosen);
        }
    }

    private async void MovieArchiveStorage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspendArchiveSelection) return;
        var storageId = MovieArchiveStorageBox.SelectedValue is int id ? id : (int?)null;
        await RefreshArchiveContainersAsync(storageId, null);
    }

    private async Task RefreshArchiveContainersAsync(int? storageId, int? selectedContainerId)
    {
        var request = ++_archiveContainerRequestVersion;
        try
        {
            var choices = storageId.HasValue
                ? await MovieArchiveLocationEditorService.GetContainersAsync(storageId.Value)
                : new List<MovieArchiveLocationEditorService.ContainerChoice>();
            if (request != _archiveContainerRequestVersion) return;
            MovieArchiveContainerBox.ItemsSource = choices;
            MovieArchiveContainerBox.SelectedValue = selectedContainerId;
        }
        catch (Exception ex)
        {
            if (request == _archiveContainerRequestVersion)
                MovieArchiveStatusText.Text = "خواندن محفظه‌ها ممکن نشد: " + ex.Message;
        }
    }

    private void SuggestArchiveFolder_Click(object sender, RoutedEventArgs e) => SuggestArchiveFolder();

    private void ChooseMovieArchiveFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "پوشه محل نگهداری فیلم را انتخاب کن" };
        if (picker.ShowDialog(this) != true) return;
        MovieArchiveFolderBox.Text = ToArchiveFolderPath(picker.FolderName);
        MovieArchiveStatusText.Text = "پوشه انتخاب شد. برای ثبت نهایی، فیلم را ذخیره کن.";
    }

    private string ToArchiveFolderPath(string directory)
    {
        var storageId = MovieArchiveStorageBox.SelectedValue is int id ? id : (int?)null;
        var storageRoot = _archiveStorages.FirstOrDefault(x => x.Id == storageId)?.RootPath;
        if (!string.IsNullOrWhiteSpace(storageRoot) && System.IO.Path.IsPathFullyQualified(storageRoot))
        {
            var root = System.IO.Path.GetFullPath(storageRoot).TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
            var normalizedDirectory = System.IO.Path.GetFullPath(directory);
            if (normalizedDirectory.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return normalizedDirectory[root.Length..];
            if (string.Equals(normalizedDirectory.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                return ".";
        }
        return directory;
    }

    private void SuggestArchiveFolder(bool onlyWhenEmpty = false)
    {
        if (onlyWhenEmpty && !string.IsNullOrWhiteSpace(MovieArchiveFolderBox.Text)) return;
        var filePath = MovieFilePathBox.Text.Trim().Trim('"');
        if (!System.IO.Path.IsPathFullyQualified(filePath)) return;
        var directory = System.IO.Path.GetDirectoryName(filePath);
        if (string.IsNullOrWhiteSpace(directory)) return;
        MovieArchiveFolderBox.Text = ToArchiveFolderPath(directory);
        MovieArchiveStatusText.Text = "پوشه از آدرس فایل پیشنهاد شد. قبل از ذخیره آن را بررسی کن.";
    }

    private void ClearMovieArchive_Click(object sender, RoutedEventArgs e)
    {
        if (MovieFilesEditorGrid.SelectedItem is MovieFilePathEntry entry && entry.ArchiveStorageId.HasValue &&
            MessageBox.Show(this, "انتساب آرشیو این فایل از دیتابیس برداشته شود؟ خود فایل و مشخصات آن باقی می‌ماند.",
                "حذف انتساب آرشیو", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _suspendArchiveSelection = true;
        MovieArchiveStorageBox.SelectedIndex = -1;
        MovieArchiveContainerBox.SelectedIndex = -1;
        _suspendArchiveSelection = false;
        MovieArchiveFolderBox.Clear();
        MovieArchiveSlotBox.Clear();
        MovieArchiveNumberBox.Clear();
        MovieArchiveStatusText.Text = "انتساب هارد پاک شد. برای اعمال، «ذخیره تغییرات» را بزن.";
        if (MovieFilesEditorGrid.SelectedItem is MovieFilePathEntry selected)
        {
            selected.ArchiveEdited = true;
            selected.ArchiveStorageId = null;
            selected.ArchiveContainerId = null;
            selected.ArchiveStorageLabel = null;
            selected.ArchiveFolderPath = null;
            selected.ArchiveSlotLabel = null;
            selected.ArchiveInventoryNumber = null;
            MovieFilePathsWereEdited = true;
            RefreshMovieFilePaths(selected);
        }
    }

    private async void AddMovieArchiveStorage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Window
        {
            Owner = this, Title = "ثبت هارد جدید در آرشیو", Width = 500, Height = 315,
            MinWidth = 380, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(35, 30, 42)),
            Foreground = Brushes.White, FlowDirection = FlowDirection.RightToLeft
        };
        var panel = new StackPanel { Margin = new Thickness(18) };
        static TextBox AddField(StackPanel panel, string title, string? hint)
        {
            panel.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0, 0, 0, 4) });
            var input = new TextBox { MinHeight = 31, Margin = new Thickness(0, 0, 0, 9),
                FlowDirection = FlowDirection.LeftToRight, TextAlignment = TextAlignment.Left,
                ToolTip = hint };
            panel.Children.Add(input);
            return input;
        }
        var code = AddField(panel, "کد یکتای هارد (مثلاً HDD-03)", null);
        var name = AddField(panel, "نام هارد (مثلاً هارد فیلم‌های کلاسیک)", null);
        var root = AddField(panel, "ریشه هارد (اختیاری؛ مثلاً H:\\Movies)", "در آینده برای پیشنهاد پوشه استفاده می‌شود");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var save = new Button { Content = "ثبت هارد", Padding = new Thickness(16, 7, 16, 7), IsDefault = true, Margin = new Thickness(0, 0, 10, 0) };
        var cancel = new Button { Content = "انصراف", Padding = new Thickness(16, 7, 16, 7), IsCancel = true };
        save.Click += (_, _) => { dialog.DialogResult = true; };
        buttons.Children.Add(save); buttons.Children.Add(cancel); panel.Children.Add(buttons);
        dialog.Content = panel;
        if (dialog.ShowDialog() != true) return;
        try
        {
            var added = await MovieArchiveLocationEditorService.AddStorageAsync(code.Text, name.Text, root.Text);
            await LoadArchiveChoicesAsync(added.Id);
            MovieArchiveStorageBox.SelectedValue = added.Id;
            MovieArchiveStatusText.Text = "هارد جدید ثبت شد؛ پوشه و شماره را مشخص کن و سپس فیلم را ذخیره کن.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "ثبت هارد", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // The user chooses a readable label; Tag holds the original canonical database value.
    // Existing values are added as options instead of silently lost when opening an old file.
    private static string? SelectedReleaseOption(ComboBox box)
    {
        if (box.SelectedItem is not ComboBoxItem item) return null;
        return EmptyToNull(item.Tag?.ToString() ?? item.Content?.ToString());
    }

    private static void SelectReleaseOption(ComboBox box, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) { box.SelectedIndex = -1; return; }
        var current = box.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
            string.Equals(item.Tag?.ToString() ?? item.Content?.ToString(), value,
                StringComparison.OrdinalIgnoreCase));
        if (current is null)
        {
            current = new ComboBoxItem { Content = value, Tag = value };
            box.Items.Add(current);
        }
        box.SelectedItem = current;
    }

    private void InitializeReleaseGroupOptions()
    {
        foreach (var group in new[]
        {
            "YIFY", "YTS", "SPARKS", "EVO", "RARBG", "FGT", "ION10", "NTb",
            "FLUX", "PSA", "QxR", "Tigole", "CtrlHD", "DON", "Other"
        })
            AddReleaseGroupOption(group);
        foreach (var group in _movieFilePaths.Select(x => x.ReleaseGroupName)
                     .Where(x => !string.IsNullOrWhiteSpace(x)))
            AddReleaseGroupOption(group!);
    }

    private void AddReleaseGroupOption(string value)
    {
        if (FileReleaseGroupBox.Items.OfType<ComboBoxItem>().Any(item =>
                string.Equals(item.Tag?.ToString(), value, StringComparison.OrdinalIgnoreCase)))
            return;
        FileReleaseGroupBox.Items.Add(new ComboBoxItem { Content = value, Tag = value });
    }

    private async Task LoadExistingReleaseGroupsAsync()
    {
        InitializeReleaseGroupOptions();
        await using var db = DatabaseBootstrapper.CreateContext();
        var savedGroups = await db.MovieFileAttributeDefinitions.AsNoTracking()
            .Where(value => value.Category == nameof(MovieFile.ReleaseGroupName))
            .Select(value => value.Code)
            .Distinct().ToListAsync();
        foreach (var value in savedGroups)
            if (!string.IsNullOrWhiteSpace(value)) AddReleaseGroupOption(value.Trim());
    }

    private void AddReleaseGroup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Window
        {
            Title = "افزودن گروه انتشار",
            Owner = this,
            Width = 430,
            Height = 195,
            MinWidth = 350,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(35, 30, 42)),
            Foreground = Brushes.White,
            FlowDirection = FlowDirection.RightToLeft
        };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "نام گروه انتشار جدید (مثل SPARKS)", Margin = new Thickness(0, 0, 0, 10) });
        var input = new TextBox
        {
            MinHeight = 34, FlowDirection = FlowDirection.LeftToRight,
            TextAlignment = TextAlignment.Left, MaxLength = 200
        };
        panel.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        var save = new Button { Content = "افزودن به فهرست", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "انصراف", Padding = new Thickness(12, 6, 12, 6), IsCancel = true };
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(input.Text))
            {
                MessageBox.Show(dialog, "نام گروه انتشار را وارد کن.", "نام خالی", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            dialog.DialogResult = true;
        };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        dialog.Loaded += (_, _) => input.Focus();
        if (dialog.ShowDialog() != true) return;
        var value = input.Text.Trim();
        AddReleaseGroupOption(value);
        SelectReleaseOption(FileReleaseGroupBox, value);
        MovieFilePathStatusText.Text = "گروه به فهرست انتخاب اضافه شد. برای ذخیره همراه فایل، «ثبت مسیر در فهرست» و سپس «ذخیره تغییرات» را بزن.";
    }

    private void DetectReleaseFromFilename_Click(object sender, RoutedEventArgs e) =>
        SuggestReleaseFromName(onlyMissing: false, askBeforeReplace: true);

    private void SuggestReleaseFromName(bool onlyMissing, bool askBeforeReplace)
    {
        var path = MovieFilePathBox.Text.Trim().Trim('"');
        if (path.Length == 0) { MovieFilePathStatusText.Text = "اول فایل را انتخاب کن."; return; }
        var suggestion = MovieReleaseFileNameAnalyzer.Analyze(path);
        if (!suggestion.HasValues)
        {
            MovieFilePathStatusText.Text = "از نام این فایل اطلاعات معتبری تشخیص داده نشد. گزینه‌ها را از فهرست انتخاب کن.";
            return;
        }
        var summary = $"گروه: {suggestion.Group ?? "نامشخص"} | منبع: {suggestion.Source ?? "نامشخص"} | " +
            $"نسخه: {suggestion.Edition ?? "نامشخص"} | کیفیت: {suggestion.Quality ?? "نامشخص"} | " +
            $"ویژگی‌ها: {suggestion.Notes ?? "نامشخص"}";
        if (askBeforeReplace && MessageBox.Show(this,
            "این موارد فقط از نام فایل حدس زده شده‌اند و ممکن است نادرست باشند:\n\n" + summary +
            "\n\nجایگزینی فقط فیلدهایی که از نام قابل‌تشخیص‌اند انجام شود؟",
            "بررسی پیشنهادهای فایل", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        if (suggestion.Group is not null && (!onlyMissing || SelectedReleaseOption(FileReleaseGroupBox) is null))
        {
            AddReleaseGroupOption(suggestion.Group);
            SelectReleaseOption(FileReleaseGroupBox, suggestion.Group);
        }
        if (suggestion.Source is not null && (!onlyMissing || SelectedReleaseOption(FileReleaseSourceBox) is null))
            SelectReleaseOption(FileReleaseSourceBox, suggestion.Source);
        if (suggestion.Edition is not null && (!onlyMissing || SelectedReleaseOption(FileReleaseEditionBox) is null))
            SelectReleaseOption(FileReleaseEditionBox, suggestion.Edition);
        if (suggestion.Quality is not null && (!onlyMissing || SelectedReleaseOption(FileReleaseQualityBox) is null))
            SelectReleaseOption(FileReleaseQualityBox, suggestion.Quality);
        if (suggestion.Notes is not null && (!onlyMissing || string.IsNullOrWhiteSpace(FileReleaseNotesBox.Text)))
            FileReleaseNotesBox.Text = suggestion.Notes;
        MovieFilePathStatusText.Text = "پیشنهادها در فرم قرار گرفتند، هنوز ذخیره نشده‌اند. بعد از بررسی، «ثبت مسیر در فهرست» و «ذخیره تغییرات» را بزن.";
    }

    private async void PreviewMediaFile_Click(object sender, RoutedEventArgs e)
    {
        var path = MovieFilePathBox.Text.Trim().Trim('"');
        if (!File.Exists(path))
        {
            MovieFilePathStatusText.Text = "برای اسکن فنی، یک فایل موجود روی هارد انتخاب کن. مسیرهای آفلاین را بدون اسکن ذخیره کن.";
            return;
        }
        PreviewMediaFileButton.IsEnabled = false;
        TechnicalScanSummaryText.Text = "در حال بررسی مشخصات واقعی فایل با ffprobe…";
        try
        {
            MovieMediaTrackScanService.TechnicalPreview preview;
            try { preview = await new MovieMediaTrackScanService().PreviewAsync(path, _ffprobeExecutable); }
            catch (FileNotFoundException ex) when (string.Equals(ex.FileName, _ffprobeExecutable, StringComparison.OrdinalIgnoreCase))
            {
                var picker = new OpenFileDialog
                {
                    Title = "فایل ffprobe.exe را از پوشه FFmpeg انتخاب کن",
                    Filter = "FFprobe|ffprobe.exe|فایل اجرایی|*.exe", CheckFileExists = true
                };
                if (picker.ShowDialog(this) != true)
                {
                    TechnicalScanSummaryText.Text = "اسکن لغو شد؛ می‌توانی مسیر و اطلاعات انتشار را بدون ffprobe ذخیره کنی.";
                    return;
                }
                _ffprobeExecutable = picker.FileName;
                preview = await new MovieMediaTrackScanService().PreviewAsync(path, _ffprobeExecutable);
            }
            TechnicalScanSummaryText.Text = "نتیجه واقعی ffprobe (فقط پیش‌نمایش): " + preview.Summary;
            ScanAndSaveTracksBox.IsChecked = true;
            // Quality is offered only if the filename did not already provide a user-selected value.
            if (SelectedReleaseOption(FileReleaseQualityBox) is null)
            {
                var quality = preview.Resolution?.Split('×').LastOrDefault();
                var code = quality switch { "4320" => "4320p", "2160" => "2160p (4K)",
                    "1080" => "1080p", "720" => "720p", "576" => "576p", "480" => "480p", _ => null };
                if (code is not null) SelectReleaseOption(FileReleaseQualityBox, code);
            }
            MovieFilePathStatusText.Text = "اسکن فقط پیش‌نمایش است. در صورت تأیید، با «ذخیره تغییرات» مشخصات فنی همین فایل ثبت می‌شوند.";
        }
        catch (Exception ex)
        {
            TechnicalScanSummaryText.Text = "اسکن اختیاری ناموفق بود: " + ex.Message +
                " · مسیر و اطلاعات نسخه را همچنان می‌توانی بدون اسکن ذخیره کنی.";
        }
        finally { PreviewMediaFileButton.IsEnabled = true; }
    }

    private async void PreviewMediaInfo_Click(object sender, RoutedEventArgs e)
    {
        var path = MovieFilePathBox.Text.Trim().Trim('"');
        if (!File.Exists(path))
        {
            MediaInfoScanSummaryText.Text = "برای اسکن پیشرفته، ابتدا یک فایل موجود روی هارد انتخاب کن. مشخصات آفلاین را می‌توانی دستی ذخیره کنی.";
            return;
        }
        PreviewMediaInfoButton.IsEnabled = false;
        MediaInfoScanSummaryText.Text = "در حال دریافت گزارش MediaInfo...";
        try
        {
            // Read the saved application setting for every scan. Changes made in Settings
            // are immediately visible, even if the movie editor was opened earlier.
            var configured = (await new SettingsService().LoadAsync()).MediaInfoCliPath;
            var executable = string.IsNullOrWhiteSpace(configured) ? "mediainfo.exe" : configured.Trim().Trim('"');
            MovieMediaInfoService.TechnicalResult report;
            try { report = await new MovieMediaInfoService().PreviewAsync(path, executable); }
            catch (FileNotFoundException ex) when (string.Equals(ex.FileName, executable, StringComparison.OrdinalIgnoreCase))
            {
                MediaInfoScanSummaryText.Text = "MediaInfo CLI پیدا نشد. وارد «تنظیمات ← ابزارهای فنی» شو، " +
                    "mediainfo.exe نسخه CLI را انتخاب و تنظیمات را ذخیره کن؛ سپس دوباره اسکن کن. " +
                    "ثبت دستی فایل و اسکن ffprobe همچنان فعال است.";
                return;
            }
            // MediaInfo only fills blanks; deliberate user choices remain untouched.
            if (SelectedReleaseOption(MediaInfoVideoFormatBox) is null && !string.IsNullOrWhiteSpace(report.VideoFormat))
                SelectReleaseOption(MediaInfoVideoFormatBox, report.VideoFormat);
            if (SelectedReleaseOption(MediaInfoContainerFormatBox) is null && !string.IsNullOrWhiteSpace(report.ContainerFormat))
                SelectReleaseOption(MediaInfoContainerFormatBox, report.ContainerFormat);
            if (SelectedReleaseOption(MediaInfoHdrFormatBox) is null && !string.IsNullOrWhiteSpace(report.HdrFormat))
                SelectReleaseOption(MediaInfoHdrFormatBox, report.HdrFormat);
            if (SelectedReleaseOption(MediaInfoDolbyVisionProfileBox) is null && !string.IsNullOrWhiteSpace(report.DolbyVisionProfile))
                SelectReleaseOption(MediaInfoDolbyVisionProfileBox, report.DolbyVisionProfile);
            if (SelectedReleaseOption(MediaInfoVideoProfileBox) is null && !string.IsNullOrWhiteSpace(report.VideoProfile))
                SelectReleaseOption(MediaInfoVideoProfileBox, report.VideoProfile);
            if (SelectedReleaseOption(MediaInfoBitDepthBox) is null && !string.IsNullOrWhiteSpace(report.BitDepth))
                SelectReleaseOption(MediaInfoBitDepthBox, report.BitDepth);
            if (SelectedReleaseOption(MediaInfoChromaSubsamplingBox) is null && !string.IsNullOrWhiteSpace(report.ChromaSubsampling))
                SelectReleaseOption(MediaInfoChromaSubsamplingBox, report.ChromaSubsampling);
            if (SelectedReleaseOption(MediaInfoColorPrimariesBox) is null && !string.IsNullOrWhiteSpace(report.ColorPrimaries))
                SelectReleaseOption(MediaInfoColorPrimariesBox, report.ColorPrimaries);
            if (SelectedReleaseOption(MediaInfoColorRangeBox) is null && !string.IsNullOrWhiteSpace(report.ColorRange))
                SelectReleaseOption(MediaInfoColorRangeBox, report.ColorRange);
            if (SelectedReleaseOption(MediaInfoTransferCharacteristicsBox) is null && !string.IsNullOrWhiteSpace(report.TransferCharacteristics))
                SelectReleaseOption(MediaInfoTransferCharacteristicsBox, report.TransferCharacteristics);
            if (SelectedReleaseOption(MediaInfoFrameRateBox) is null && !string.IsNullOrWhiteSpace(report.FrameRate))
                SelectReleaseOption(MediaInfoFrameRateBox, report.FrameRate);
            if (SelectedReleaseOption(MediaInfoAudioFormatBox) is null && !string.IsNullOrWhiteSpace(report.AudioFormat))
                SelectReleaseOption(MediaInfoAudioFormatBox, report.AudioFormat);
            if (SelectedReleaseOption(MediaInfoAudioProfileBox) is null && !string.IsNullOrWhiteSpace(report.AudioProfile))
                SelectReleaseOption(MediaInfoAudioProfileBox, report.AudioProfile);
            if (SelectedReleaseOption(MediaInfoAudioChannelsBox) is null && !string.IsNullOrWhiteSpace(report.AudioChannels))
                SelectReleaseOption(MediaInfoAudioChannelsBox, report.AudioChannels);
            if (SelectedReleaseOption(MediaInfoAudioSampleRateBox) is null && !string.IsNullOrWhiteSpace(report.AudioSampleRate))
                SelectReleaseOption(MediaInfoAudioSampleRateBox, report.AudioSampleRate);
            if (SelectedReleaseOption(MediaInfoSubtitleFormatBox) is null && !string.IsNullOrWhiteSpace(report.SubtitleFormat))
                SelectReleaseOption(MediaInfoSubtitleFormatBox, report.SubtitleFormat);
            if (SelectedReleaseOption(MediaInfoSubtitleLanguageBox) is null && !string.IsNullOrWhiteSpace(report.SubtitleLanguage))
                SelectReleaseOption(MediaInfoSubtitleLanguageBox, report.SubtitleLanguage);
            if (string.IsNullOrWhiteSpace(MediaInfoVideoBitrateBox.Text)) MediaInfoVideoBitrateBox.Text = report.VideoBitrate ?? "";
            if (string.IsNullOrWhiteSpace(MediaInfoOverallBitrateBox.Text)) MediaInfoOverallBitrateBox.Text = report.OverallBitrate ?? "";
            if (string.IsNullOrWhiteSpace(MediaInfoAudioBitrateBox.Text)) MediaInfoAudioBitrateBox.Text = report.AudioBitrate ?? "";
            if (string.IsNullOrWhiteSpace(MediaInfoChapterCountBox.Text)) MediaInfoChapterCountBox.Text = report.ChapterCount ?? "";
            if (string.IsNullOrWhiteSpace(MediaInfoMaxCllBox.Text)) MediaInfoMaxCllBox.Text = report.MaxCll ?? "";
            if (string.IsNullOrWhiteSpace(MediaInfoMaxFallBox.Text)) MediaInfoMaxFallBox.Text = report.MaxFall ?? "";
            if (string.IsNullOrWhiteSpace(MediaInfoEncoderLibraryBox.Text)) MediaInfoEncoderLibraryBox.Text = report.EncoderLibrary ?? "";
            MediaInfoReportJsonBox.Text = report.Json;
            _currentMediaInfoScannedUtc = DateTime.UtcNow;
            MediaInfoScanSummaryText.Text = "نتیجه اسکن: " + report.Summary +
                " — فیلدهای از قبل انتخاب‌شده دست‌نخورده ماندند. برای ذخیره نهایی دکمه «ذخیره تغییرات» را بزن.";
            MovieFilePathStatusText.Text = "گزارش MediaInfo آماده ثبت است؛ با ذخیره تغییرات برای همین فایل ثبت می‌شود.";
        }
        catch (Exception ex)
        {
            MediaInfoScanSummaryText.Text = "اسکن اختیاری MediaInfo انجام نشد: " + ex.Message +
                ". ثبت دستی مشخصات و ffprobe بدون MediaInfo هم قابل استفاده‌اند.";
        }
        finally { PreviewMediaInfoButton.IsEnabled = true; }
    }

    private void BrowseMovieFile_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "فایل ویدئویی این فیلم را انتخاب کنید",
            Filter = "فایل‌های ویدئو|*.mkv;*.mp4;*.avi;*.m4v;*.mov;*.wmv;*.webm;*.ts;*.m2ts;*.mpg;*.mpeg|همه فایل‌ها|*.*",
            Multiselect = false,
            CheckFileExists = true
        };
        if (picker.ShowDialog(this) == true)
        {
            MovieFilePathBox.Text = picker.FileName;
            _baselinePaths.Add(System.IO.Path.GetFullPath(picker.FileName));
            SuggestArchiveFolder(onlyWhenEmpty: true);
            SuggestReleaseFromName(onlyMissing: true, askBeforeReplace: false);
            TechnicalScanSummaryText.Text = "فایل انتخاب شد. برای استخراج مشخصات واقعی و ترک‌ها، «بررسی فنی با ffprobe» را بزن.";
            MovieFilePathStatusText.Text = "پیشنهادهای نام فایل را بررسی کن؛ پس از تأیید «ثبت مسیر در فهرست» و «ذخیره تغییرات» را بزن.";
        }
    }

    private void NewMovieFilePath_Click(object sender, RoutedEventArgs e)
    {
        MovieFilesEditorGrid.SelectedItem = null;
        MovieFilePathBox.Clear();
        _suspendArchiveSelection = true;
        MovieArchiveStorageBox.SelectedIndex = -1;
        MovieArchiveContainerBox.SelectedIndex = -1;
        _suspendArchiveSelection = false;
        MovieArchiveFolderBox.Clear();
        MovieArchiveNumberBox.Clear();
        MovieArchiveSlotBox.Clear();
        MovieArchiveStatusText.Text = "برای این نسخه هارد، پوشه و شماره مستقلی انتخاب کن.";
        FileReleaseGroupBox.SelectedIndex = -1;
        FileReleaseSourceBox.SelectedIndex = -1;
        FileReleaseEditionBox.SelectedIndex = -1;
        FileReleaseQualityBox.SelectedIndex = -1;
        FileReleaseNotesBox.Clear();
        MediaInfoVideoFormatBox.SelectedIndex = -1;
        MediaInfoContainerFormatBox.SelectedIndex = -1;
        MediaInfoHdrFormatBox.SelectedIndex = -1;
        MediaInfoDolbyVisionProfileBox.SelectedIndex = -1;
        MediaInfoVideoProfileBox.SelectedIndex = -1;
        MediaInfoBitDepthBox.SelectedIndex = -1;
        MediaInfoChromaSubsamplingBox.SelectedIndex = -1;
        MediaInfoColorPrimariesBox.SelectedIndex = -1;
        MediaInfoColorRangeBox.SelectedIndex = -1;
        MediaInfoTransferCharacteristicsBox.SelectedIndex = -1;
        MediaInfoFrameRateBox.SelectedIndex = -1;
        MediaInfoAudioFormatBox.SelectedIndex = -1;
        MediaInfoAudioProfileBox.SelectedIndex = -1;
        MediaInfoAudioChannelsBox.SelectedIndex = -1;
        MediaInfoAudioSampleRateBox.SelectedIndex = -1;
        MediaInfoSubtitleFormatBox.SelectedIndex = -1;
        MediaInfoSubtitleLanguageBox.SelectedIndex = -1;
        MediaInfoVideoBitrateBox.Clear();
        MediaInfoOverallBitrateBox.Clear();
        MediaInfoAudioBitrateBox.Clear();
        MediaInfoChapterCountBox.Clear();
        MediaInfoMaxCllBox.Clear();
        MediaInfoMaxFallBox.Clear();
        MediaInfoEncoderLibraryBox.Clear();
        MediaInfoReportJsonBox.Clear();
        _currentMediaInfoScannedUtc = null;
        MediaInfoScanSummaryText.Text = "هنوز فایل با MediaInfo اسکن نشده است.";
        TechnicalScanSummaryText.Text = "هنوز اطلاعات فنی این فایل بررسی نشده است.";
        ScanAndSaveTracksBox.IsChecked = false;
        MovieFilePathBox.Focus();
        MovieFilePathStatusText.Text = "مسیر فایل جدید را انتخاب کن؛ اطلاعات فایل‌های قبلی محفوظ می‌ماند.";
    }

    private void ApplyMovieFilePath_Click(object sender, RoutedEventArgs e) => TryApplyMovieFilePath();

    private bool TryApplyMovieFilePath()
    {
        var raw = MovieFilePathBox.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(raw) || !System.IO.Path.IsPathFullyQualified(raw))
        {
            ShowValidation("مسیر کامل فایل را وارد کن؛ مانند F:\\Movies\\Film.mkv یا مسیر شبکه.");
            return false;
        }
        string path;
        try { path = System.IO.Path.GetFullPath(raw); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            ShowValidation("مسیر واردشده معتبر نیست: " + ex.Message);
            return false;
        }
        var target = MovieFilesEditorGrid.SelectedItem as MovieFilePathEntry;
        if (_movieFilePaths.Any(x => !ReferenceEquals(x, target) &&
            string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            ShowValidation("این فایل از قبل در فهرست این فیلم ثبت شده است.");
            return false;
        }
        if (!File.Exists(path) &&
            (target is null || !string.Equals(target.Path, path, StringComparison.OrdinalIgnoreCase)) &&
            MessageBox.Show(this,
            "فایل در حال حاضر پیدا نشد (ممکن است هارد متصل نباشد). مسیر را با همین وضعیت ثبت می‌کنی؟",
            "تأیید مسیر آفلاین", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return false;
        if (target is null)
        {
            target = new MovieFilePathEntry();
            _movieFilePaths.Add(target);
        }
        var group = SelectedReleaseOption(FileReleaseGroupBox);
        var source = SelectedReleaseOption(FileReleaseSourceBox);
        var edition = SelectedReleaseOption(FileReleaseEditionBox);
        var quality = SelectedReleaseOption(FileReleaseQualityBox);
        var notes = EmptyToNull(FileReleaseNotesBox.Text);
        var mediaVideoFormat = SelectedReleaseOption(MediaInfoVideoFormatBox);
        var mediaContainerFormat = SelectedReleaseOption(MediaInfoContainerFormatBox);
        var mediaHdrFormat = SelectedReleaseOption(MediaInfoHdrFormatBox);
        var mediaDolbyVisionProfile = SelectedReleaseOption(MediaInfoDolbyVisionProfileBox);
        var mediaVideoProfile = SelectedReleaseOption(MediaInfoVideoProfileBox);
        var mediaBitDepth = SelectedReleaseOption(MediaInfoBitDepthBox);
        var mediaChromaSubsampling = SelectedReleaseOption(MediaInfoChromaSubsamplingBox);
        var mediaColorPrimaries = SelectedReleaseOption(MediaInfoColorPrimariesBox);
        var mediaColorRange = SelectedReleaseOption(MediaInfoColorRangeBox);
        var mediaTransferCharacteristics = SelectedReleaseOption(MediaInfoTransferCharacteristicsBox);
        var mediaFrameRate = SelectedReleaseOption(MediaInfoFrameRateBox);
        var mediaAudioFormat = SelectedReleaseOption(MediaInfoAudioFormatBox);
        var mediaAudioProfile = SelectedReleaseOption(MediaInfoAudioProfileBox);
        var mediaAudioChannels = SelectedReleaseOption(MediaInfoAudioChannelsBox);
        var mediaAudioSampleRate = SelectedReleaseOption(MediaInfoAudioSampleRateBox);
        var mediaSubtitleFormat = SelectedReleaseOption(MediaInfoSubtitleFormatBox);
        var mediaSubtitleLanguage = SelectedReleaseOption(MediaInfoSubtitleLanguageBox);
        var mediaVideoBitrate = EmptyToNull(MediaInfoVideoBitrateBox.Text);
        var mediaOverallBitrate = EmptyToNull(MediaInfoOverallBitrateBox.Text);
        var mediaAudioBitrate = EmptyToNull(MediaInfoAudioBitrateBox.Text);
        var mediaChapterCount = EmptyToNull(MediaInfoChapterCountBox.Text);
        var mediaMaxCll = EmptyToNull(MediaInfoMaxCllBox.Text);
        var mediaMaxFall = EmptyToNull(MediaInfoMaxFallBox.Text);
        var mediaEncoderLibrary = EmptyToNull(MediaInfoEncoderLibraryBox.Text);
        var mediaMediaInfoReportJson = EmptyToNull(MediaInfoReportJsonBox.Text);
        var archiveStorageId = MovieArchiveStorageBox.SelectedValue is int sid ? sid : (int?)null;
        var archiveContainerId = MovieArchiveContainerBox.SelectedValue is int cid ? cid : (int?)null;
        var archiveFolder = EmptyToNull(MovieArchiveFolderBox.Text);
        var archiveSlot = EmptyToNull(MovieArchiveSlotBox.Text);
        var archiveNumber = EmptyToNull(MovieArchiveNumberBox.Text);
        if (!archiveStorageId.HasValue && (archiveContainerId.HasValue || archiveNumber is not null || archiveSlot is not null))
        {
            ShowValidation("برای ثبت شماره یا جایگاه، اول هارد آرشیو را انتخاب کن.");
            return false;
        }
        if (archiveStorageId.HasValue && archiveFolder is null)
            SuggestArchiveFolder(onlyWhenEmpty: true);
        archiveFolder = EmptyToNull(MovieArchiveFolderBox.Text);
        var archiveChanged = target.ArchiveEdited || target.ArchiveStorageId != archiveStorageId ||
            target.ArchiveContainerId != archiveContainerId || target.ArchiveFolderPath != archiveFolder ||
            target.ArchiveSlotLabel != archiveSlot || target.ArchiveInventoryNumber != archiveNumber;
        // An empty archive form for an unassigned file must not create an archive row.
        if (!archiveStorageId.HasValue && target.ArchiveStorageId is null && !target.ArchiveEdited)
            archiveChanged = false;
        var changed = target.Id == 0 ||
            !string.Equals(target.Path, path, StringComparison.OrdinalIgnoreCase) ||
            target.ReleaseGroupName != group || target.ReleaseSource != source ||
            target.ReleaseEdition != edition || target.ReleaseQuality != quality || target.ReleaseNotes != notes ||
            target.VideoFormat != mediaVideoFormat ||
            target.ContainerFormat != mediaContainerFormat ||
            target.HdrFormat != mediaHdrFormat ||
            target.DolbyVisionProfile != mediaDolbyVisionProfile ||
            target.VideoProfile != mediaVideoProfile ||
            target.BitDepth != mediaBitDepth ||
            target.ChromaSubsampling != mediaChromaSubsampling ||
            target.ColorPrimaries != mediaColorPrimaries ||
            target.ColorRange != mediaColorRange ||
            target.TransferCharacteristics != mediaTransferCharacteristics ||
            target.FrameRate != mediaFrameRate ||
            target.AudioFormat != mediaAudioFormat ||
            target.AudioProfile != mediaAudioProfile ||
            target.AudioChannels != mediaAudioChannels ||
            target.AudioSampleRate != mediaAudioSampleRate ||
            target.SubtitleFormat != mediaSubtitleFormat ||
            target.SubtitleLanguage != mediaSubtitleLanguage ||
            target.VideoBitrate != mediaVideoBitrate ||
            target.OverallBitrate != mediaOverallBitrate ||
            target.AudioBitrate != mediaAudioBitrate ||
            target.ChapterCount != mediaChapterCount ||
            target.MaxCll != mediaMaxCll ||
            target.MaxFall != mediaMaxFall ||
            target.EncoderLibrary != mediaEncoderLibrary ||
            target.MediaInfoReportJson != mediaMediaInfoReportJson || target.MediaInfoScannedUtc != _currentMediaInfoScannedUtc ||
            archiveChanged;
        if (target.Id == 0 || !string.Equals(target.Path, path, StringComparison.OrdinalIgnoreCase))
            _baselinePaths.Add(path);
        target.Path = path;
        target.ReleaseGroupName = group;
        target.ReleaseSource = source;
        target.ReleaseEdition = edition;
        target.ReleaseQuality = quality;
        target.ReleaseNotes = notes;
        target.VideoFormat = mediaVideoFormat;
        target.ContainerFormat = mediaContainerFormat;
        target.HdrFormat = mediaHdrFormat;
        target.DolbyVisionProfile = mediaDolbyVisionProfile;
        target.VideoProfile = mediaVideoProfile;
        target.BitDepth = mediaBitDepth;
        target.ChromaSubsampling = mediaChromaSubsampling;
        target.ColorPrimaries = mediaColorPrimaries;
        target.ColorRange = mediaColorRange;
        target.TransferCharacteristics = mediaTransferCharacteristics;
        target.FrameRate = mediaFrameRate;
        target.AudioFormat = mediaAudioFormat;
        target.AudioProfile = mediaAudioProfile;
        target.AudioChannels = mediaAudioChannels;
        target.AudioSampleRate = mediaAudioSampleRate;
        target.SubtitleFormat = mediaSubtitleFormat;
        target.SubtitleLanguage = mediaSubtitleLanguage;
        target.VideoBitrate = mediaVideoBitrate;
        target.OverallBitrate = mediaOverallBitrate;
        target.AudioBitrate = mediaAudioBitrate;
        target.ChapterCount = mediaChapterCount;
        target.MaxCll = mediaMaxCll;
        target.MaxFall = mediaMaxFall;
        target.EncoderLibrary = mediaEncoderLibrary;
        target.MediaInfoReportJson = mediaMediaInfoReportJson;
        target.MediaInfoScannedUtc = _currentMediaInfoScannedUtc;
        if (archiveChanged)
        {
            target.ArchiveEdited = true;
            target.ArchiveStorageId = archiveStorageId;
            target.ArchiveContainerId = archiveContainerId;
            target.ArchiveFolderPath = archiveFolder;
            target.ArchiveSlotLabel = archiveSlot;
            target.ArchiveInventoryNumber = archiveNumber;
            target.ArchiveStorageLabel = _archiveStorages.FirstOrDefault(x => x.Id == archiveStorageId)?.Label;
        }
        if (!changed)
        {
            MovieFilePathStatusText.Text = "مسیر و مشخصات این فایل تغییری نکرده‌اند.";
            return true;
        }
        MovieFilePathsWereEdited = true;
        RefreshMovieFilePaths(target);
        MovieFilePathStatusText.Text = "مسیر در فهرست آماده شد. برای ثبت دائمی در دیتابیس، «ذخیره تغییرات» پایین پنجره را بزن.";
        return true;
    }

    private void OpenMovieFileFolder_Click(object sender, RoutedEventArgs e)
    {
        var path = MovieFilePathBox.Text.Trim().Trim('"');
        try
        {
            if (!System.IO.Path.IsPathFullyQualified(path))
            {
                ShowValidation("ابتدا مسیر فایل را انتخاب کن.");
                return;
            }
            var directory = System.IO.Path.GetDirectoryName(path);
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                ShowValidation("پوشه روی این دستگاه در دسترس نیست؛ اتصال هارد را بررسی کن.");
                return;
            }
            Process.Start(new ProcessStartInfo { FileName = directory, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowValidation("بازکردن پوشه موفق نبود: " + ex.Message);
        }
    }

    private async Task ApplyDesignPresentationAsync()
    {
        try
        {
            var settings = await new SettingsService().LoadAsync();
            var style = settings.DesignStyle ?? "CinemaPremium";
            var compact = style is "ProfessionalStudio" or "MonochromePro";
            var root = Content as FrameworkElement;
            if (root is not null) root.Margin = compact ? new Thickness(14) : style == "AppleMinimal" ? new Thickness(26) : new Thickness(20);
            foreach (var control in new TextBox[]
            {
                OriginalTitleBox, PersianTitleBox, YearBox, RuntimeBox, ImdbBox, TmdbBox,
                OriginalLanguageBox, CountryCodesBox, GenresBox, AgeRatingBox, SpokenLanguagesBox,
                OverviewOriginalBox, OverviewLocalizedBox, PosterPathBox, PersianPosterPathBox, BackdropPathBox,
                ImdbRatingBox, TmdbRatingBox, RtCriticBox, RtAudienceBox, RatingBox,
                NotesBox, BudgetBox, BudgetCurrencyBox, RevenueBox, RevenueCurrencyBox
            })
                control.FontSize = compact ? 11 : 13;
        }
        catch { }
    }

    private async void RefreshImdbOnly_Click(object sender, RoutedEventArgs e)
    {
        if (!_movieId.HasValue)
        {
            ShowValidation("ابتدا فیلم را ذخیره کنید؛ سپس می‌توانید اطلاعات IMDb را دریافت کنید.");
            return;
        }
        var imdbId = EmptyToNull(ImdbBox.Text);
        if (imdbId is null || !Regex.IsMatch(imdbId, @"^tt\d{5,12}$", RegexOptions.IgnoreCase))
        {
            ShowValidation("برای دریافت مستقیم از IMDb، ابتدا یک IMDb ID معتبر مانند tt0133093 وارد کنید.");
            return;
        }
        var answer = MovieManager.Localization.LocalizedMessageBox.Show(
            "اطلاعات موجود در فرم با مقادیر غیرخالی IMDb جایگزین می‌شوند، اما هنوز در دیتابیس ذخیره نخواهند شد. پس از بررسی، «ذخیره تغییرات» را بزنید. ادامه می‌دهید؟",
            "دریافت مستقیم IMDb", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        RefreshImdbButton.IsEnabled = false;
        MetadataStatusText.Text = "در حال دریافت اطلاعات مستقیم از IMDb با Chromium…";
        try
        {
            var metadata = await new ImdbPageScraper().GetByImdbIdAsync(imdbId, CancellationToken.None);
            if (metadata is null) throw new InvalidOperationException("IMDb هیچ اطلاعات ساختاریافته‌ای برای این شناسه برنگرداند.");

            SetIfPresent(OriginalTitleBox, metadata.OriginalTitle ?? metadata.Title);
            SetIfPresent(OverviewOriginalBox, metadata.Overview);
            SetIfPresent(OriginalLanguageBox, metadata.OriginalLanguage);
            if (!string.IsNullOrWhiteSpace(metadata.Genres))
                GenresBox.Text = string.Join(MovieMetadataLabels.IsPersian ? "، " : ", ",
                    SplitList(metadata.Genres).Select(MovieMetadataLabels.Genre));
            SetIfPresent(AgeRatingBox, metadata.AgeRating);
            // The original poster is locked in the editor; IMDb refresh must not replace it.
            SetIfPresent(BackdropPathBox, metadata.BackdropPath);
            if (metadata.ReleaseDate is { Length: >= 4 } releaseDate && int.TryParse(releaseDate[..4], out var year) && year is >= 1888 and <= 2200)
                YearBox.Text = year.ToString(CultureInfo.InvariantCulture);
            if (metadata.RuntimeMinutes is > 0) RuntimeBox.Text = metadata.RuntimeMinutes.Value.ToString(CultureInfo.InvariantCulture);
            if (metadata.Rating.HasValue) ImdbRatingBox.Text = FormatNumber(metadata.Rating);
            if (!string.IsNullOrWhiteSpace(metadata.ImdbId)) ImdbBox.Text = metadata.ImdbId;
            var budgetFound = ApplyImdbFinancial(metadata, "budgetWithCurrency", BudgetBox, BudgetCurrencyBox);
            var revenueFound = ApplyImdbFinancial(metadata, "revenueWithCurrency", RevenueBox, RevenueCurrencyBox);
            MetadataStatusText.Text = "اطلاعات IMDb در فرم بارگذاری شد؛ برای ذخیره «ذخیره تغییرات» را بزنید. " +
                (budgetFound ? "بودجه از IMDb دریافت شد. " : "IMDb مبلغ بودجه معتبری ارائه نکرد؛ بودجه قبلی حفظ شد. ") +
                (revenueFound ? "فروش جهانی از IMDb دریافت شد." : "IMDb فروش جهانی معتبری ارائه نکرد؛ فروش قبلی حفظ شد.");
        }
        catch (Exception ex)
        {
            MetadataStatusText.Text = "دریافت IMDb ناموفق بود.";
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "IMDb metadata", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { RefreshImdbButton.IsEnabled = true; }
    }

    // IMDb budget/revenue are stored as one atomic amount + ISO currency pair.
    // Never change either box unless the complete value is valid.
    private static bool ApplyImdbFinancial(MovieMetadata metadata, string key, TextBox amountBox, TextBox currencyBox)
    {
        if (!metadata.RawFields.TryGetValue(key, out var text) || string.IsNullOrWhiteSpace(text)) return false;
        var match = Regex.Match(text.Trim(), @"^(?<amount>[0-9]+(?:\.[0-9]+)?)\s+(?<currency>[A-Z]{3})$", RegexOptions.CultureInvariant);
        if (!match.Success || !decimal.TryParse(match.Groups["amount"].Value,
            NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value <= 0) return false;
        amountBox.Text = string.Format(CultureInfo.InvariantCulture, "{0:0.############################}", value);
        currencyBox.Text = match.Groups["currency"].Value;
        return true;
    }

    private async Task LoadPersianPosterAsync()
    {
        if (!_movieId.HasValue) return;
        _originalPersianPoster = await PersianPosterEditorService.GetCurrentAsync(_movieId.Value);
        PersianPosterPathBox.Text = _originalPersianPoster ?? "";
        PersianPosterSourceBox.Text = await PersianPosterEditorService.GetSourceUrlAsync(_movieId.Value) ?? "";
        RefreshArtworkPreviews();
    }

    private void ChoosePersianPoster_Click(object sender, RoutedEventArgs e)
    {
        var path = BrowseImageFile();
        if (path is null) return;
        PersianPosterPathBox.Text = path;
        RefreshArtworkPreviews();
    }

    private void ChooseBackdrop_Click(object sender, RoutedEventArgs e)
    {
        var path = BrowseImageFile();
        if (path is null) return;
        BackdropPathBox.Text = path;
        RefreshArtworkPreviews();
    }

    private static string? BrowseImageFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "انتخاب تصویر",
            Filter = "Image files|*.jpg;*.jpeg;*.png;*.webp;*.bmp|All files|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private async Task LoadProductionMetadataAsync()
    {
        if (!_movieId.HasValue) return;
        _originalSpokenLanguages = await MovieSpokenLanguagesEditorService.GetAsync(_movieId.Value);
        SpokenLanguagesBox.Text = _originalSpokenLanguages;
        await using var db = DatabaseBootstrapper.CreateContext();
        var companies = await db.MovieProductionCompanies.AsNoTracking()
            .Where(x => x.MovieId == _movieId.Value)
            .OrderBy(x => x.SortOrder)
            .Select(x => x.ProductionCompany!.NamePersian ?? x.ProductionCompany!.NameEnglish)
            .ToListAsync();
        CompaniesSummary.Text = companies.Count == 0 ? "شرکتی در این فیلم ثبت نشده است." :
            string.Join("  •  ", companies);
        RefreshCountrySummary();
    }

    private void PickGenres_Click(object sender, RoutedEventArgs e)
    {
        var chosen = MovieMetadataChoicePicker.PickGenres(this, SplitList(GenresBox.Text));
        GenresBox.Text = string.Join(MovieMetadataLabels.IsPersian ? "، " : ", ", chosen.Select(MovieMetadataLabels.Genre));
    }

    private void PickCountries_Click(object sender, RoutedEventArgs e)
    {
        var chosen = MovieMetadataChoicePicker.PickCountries(this, SplitList(CountryCodesBox.Text));
        CountryCodesBox.Text = string.Join(", ", chosen);
        RefreshCountrySummary();
    }

    private void PickOriginalLanguage_Click(object sender, RoutedEventArgs e)
    {
        var chosen = MovieMetadataChoicePicker.PickLanguages(this, SplitList(OriginalLanguageBox.Text), true);
        OriginalLanguageBox.Text = chosen.FirstOrDefault() ?? "";
    }

    private void PickSpokenLanguages_Click(object sender, RoutedEventArgs e)
    {
        var chosen = MovieMetadataChoicePicker.PickLanguages(this, SplitList(SpokenLanguagesBox.Text));
        SpokenLanguagesBox.Text = string.Join(", ", chosen);
    }

    private void PickAgeRating_Click(object sender, RoutedEventArgs e)
    {
        AgeRatingBox.Text = MovieMetadataChoicePicker.PickAgeRating(this, AgeRatingBox.Text).FirstOrDefault() ?? "";
    }

    private void RefreshLanguageSummary()
    {
        if (OriginalLanguageNamesSummary is null || SpokenLanguageNamesSummary is null) return;
        OriginalLanguageNamesSummary.Text = MovieMetadataLabels.LanguageName(OriginalLanguageBox.Text);
        SpokenLanguageNamesSummary.Text = string.Join(MovieMetadataLabels.IsPersian ? "، " : ", ",
            SplitList(SpokenLanguagesBox.Text).Select(MovieMetadataLabels.LanguageName));
    }

    private void RefreshCountrySummary()
    {
        if (CountryNamesSummary is null || CountryCodesBox is null) return;
        var countries = SplitList(CountryCodesBox.Text)
            .Select(x => x.ToUpperInvariant())
            .Where(x => Regex.IsMatch(x, "^[A-Z]{2}$"))
            .Select(code =>
            {
                try { return code + " — " + MovieMetadataLabels.Country(code); }
                catch { return code; }
            });
        CountryNamesSummary.Text = string.Join("  •  ", countries);
    }

    private void ArtworkImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Image image) return;
        image.Source = null;
        TextBlock? fallback = null;
        if (image == OriginalPosterPreview) fallback = OriginalPosterEmptyText;
        else if (image == PersianPosterPreview) fallback = PersianPosterEmptyText;
        else if (image == BackdropPreview) fallback = BackdropEmptyText;
        if (fallback is not null)
        {
            fallback.Text = "بارگذاری تصویر ناموفق بود";
            fallback.Visibility = Visibility.Visible;
        }
    }

    private void PosterPath_LostFocus(object sender, RoutedEventArgs e) => RefreshArtworkPreviews();
    private void PreviewPosters_Click(object sender, RoutedEventArgs e) => RefreshArtworkPreviews();
    private void RetryOriginalPoster_Click(object sender, RoutedEventArgs e) => RefreshArtworkPreviews();

    private void RefreshArtworkPreviews() => _ = RefreshArtworkPreviewsAsync();

    private async Task RefreshArtworkPreviewsAsync()
    {
        if (OriginalPosterPreview is null || PersianPosterPreview is null || BackdropPreview is null) return;
        var requestVersion = ++_artworkRequestVersion;
        ResetImage(OriginalPosterPreview, OriginalPosterEmptyText);
        ResetImage(PersianPosterPreview, PersianPosterEmptyText);
        ResetImage(BackdropPreview, BackdropEmptyText);
        OriginalPosterInfoText.Text = "در حال بررسی پوستر اصلی و فایل‌های آرشیو…";
        ArtworkPreviewStatusText.Text = "پوستر اصلی محفوظ می‌ماند؛ فقط پیش‌نمایش‌ها بارگیری می‌شوند.";
        var original = _originalPrimaryPoster;
        var loadedOriginal = await TryDisplayImageAsync(OriginalPosterPreview, OriginalPosterEmptyText,
            original, requestVersion);
        if (requestVersion != _artworkRequestVersion) return;
        if (!loadedOriginal && _movieId.HasValue)
        {
            try
            {
                await using var db = DatabaseBootstrapper.CreateContext();
                var alternatives = await db.PosterAssets.AsNoTracking()
                    .Where(x => x.CatalogType == "Movie" && x.CatalogItemId == _movieId.Value &&
                                x.AssetType == "Poster" && (x.LanguageCode == null || x.LanguageCode != "fa"))
                    .OrderByDescending(x => x.DownloadedUtc)
                    .Take(5)
                    .Select(x => new { x.LocalPath, x.SourceUrl })
                    .ToListAsync();
                foreach (var option in alternatives)
                {
                    if (await TryDisplayImageAsync(OriginalPosterPreview, OriginalPosterEmptyText,
                            option.LocalPath, requestVersion) ||
                        await TryDisplayImageAsync(OriginalPosterPreview, OriginalPosterEmptyText,
                            option.SourceUrl, requestVersion))
                    {
                        loadedOriginal = true;
                        OriginalPosterInfoText.Text =
                            "آدرس پوستر اصلی در دسترس نبود؛ یک تصویر غیرفارسی موجود در آرشیو فقط برای پیش‌نمایش نمایش داده شده است. پوستر اصلی تغییر نکرد.";
                        break;
                    }
                    if (requestVersion != _artworkRequestVersion) return;
                }
            }
            catch (Exception ex)
            {
                if (requestVersion == _artworkRequestVersion)
                    OriginalPosterInfoText.Text = "خواندن آرشیو پوسترها ناموفق بود: " + ex.Message;
            }
        }
        if (requestVersion != _artworkRequestVersion) return;
        if (!loadedOriginal)
            OriginalPosterInfoText.Text = string.IsNullOrWhiteSpace(original)
                ? "آدرس پوستر اصلی برای این فیلم ثبت نشده است. دریافت مجدد فراداده می‌تواند تصویر اصلی را بازیابی کند."
                : "پوستر اصلی با آدرس ثبت‌شده قابل نمایش نیست و تصویر جایگزین هم پیدا نشد؛ آدرس اصلی همچنان محفوظ است.";
        else if (OriginalPosterInfoText.Text.StartsWith("در حال", StringComparison.Ordinal))
            OriginalPosterInfoText.Text = "پوستر اصلی از مسیر ذخیره‌شده خوانده شد؛ تغییر داده نشده است.";

        await TryDisplayImageAsync(PersianPosterPreview, PersianPosterEmptyText, PersianPosterPathBox.Text, requestVersion);
        await TryDisplayImageAsync(BackdropPreview, BackdropEmptyText, BackdropPathBox.Text, requestVersion);
        if (requestVersion == _artworkRequestVersion)
            ArtworkPreviewStatusText.Text = "پوستر اصلی فقط نمایشی است. پوستر دلخواه جداگانه ثبت می‌شود؛ برای ثبت تغییرات روی «ذخیره تغییرات» کلیک کنید.";
    }

    private static void ResetImage(System.Windows.Controls.Image image, TextBlock fallback)
    {
        image.Source = null;
        fallback.Text = "تصویر موجود نیست";
        fallback.ToolTip = null;
        fallback.Visibility = Visibility.Visible;
    }

    private async Task<bool> TryDisplayImageAsync(System.Windows.Controls.Image image, TextBlock fallback,
        string? source, int requestVersion)
    {
        if (string.IsNullOrWhiteSpace(source)) return false;
        try
        {
            var bitmap = await MovieArtworkPreviewService.LoadAsync(source);
            if (requestVersion != _artworkRequestVersion) return false;
            image.Source = bitmap;
            fallback.Visibility = Visibility.Collapsed;
            return true;
        }
        catch (Exception ex)
        {
            // Preview failures must not prevent the metadata editor from saving other fields.
            if (requestVersion == _artworkRequestVersion)
            {
                fallback.Text = "تصویر قابل بارگیری نیست";
                fallback.ToolTip = ex.Message;
            }
            return false;
        }
    }

    private static void SetIfPresent(TextBox box, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) box.Text = value.Trim();
    }

    private async void RefreshMetadata_Click(object sender, RoutedEventArgs e)
    {
        if (!_movieId.HasValue)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(
                "ابتدا فیلم را ذخیره کنید؛ سپس می‌توانید اطلاعات آن را از TMDB و IMDb دریافت و به‌روزرسانی کنید.",
                "دریافت فراداده", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var continueRefresh = MovieManager.Localization.LocalizedMessageBox.Show(
            "دریافت مجدد پس از تأیید نهایی در پنجرهٔ پیش‌نمایش، اطلاعات انتخاب‌شده را در دیتابیس ذخیره می‌کند. تغییراتی که در این فرم وارد کرده‌اید اما هنوز ذخیره نکرده‌اید، پس از دریافت مجدد با اطلاعات ذخیره‌شده جایگزین می‌شوند. بهتر است ابتدا دریافت را انجام دهید و سپس ویرایش دستی کنید. ادامه می‌دهید؟",
            "دریافت مجدد فراداده", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (continueRefresh != MessageBoxResult.Yes) return;

        RefreshMetadataButton.IsEnabled = false;
        MetadataStatusText.Text = "در حال اتصال به TMDB و IMDb…";
        try
        {
            var settings = await new SettingsService().LoadAsync();
            var apiKey = !string.IsNullOrWhiteSpace(settings.TmdbApiKey)
                ? settings.TmdbApiKey.Trim()
                : Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY")?.Trim();
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("کلید TMDB تنظیم نشده است. از مسیر Settings > Providers کلید API را وارد کنید.");

            var requestedImdbId = EmptyToNull(ImdbBox.Text);
            if (requestedImdbId is not null && !Regex.IsMatch(requestedImdbId, @"^tt\d{5,12}$", RegexOptions.IgnoreCase))
                throw new InvalidOperationException("IMDb ID باید مانند tt0133093 باشد یا خالی بماند.");

            var tmdbFa = new TmdbMovieProvider(MetadataHttp, new TmdbOptions { ApiKey = apiKey, Language = "fa-IR" });
            var tmdbEn = new TmdbMovieProvider(MetadataHttp, new TmdbOptions { ApiKey = apiKey, Language = "en-US" });
            var service = new MetadataSyncService(tmdbFa, tmdbEn, new ImdbPageScraper(),
                new RottenTomatoesPageScraper(MetadataHttp), MetadataHttp);

            MovieSearchCandidate? candidate = null;
            var currentTmdbIdText = NormalizeDigits(TmdbBox.Text).Trim();
            if (currentTmdbIdText.Length > 0)
            {
                if (!int.TryParse(currentTmdbIdText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var currentTmdbId) || currentTmdbId <= 0)
                    throw new InvalidOperationException("TMDB ID باید یک عدد صحیح مثبت باشد.");
                candidate = new MovieSearchCandidate
                {
                    Provider = "TMDB", ProviderId = currentTmdbId.ToString(CultureInfo.InvariantCulture),
                    TmdbId = currentTmdbId, Title = OriginalTitleBox.Text.Trim(),
                    OriginalTitle = OriginalTitleBox.Text.Trim(),
                    ReleaseDate = string.IsNullOrWhiteSpace(YearBox.Text) ? null : NormalizeDigits(YearBox.Text).Trim() + "-01-01"
                };
            }
            else
            {
                var title = !string.IsNullOrWhiteSpace(OriginalTitleBox.Text) ? OriginalTitleBox.Text.Trim() : PersianTitleBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(title)) throw new InvalidOperationException("برای جست‌وجوی TMDB ابتدا عنوان فیلم را وارد کنید.");
                int? year = null;
                if (int.TryParse(NormalizeDigits(YearBox.Text), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedYear)) year = parsedYear;
                MetadataStatusText.Text = "در حال جست‌وجوی فیلم در TMDB…";
                var results = await service.SearchTmdbAsync(title, year);
                candidate = ChooseTmdbCandidate(results);
                if (candidate is null)
                {
                    MetadataStatusText.Text = "جست‌وجوی TMDB لغو شد؛ تغییری ذخیره نشد.";
                    return;
                }
            }

            MetadataStatusText.Text = "در حال دریافت جزئیات TMDB و بررسی اطلاعات IMDb؛ هنوز چیزی ذخیره نشده است…";
            var preview = await service.BuildImportPreviewAsync(candidate, requestedImdbId, null,
                ct: CancellationToken.None, settings: settings);
            if (preview.TmdbId is not > 0)
                throw new InvalidOperationException("پاسخ TMDB شناسهٔ معتبر فیلم ندارد.");

            try
            {
                preview.Collection = await new MovieCollectionMetadataPreviewService().FetchForMovieAsync(preview.TmdbId.Value);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
            {
                preview.Warnings.Add("TMDB collection: " + ex.Message);
            }

            var review = new MetadataImportPreviewWindow(preview, tmdbFa) { Owner = this };
            if (review.ShowDialog() != true)
            {
                MetadataStatusText.Text = "پیش‌نمایش بسته شد؛ دیتابیس تغییری نکرد.";
                return;
            }

            MetadataStatusText.Text = "در حال ذخیره انتخاب‌های تأییدشده…";
            await using (var db = DatabaseBootstrapper.CreateContext())
            {
                var commit = new MetadataImportCommitService(db);
                await commit.CommitMovieAsync(preview, existingMovieId: _movieId.Value);
            }
            // This preview may have been saved as a draft while reviewing the refresh.
            // Delete it only after the transaction completed successfully.
            try { MetadataImportDraftStore.Delete(preview.SessionId); }
            catch (IOException) { /* Keep the successful database update if draft cleanup fails. */ }
            catch (UnauthorizedAccessException) { /* A saved draft can be removed manually later. */ }

            var refreshed = await _repository.GetDetailsAsync(_movieId.Value)
                ?? throw new InvalidOperationException("فیلم پس از به‌روزرسانی در دیتابیس پیدا نشد.");
            MetadataWasRefreshed = true;
            _relatedMetadataDraft = null;
            RelationsStatusText.Text = "روابط از مرحله دریافت به‌روزرسانی شده‌اند؛ برای ویرایش دستی مجدد پنجره مدیریت را باز کنید.";
            PopulateEditor(refreshed);
            await LoadPersianPosterAsync();
            _originalImdbTopRank = await MovieImdbRankEditorService.GetAsync(_movieId.Value);
            ImdbTopRankBox.Text = _originalImdbTopRank?.ToString(CultureInfo.InvariantCulture) ?? "";
            _originalBudget = await _repository.GetBudgetAsync(_movieId.Value);
            _originalWorldwideGross = await _repository.GetWorldwideGrossAsync(_movieId.Value);
            BudgetBox.Text = _originalBudget is null ? "" : string.Format(CultureInfo.InvariantCulture, "{0:0.############################}", _originalBudget.Amount);
            BudgetCurrencyBox.Text = _originalBudget?.CurrencyCode ?? "USD";
            RevenueBox.Text = _originalWorldwideGross is null ? "" : string.Format(CultureInfo.InvariantCulture, "{0:0.############################}", _originalWorldwideGross.Amount);
            RevenueCurrencyBox.Text = _originalWorldwideGross?.CurrencyCode ?? "USD";
            MetadataStatusText.Text = "اطلاعات تأییدشده ذخیره شد. اکنون می‌توانید هر فیلد را دستی تغییر دهید و «ذخیره تغییرات» را بزنید.";
            MovieManager.Localization.LocalizedMessageBox.Show(
                "فرادادهٔ تأییدشده با موفقیت در رکورد همین فیلم ذخیره شد. مقادیر دستی شما در فرم نیز قابل ویرایش هستند.",
                "به‌روزرسانی فراداده", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MetadataStatusText.Text = "دریافت یا ذخیرهٔ فراداده ناموفق بود.";
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "دریافت فراداده", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { RefreshMetadataButton.IsEnabled = true; }
    }

    private void EditRelations_Click(object sender, RoutedEventArgs e)
    {
        if (!_movieId.HasValue)
        {
            ShowValidation("ابتدا فیلم را ذخیره کنید و سپس بازیگران و عوامل آن را ویرایش کنید.");
            return;
        }
        if (_relatedMetadataDraft is not null)
        {
            var answer = MovieManager.Localization.LocalizedMessageBox.Show(
                "تغییرات قبلی ارتباطات هنوز ذخیره نشده‌اند. باز کردن دوباره، آن‌ها را کنار می‌گذارد. ادامه می‌دهید؟",
                "ویرایش ارتباطات", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
        }
        var dialog = new MovieRelationsEditorWindow(_movieId.Value) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        _relatedMetadataDraft = dialog.Result;
        RelationsStatusText.Text = $"تغییرات آماده ذخیره: {_relatedMetadataDraft.Credits.Count} نقش، {_relatedMetadataDraft.Companies.Count} شرکت، {_relatedMetadataDraft.Keywords.Count} کلیدواژه. برای ثبت نهایی «ذخیره تغییرات» را بزنید.";
    }

    private MovieSearchCandidate? ChooseTmdbCandidate(IReadOnlyList<MovieSearchCandidate> results)
    {
        if (results.Count == 0)
            throw new InvalidOperationException("TMDB برای این عنوان نتیجه‌ای پیدا نکرد.");

        var dialog = new Window
        {
            Title = "انتخاب نسخهٔ درست فیلم از TMDB",
            Width = 900, Height = 560, MinWidth = 700, MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this, Background = System.Windows.Media.Brushes.White
        };
        var root = new DockPanel { Margin = new Thickness(14) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "انصراف", IsCancel = true, MinWidth = 100, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 7, 12, 7) };
        var choose = new Button { Content = "انتخاب فیلم", IsDefault = true, MinWidth = 120, Padding = new Thickness(12, 7, 12, 7) };
        buttons.Children.Add(cancel); buttons.Children.Add(choose);
        DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
            SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow,
            ItemsSource = results.Take(40).ToList(), HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, Margin = new Thickness(0, 0, 0, 4)
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "عنوان", Binding = new Binding(nameof(MovieSearchCandidate.Title)), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "عنوان اصلی", Binding = new Binding(nameof(MovieSearchCandidate.OriginalTitle)), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "تاریخ", Binding = new Binding(nameof(MovieSearchCandidate.ReleaseDate)), Width = 105 });
        grid.Columns.Add(new DataGridTextColumn { Header = "امتیاز", Binding = new Binding(nameof(MovieSearchCandidate.Rating)), Width = 75 });
        grid.Columns.Add(new DataGridTextColumn { Header = "تطبیق", Binding = new Binding(nameof(MovieSearchCandidate.MatchConfidence)) { StringFormat = "{0}%" }, Width = 75 });
        grid.Columns.Add(new DataGridTextColumn { Header = "شناسه TMDB", Binding = new Binding(nameof(MovieSearchCandidate.TmdbId)), Width = 90 });
        grid.SelectedIndex = 0;
        choose.Click += (_, _) => { if (grid.SelectedItem is not null) dialog.DialogResult = true; };
        grid.MouseDoubleClick += (_, _) => { if (grid.SelectedItem is not null) dialog.DialogResult = true; };
        root.Children.Add(grid);
        dialog.Content = root;
        return dialog.ShowDialog() == true ? grid.SelectedItem as MovieSearchCandidate : null;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        // A beginner may choose/type a file path and press the main Save button directly.
        // Accept that pending path too, without requiring the intermediate "add to list" click.
        var enteredPath = MovieFilePathBox.Text.Trim().Trim('"');
        var selectedPath = (MovieFilesEditorGrid.SelectedItem as MovieFilePathEntry)?.Path;
        if (enteredPath.Length > 0)
        {
            // Compare release data even if the video path did not move.
            if (!TryApplyMovieFilePath()) return;
        }
        _scanAfterSave = ScanAndSaveTracksBox.IsChecked == true;
        _scanAfterSavePath = _scanAfterSave ? EmptyToNull(enteredPath) : null;

        if (string.IsNullOrWhiteSpace(OriginalTitleBox.Text))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Original title is required.", "Movie Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!TryOptionalInt(YearBox.Text, 1888, 2200, "سال انتشار", out var year) ||
            !TryOptionalInt(RuntimeBox.Text, 1, 5000, "مدت زمان", out var runtime) ||
            !TryOptionalInt(TmdbBox.Text, 1, int.MaxValue, "TMDB ID", out var tmdbId)) return;

        if (!TryOptionalInt(NormalizeDigits(ImdbTopRankBox.Text), 1, 250, "رتبه IMDb Top 250", out var topRank)) return;
        ImdbTopRankEdit = topRank;
        ImdbTopRankWasEdited = topRank != _originalImdbTopRank;

        var imdbId = EmptyToNull(ImdbBox.Text)?.ToLowerInvariant();
        if (imdbId is not null && !Regex.IsMatch(imdbId, @"^tt\d{5,12}$", RegexOptions.IgnoreCase))
        {
            ShowValidation("IMDb ID باید مانند tt0133093 باشد.");
            return;
        }

        if (!TryOptionalScore(ImdbRatingBox.Text, 10, "امتیاز IMDb", out var imdbRating) ||
            !TryOptionalScore(TmdbRatingBox.Text, 10, "امتیاز TMDB", out var tmdbRating) ||
            !TryOptionalScore(RtCriticBox.Text, 100, "امتیاز منتقدان Rotten Tomatoes", out var rtCritic) ||
            !TryOptionalScore(RtAudienceBox.Text, 100, "امتیاز مخاطبان Rotten Tomatoes", out var rtAudience) ||
            !TryOptionalScore(RatingBox.Text, 10, "امتیاز شخصی", out var personalRating)) return;

        var budgetText = NormalizeDigits(BudgetBox.Text.Trim()).Replace("٬", ",").Replace("٫", ".");
        decimal? amount = null;
        if (budgetText.Length > 0)
        {
            if (!decimal.TryParse(budgetText, NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var parsedBudget) || parsedBudget < 0)
            {
                ShowValidation("بودجه باید عددی نامنفی باشد؛ مثال: 20,000,000");
                return;
            }
            amount = parsedBudget;
        }
        var currency = BudgetCurrencyBox.Text.Trim().ToUpperInvariant();
        if (!Regex.IsMatch(currency, "^[A-Z]{3}$"))
        {
            ShowValidation("کد سه‌حرفی واحد پول را وارد کنید؛ مانند USD یا EUR.");
            return;
        }
        var editedBudget = new MovieBudgetEdit(amount, currency);
        BudgetEdit = editedBudget == (_originalBudget ?? new MovieBudgetEdit(null, "USD")) ? null : editedBudget;

        var revenueText = NormalizeDigits(RevenueBox.Text.Trim()).Replace("٬", ",").Replace("٫", ".");
        decimal? revenueAmount = null;
        if (revenueText.Length > 0)
        {
            if (!decimal.TryParse(revenueText, NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var parsedRevenue) || parsedRevenue < 0)
            {
                ShowValidation("فروش جهانی باید عددی نامنفی باشد.");
                return;
            }
            revenueAmount = parsedRevenue;
        }
        var revenueCurrency = RevenueCurrencyBox.Text.Trim().ToUpperInvariant();
        if (!Regex.IsMatch(revenueCurrency, "^[A-Z]{3}$"))
        {
            ShowValidation("کد سه‌حرفی واحد پول فروش را وارد کنید؛ مانند USD یا EUR.");
            return;
        }
        var editedRevenue = new MovieBudgetEdit(revenueAmount, revenueCurrency);
        WorldwideGrossEdit = editedRevenue == (_originalWorldwideGross ?? new MovieBudgetEdit(null, "USD")) ? null : editedRevenue;

        var originalLanguage = EmptyToNull(OriginalLanguageBox.Text)?.ToLowerInvariant();
        if (originalLanguage is not null && !Regex.IsMatch(originalLanguage, "^[a-z]{2,3}$"))
        {
            ShowValidation("زبان اصلی را با کد ISO دو یا سه حرفی وارد کنید؛ مانند en یا fa.");
            return;
        }
        var rawCountryCodes = SplitList(CountryCodesBox.Text).Select(x => x.ToUpperInvariant()).ToArray();
        if (rawCountryCodes.Any(x => !Regex.IsMatch(x, "^[A-Z]{2}$")))
        {
            ShowValidation("کد کشورها باید دو حرفی ISO باشند؛ مانند US, GB یا IR.");
            return;
        }
        var genreNames = SplitList(GenresBox.Text).Select(MovieMetadataLabels.CanonicalGenre).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var spokenCodes = SplitList(SpokenLanguagesBox.Text)
            .Select(x => x.ToLowerInvariant()).ToArray();
        if (spokenCodes.Any(x => !Regex.IsMatch(x, "^[a-z]{2,3}$")))
        {
            ShowValidation("زبان‌های گفتاری باید به‌صورت کد ISO دو یا سه حرفی باشند؛ مانند en, fa, fr.");
            return;
        }
        SpokenLanguagesWasEdited = !string.Equals(
            string.Join(",", spokenCodes.OrderBy(x => x)),
            string.Join(",", SplitList(_originalSpokenLanguages)
                .Select(x => x.ToLowerInvariant()).OrderBy(x => x)), StringComparison.Ordinal);
        PersianPosterEdit = EmptyToNull(PersianPosterPathBox.Text);
        PersianPosterWasEdited = !string.Equals(PersianPosterEdit, _originalPersianPoster, StringComparison.Ordinal);
        if (PersianPosterWasEdited && !PersianPosterEditorService.IsSupportedSource(PersianPosterEdit))
        {
            ShowValidation("برای پوستر فارسی مسیر فایل تصویر موجود یا URL امن تصویر (TMDB / IMDb) وارد کنید.");
            return;
        }
        Movie = new Movie
        {
            Id = _movieId ?? 0,
            TitleOriginal = OriginalTitleBox.Text.Trim(),
            TitleLocalized = EmptyToNull(PersianTitleBox.Text),
            ReleaseYear = year,
            RuntimeMinutes = runtime,
            ImdbId = imdbId,
            TmdbId = tmdbId,
            OriginalLanguage = originalLanguage,
            CountryCodes = NormalizeCountryCodes(CountryCodesBox.Text),
            GenresJson = genreNames.Length == 0 ? null : JsonSerializer.Serialize(genreNames),
            AgeRating = EmptyToNull(AgeRatingBox.Text),
            OverviewOriginal = EmptyToNull(OverviewOriginalBox.Text),
            OverviewLocalized = EmptyToNull(OverviewLocalizedBox.Text),
            PosterPath = _originalPrimaryPoster, // Never overwrite the film’s original poster with custom artwork.
            BackdropPath = EmptyToNull(BackdropPathBox.Text),
            ImdbRating = imdbRating,
            TmdbRating = tmdbRating,
            RottenTomatoesCriticScore = rtCritic,
            RottenTomatoesAudienceScore = rtAudience,
            WatchStatus = (StatusBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "PlanToWatch",
            PersonalRating = personalRating,
            PersonalNotes = EmptyToNull(NotesBox.Text)
        };
        DialogResult = true;
    }

    private static bool TryOptionalInt(string text, int min, int max, string label, out int? value)
    {
        value = null;
        var normalized = NormalizeDigits(text).Trim();
        if (normalized.Length == 0) return true;
        if (!int.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed < min || parsed > max)
        {
            ShowValidation($"مقدار «{label}» معتبر نیست.");
            return false;
        }
        value = parsed;
        return true;
    }

    private static bool TryOptionalScore(string text, double max, string label, out double? value)
    {
        value = null;
        var normalized = NormalizeDigits(text).Trim().Replace("٫", ".");
        if (normalized.Length == 0) return true;
        if (!double.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) || parsed < 0 || parsed > max)
        {
            ShowValidation($"«{label}» باید بین صفر و {max.ToString(CultureInfo.InvariantCulture)} باشد.");
            return false;
        }
        value = parsed;
        return true;
    }

    private static string[] SplitList(string? text) => (text ?? "")
        .Split(new[] { ',', '،', ';', '\n', '\r', '|', '•' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(x => x.Length <= 120).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static string? NormalizeCountryCodes(string text)
    {
        var codes = SplitList(text).Select(x => x.ToUpperInvariant()).Where(x => Regex.IsMatch(x, "^[A-Z]{2}$"))
            .Distinct(StringComparer.Ordinal).ToArray();
        return codes.Length == 0 ? null : string.Join(",", codes);
    }

    private static string FormatGenres(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        try
        {
            using var doc = JsonDocument.Parse(value);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                return string.Join(", ", doc.RootElement.EnumerateArray().Select(x =>
                    x.ValueKind == JsonValueKind.String ? x.GetString() :
                    x.ValueKind == JsonValueKind.Object && x.TryGetProperty("name", out var name) ? name.GetString() : null)
                    .Where(x => !string.IsNullOrWhiteSpace(x))!);
        }
        catch (JsonException) { }
        return value;
    }

    private static string FormatNumber(double? value) => value.HasValue ? string.Format(CultureInfo.InvariantCulture, "{0:0.##}", value.Value) : "";
    private static string NormalizeDigits(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return string.Concat(value.Select(c => c switch
        {
            >= '۰' and <= '۹' => (char)('0' + c - '۰'),
            >= '٠' and <= '٩' => (char)('0' + c - '٠'),
            _ => c
        }));
    }

    private static string? EmptyToNull(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    private static void ShowValidation(string message) =>
        MovieManager.Localization.LocalizedMessageBox.Show(message, "Movie Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
}
