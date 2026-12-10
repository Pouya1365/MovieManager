using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Repositories;
using MovieManager.Modules.People.Views;
using MovieManager.Modules.Profiles.Services;
using MovieManager.Modules.Metadata.Views;
using MovieManager.Modules.Metadata.Services;
using MovieManager.Modules.Movies.Services;

namespace MovieManager.Modules.Movies.Views;

public partial class MovieDetailsWindow : Window
{
    private readonly int _movieId;
    private int? _officialSagaCollectionId;
    private readonly MovieRepository _repository = new();
    private readonly MovieMediaTrackScanService _trackScanner = new();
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
    private bool _isScanningMedia;
    private readonly ProfileWatchDashboardService _watchService = new();
    private Movie? _loadedMovie;
    private bool _isLoading;
    private IReadOnlyList<PosterChoice> _posterChoices = [];

    public MovieDetailsWindow(int movieId)
    {
        InitializeComponent();
        _ = LoadFfprobeSettingAsync();
        MovieManager.Localization.LocalizationRuntime.Localize(this);
        _movieId = movieId;
        Loaded += async (_, _) => await LoadMovieAsync();
    }

    private async Task LoadMovieAsync()
    {
        try
        {
            var movie = await _repository.GetDetailsAsync(_movieId);
            if (movie is null)
            {
                MovieManager.Localization.LocalizedMessageBox.Show("This movie no longer exists.", "Movie Manager",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                Close();
                return;
            }

            _loadedMovie = movie;
            _isLoading = true;
            try
            {
                Populate(movie);
                await LoadProfileWatchStatusAsync();
                await LoadExtraAssetsAsync();
            }
            finally
            {
                _isLoading = false;
            }
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show($"Could not load movie details:\n{ex.Message}", "Movie Manager",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task LoadProfileWatchStatusAsync()
    {
        var profileId = ActiveProfileContext.Current?.Id;
        await using var db = DatabaseBootstrapper.CreateContext();
        if (!profileId.HasValue)
            profileId = await db.UserProfiles.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync();
        if (!profileId.HasValue) return;

        var state = await db.ProfileCatalogWatchStates.AsNoTracking()
            .FirstOrDefaultAsync(x => x.ProfileId == profileId.Value &&
                x.CatalogType == "Movie" && x.CatalogItemId == _movieId);
        StatusText.Text = MovieMetadataLabels.WatchStatus(state?.Status ?? "PlanToWatch");
    }

    private void Populate(Movie movie)
    {
        Title = $"{movie.TitleOriginal} — Movie details";
        MovieTitle.Text = MovieMetadataLabels.IsPersian && !string.IsNullOrWhiteSpace(movie.TitleLocalized)
            ? movie.TitleLocalized : movie.TitleOriginal;
        OriginalTitle.Text = movie.TitleOriginal;
        MetaLine.Text = string.Join("  •  ", new[]
        {
            movie.ReleaseYear?.ToString() ?? (MovieMetadataLabels.IsPersian ? "سال نامشخص" : "Year unknown"),
            movie.RuntimeMinutes is > 0 ? $"{movie.RuntimeMinutes} {(MovieMetadataLabels.IsPersian ? "دقیقه" : "min")}" : null,
            MovieMetadataLabels.LanguageName(movie.OriginalLanguage)
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        StatusText.Text = MovieMetadataLabels.WatchStatus(movie.WatchStatus);
        GenresText.Text = MovieMetadataLabels.GenresFromJson(movie.GenresJson);
        OverviewText.Text = (MovieMetadataLabels.IsPersian
            ? FirstNonEmpty(movie.OverviewLocalized, movie.OverviewOriginal)
            : FirstNonEmpty(movie.OverviewOriginal, movie.OverviewLocalized))
            ?? (MovieMetadataLabels.IsPersian ? "خلاصه‌ای برای این فیلم ثبت نشده است." : "No overview has been added yet.");
        NotesText.Text = movie.PersonalNotes ?? (MovieMetadataLabels.IsPersian ? "یادداشت شخصی ثبت نشده است." : "No personal notes.");
        ImdbRatingText.Text = FormatScore(movie.ImdbRating, "/10");
        TmdbRatingText.Text = FormatScore(movie.TmdbRating, "/10");
        RtCriticText.Text = FormatScore(movie.RottenTomatoesCriticScore, "%");
        RtAudienceText.Text = FormatScore(movie.RottenTomatoesAudienceScore, "%");

        YearInfo.Text = $"{(MovieMetadataLabels.IsPersian ? "سال" : "Year")}: {movie.ReleaseYear?.ToString() ?? "—"}";
        RuntimeInfo.Text = $"{(MovieMetadataLabels.IsPersian ? "مدت" : "Runtime")}: {(movie.RuntimeMinutes.HasValue ? $"{movie.RuntimeMinutes} {(MovieMetadataLabels.IsPersian ? "دقیقه" : "min")}" : "—")}";
        LanguageInfo.Text = MovieMetadataLabels.IsPersian
            ? $"زبان اصلی: {MovieMetadataLabels.LanguageName(movie.OriginalLanguage)}"
            : $"Original language: {MovieMetadataLabels.LanguageName(movie.OriginalLanguage)}";
        CountryInfo.Text = MovieMetadataLabels.IsPersian
            ? $"کشورهای سازنده: {MovieMetadataLabels.Countries(movie.CountryCodes)}"
            : $"Countries: {MovieMetadataLabels.Countries(movie.CountryCodes)}";
        AgeRatingInfo.Text = $"{(MovieMetadataLabels.IsPersian ? "رده‌بندی سنی" : "Age rating")}: {movie.AgeRating ?? "—"}";
        ImdbIdInfo.Text = $"IMDb ID: {movie.ImdbId ?? "—"}";
        TmdbIdInfo.Text = $"TMDB ID: {movie.TmdbId?.ToString() ?? "—"}";
        PersonalRatingInfo.Text = $"{(MovieMetadataLabels.IsPersian ? "امتیاز من" : "My rating")}: {FormatScore(movie.PersonalRating, "/10")}";

        VersionsGrid.ItemsSource = movie.Versions.OrderBy(x => x.Label).ToList();
        FilesGrid.ItemsSource = movie.Files.OrderBy(x => x.FilePath).ToList();
        var creditGroups = movie.MovieCredits
            .OrderBy(x => x.SortOrder)
            .ThenBy(x => x.Person?.Name)
            .Select(x => new
            {
                Category = GetCreditCategory(x.CreditType, x.Job, x.Department),
                x.IsTopStar,
                Credit = new MovieCreditRow
                {
                    PersonId = x.PersonId,
                    PersonName = MovieMetadataLabels.IsPersian && !string.IsNullOrWhiteSpace(x.Person?.NameLocalized)
                        ? x.Person.NameLocalized : x.Person?.Name ?? (MovieMetadataLabels.IsPersian ? "نامشخص" : "Unknown"),
                    ProfilePath = x.Person?.ProfilePath,
                    ProfileFallback = string.IsNullOrWhiteSpace(x.Person?.ProfilePath) || !File.Exists(x.Person.ProfilePath)
                        ? Visibility.Visible : Visibility.Collapsed,
                    RoleDisplay = GetCreditJobLabel(x.CreditType, x.Job),
                    CharacterDisplay = string.IsNullOrWhiteSpace(x.CharacterNamePersian) && string.IsNullOrWhiteSpace(x.CharacterName)
                        ? "" : MovieManager.Localization.LocalizationService.Current.TranslateText("CreditsCharacterPrefix") +
                          (MovieMetadataLabels.IsPersian && !string.IsNullOrWhiteSpace(x.CharacterNamePersian)
                              ? x.CharacterNamePersian : x.CharacterName)
                }
            }).ToList();
        // Number up to three selected lead actors in the stored cast order.
        var localizedCredits = MovieManager.Localization.LocalizationService.Current;
        var leadRank = 0;
        foreach (var castEntry in creditGroups.Where(x => x.Category == "Cast" && x.IsTopStar)
                     .DistinctBy(x => x.Credit.PersonId).Take(3))
        {
            leadRank++;
            castEntry.Credit.LeadRank = leadRank;
            castEntry.Credit.LeadBadgeLabel = $"{localizedCredits.TranslateText("CreditsLeadCastBadge")} {leadRank.ToString(CultureInfo.CurrentCulture)}";
            castEntry.Credit.LeadBadgeToolTip = localizedCredits.TranslateText("CreditsLeadCastOrderNote");
        }

        var groupOrder = new (string Category, string LabelKey)[]
        {
            ("Director", "CreditsGroupDirectors"), ("Cast", "CreditsGroupCast"),
            ("Writer", "CreditsGroupWriters"), ("Producer", "CreditsGroupProducers"),
            ("Cinematographer", "CreditsGroupCinematography"), ("Composer", "CreditsGroupComposers"),
            ("Editor", "CreditsGroupEditors"), ("Crew", "CreditsGroupOther")
        };
        var translator = MovieManager.Localization.LocalizationService.Current;
        CreditGroupsList.ItemsSource = groupOrder
            .Select(category => new MovieCreditGroup
            {
                Heading = translator.TranslateText(category.LabelKey),
                Credits = creditGroups.Where(x => x.Category == category.Category).Select(x => x.Credit).ToList()
            })
            .Where(group => group.Credits.Count > 0)
            .ToList();
        CreditsHeading.Text = translator.TranslateText("Cast & crew");
        CreditsEmptyText.Text = translator.TranslateText("CreditsGroupEmpty");
        CreditsEmptyText.Visibility = creditGroups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        SetImage(PosterImage, PosterFallback, movie.PosterPath);
        SetImage(BackdropImage, null, movie.BackdropPath);
    }


    private async Task LoadExtraAssetsAsync()
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var financials = await db.MovieFinancials.AsNoTracking()
            .Where(x => x.MovieId == _movieId && (x.FinancialType == "Budget" || x.FinancialType == "WorldwideGross"))
            .ToListAsync();
        string FinancialLine(string type, string label)
        {
            var latest = financials.Where(x => x.FinancialType == type)
                .OrderByDescending(x => x.CapturedUtc).ThenByDescending(x => x.Id).FirstOrDefault();
            return latest is null ? label + ": —" :
                $"{label}: {latest.Amount.ToString("N0", CultureInfo.InvariantCulture)} {latest.CurrencyCode} ({latest.SourceProvider})";
        }
        FinancialInfo.Text = FinancialLine("Budget", MovieMetadataLabels.IsPersian ? "بودجه" : "Budget") + "\n" +
            FinancialLine("WorldwideGross", MovieMetadataLabels.IsPersian ? "فروش جهانی" : "Worldwide gross");
        var savedTopRank = await MovieImdbRankEditorService.GetAsync(_movieId);
        ImdbTopRankInfo.Text = savedTopRank.HasValue
            ? (MovieMetadataLabels.IsPersian ? $"IMDb Top 250: رتبهٔ {savedTopRank.Value}" : $"IMDb Top 250: Rank #{savedTopRank.Value}")
            : (MovieMetadataLabels.IsPersian ? "IMDb Top 250: رتبه‌ای ثبت نشده (یا فیلم در این فهرست نیست)" : "IMDb Top 250: no rank recorded");
        var saga = await (
            from link in db.MovieSagaCollectionItems.AsNoTracking()
            join collection in db.MovieSagaCollections.AsNoTracking()
                on link.MovieSagaCollectionId equals collection.Id
            where link.MovieId == _movieId
            select new { collection.Id, collection.NameEnglish, collection.NamePersian, collection.TmdbId,
                collection.PosterPath, collection.BackdropPath }
        ).FirstOrDefaultAsync();
        _officialSagaCollectionId = saga?.Id;
        OpenSagaCollectionButton.IsEnabled = saga is not null;
        SagaCollectionText.Text = saga is null ? "کالکشن رسمی TMDB برای این فیلم در دیتابیس ثبت نشده است." :
            $"{(string.IsNullOrWhiteSpace(saga.NamePersian) ? saga.NameEnglish : saga.NamePersian)} " +
            $"({saga.NameEnglish}) · TMDB: {saga.TmdbId}";
        SetImage(SagaPosterImage, SagaPosterFallback, saga?.PosterPath);
        SagaCollectionStatus.Text = saga is null ? "برای فیلم‌هایی که کالکشن رسمی دارند از دکمه دریافت استفاده کنید." :
            File.Exists(saga.PosterPath) ? "پوستر کالکشن روی هارد موجود است." :
            "فایل محلی پوستر موجود نیست؛ می‌توانید آن را مجدداً دریافت کنید.";

        var assets = await db.PosterAssets.AsNoTracking()
            .Where(x => x.CatalogType == "Movie" && x.CatalogItemId == _movieId &&
                        x.AssetType == "Poster" && x.LocalPath != "")
            .OrderByDescending(x => x.DownloadedUtc)
            .ToListAsync();

        var choices = assets.Select(x => new PosterChoice(
            x.Id, x.LocalPath, $"{x.SourceProvider ?? "Local"} · {x.LanguageCode ?? "—"} · {Path.GetFileName(x.LocalPath)}"))
            .ToList();

        if (_loadedMovie is not null && !string.IsNullOrWhiteSpace(_loadedMovie.PosterPath) &&
            choices.All(x => !string.Equals(x.Path, _loadedMovie.PosterPath, StringComparison.OrdinalIgnoreCase)))
        {
            choices.Insert(0, new PosterChoice(0, _loadedMovie.PosterPath, "Current poster"));
        }

        // Prefer an explicitly selected custom/Persian poster; otherwise fall back to the film's original poster.
        var selectedPoster = await PersianPosterEditorService.GetCurrentAsync(_movieId);
        var preferredPath =
            !string.IsNullOrWhiteSpace(selectedPoster) ? selectedPoster :
            !string.IsNullOrWhiteSpace(_loadedMovie?.PosterPath) ? _loadedMovie!.PosterPath :
            assets.FirstOrDefault(x => File.Exists(x.LocalPath))?.LocalPath;
        _posterChoices = choices;
        PosterVariantBox.ItemsSource = _posterChoices;
        PosterVariantBox.DisplayMemberPath = nameof(PosterChoice.Label);
        PosterVariantBox.SelectedItem = _posterChoices.FirstOrDefault(x =>
            string.Equals(x.Path, preferredPath, StringComparison.OrdinalIgnoreCase));
        SetImage(PosterImage, PosterFallback, preferredPath);

        var fileIds = _loadedMovie?.Files.Select(x => x.Id).ToList() ?? [];
        SubtitlesGrid.ItemsSource = await db.SubtitleTracks.AsNoTracking()
            .Where(x => fileIds.Contains(x.MovieFileId)).OrderBy(x => x.LanguageCode).ToListAsync();
        AudioTracksGrid.ItemsSource = await db.AudioTracks.AsNoTracking()
            .Where(x => fileIds.Contains(x.MovieFileId)).OrderBy(x => x.LanguageCode).ToListAsync();
    }


    private void SagaCollectionPoster_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_officialSagaCollectionId is int collectionId)
        {
            new OfficialSagaCollectionWindow(collectionId) { Owner = this }.ShowDialog();
            e.Handled = true;
        }
    }

    private void OpenSagaCollection_Click(object sender, RoutedEventArgs e)
    {
        if (_officialSagaCollectionId is not int collectionId) return;
        var window = new OfficialSagaCollectionWindow(collectionId) { Owner = this };
        window.ShowDialog();
    }

    private async void RefreshSagaCollection_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedMovie is null) return;
        RefreshSagaCollectionButton.IsEnabled = false;
        SagaCollectionStatus.Text = "در حال بررسی TMDB و ذخیره فایل‌های کالکشن…";
        try
        {
            var result = await new MovieSagaCollectionSyncService().SyncAsync(_movieId);
            await LoadExtraAssetsAsync();
            SagaCollectionStatus.Text = result;
        }
        catch (Exception ex)
        {
            SagaCollectionStatus.Text = "دریافت یا ذخیره کالکشن موفق نبود: " + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message,
                "کالکشن TMDB", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            RefreshSagaCollectionButton.IsEnabled = true;
        }
    }

    private void WatchTrailer_Click(object sender, RoutedEventArgs e)
    {
        var title = _loadedMovie?.TitleOriginal;
        if (string.IsNullOrWhiteSpace(title)) return;
        var trailer = new TrailerPlayerWindow(title) { Owner = this };
        trailer.ShowDialog();
    }

    private void CreditsList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not ListBox list || list.SelectedItem is not MovieCreditRow row) return;
        var details = new PersonDetailsWindow(row.PersonId) { Owner = this };
        details.ShowDialog();
    }

    private void PosterVariant_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoading && PosterVariantBox.SelectedItem is PosterChoice choice)
            SetImage(PosterImage, PosterFallback, choice.Path);
    }

    private async void ManageGallery_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedMovie is null) return;
        var gallery = new PosterGalleryWindow(_movieId,
            FirstNonEmpty(_loadedMovie.TitleLocalized, _loadedMovie.TitleOriginal) ?? "Movie")
        { Owner = this };
        gallery.ShowDialog();
        await LoadMovieAsync();
    }

    private async void UsePoster_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedMovie is null || PosterVariantBox.SelectedItem is not PosterChoice choice)
            return;
        try
        {
            // Select a display override without overwriting Movie.PosterPath.
            await PersianPosterEditorService.SaveAsync(_movieId, choice.Path);
            await LoadMovieAsync();
            MovieManager.Localization.LocalizedMessageBox.Show(
                "پوستر انتخابی به‌عنوان پوستر دلخواه ذخیره شد. پوستر اصلی فیلم تغییر نکرد.",
                "انتخاب پوستر", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Poster selection", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ChooseAndScanMedia_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "فایل ویدیویی را انتخاب کنید",
            Filter = "Video files|*.mkv;*.mp4;*.m4v;*.avi;*.mov;*.wmv;*.webm;*.ts;*.m2ts|All files|*.*"
        };
        if (picker.ShowDialog(this) == true)
            await ScanMediaAsync(picker.FileName);
    }

    private async void ScanSelectedMedia_Click(object sender, RoutedEventArgs e)
    {
        if (FilesGrid.SelectedItem is MovieFile selectedFile)
            await ScanMediaAsync(selectedFile.FilePath);
        else
            ChooseAndScanMedia_Click(sender, e);
    }

    private async Task ScanMediaAsync(string path)
    {
        if (_isScanningMedia) return;
        _isScanningMedia = true;
        ChooseAndScanMediaButton.IsEnabled = false;
        ScanSelectedMediaButton.IsEnabled = false;
        MediaScanStatusText.Text = "در حال خواندن ترک‌ها و مشخصات فایل فیلم…";
        try
        {
            MovieMediaTrackScanService.ScanReport report;
            try
            {
                report = await _trackScanner.ScanAndSaveAsync(_movieId, path, _ffprobeExecutable);
            }
            catch (FileNotFoundException missingProbe) when (missingProbe.FileName == _ffprobeExecutable &&
                !System.IO.File.Exists(_ffprobeExecutable))
            {
                var picker = new OpenFileDialog
                {
                    Title = "ffprobe.exe را انتخاب کنید (ابزار FFmpeg)",
                    Filter = "FFprobe|ffprobe.exe|Executables|*.exe"
                };
                if (picker.ShowDialog(this) != true)
                {
                    MediaScanStatusText.Text = "اسکن لغو شد؛ ffprobe.exe انتخاب نشده است.";
                    return;
                }
                _ffprobeExecutable = picker.FileName;
                report = await _trackScanner.ScanAndSaveAsync(_movieId, path, _ffprobeExecutable);
            }
            await LoadMovieAsync();
            MediaScanStatusText.Text = $"ذخیره شد: {report.AudioCount} ترک صوتی، " +
                $"{report.EmbeddedSubtitleCount} زیرنویس داخلی، {report.ExternalSubtitleCount} زیرنویس خارجی؛ " +
                $"رزولوشن: {report.Resolution ?? "نامشخص"}؛ مدت فایل: {report.DurationDisplay}";
        }
        catch (Exception ex)
        {
            MediaScanStatusText.Text = "اسکن موفق نبود: " + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "اسکن مشخصات فیلم",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isScanningMedia = false;
            ChooseAndScanMediaButton.IsEnabled = true;
            ScanSelectedMediaButton.IsEnabled = true;
        }
    }

    private async void AddSubtitle_Click(object sender, RoutedEventArgs e)
    {
        if (FilesGrid.SelectedItem is not MovieFile selectedFile)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie file first. The subtitle will be linked to that file.",
                "Subtitles", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Select subtitle file",
            Filter = "Subtitle files|*.srt;*.ass;*.ssa;*.sub;*.vtt|All files|*.*",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var directory = Path.Combine(DatabaseBootstrapper.DataDirectory, "Subtitles");
            Directory.CreateDirectory(directory);
            var target = Path.Combine(directory,
                $"{_movieId}_{Guid.NewGuid():N}{Path.GetExtension(dialog.FileName)}");
            File.Copy(dialog.FileName, target, false);

            var language = (SubtitleLanguageBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "fa";
            await using var db = DatabaseBootstrapper.CreateContext();
            db.SubtitleTracks.Add(new SubtitleTrack
            {
                MovieFileId = selectedFile.Id,
                LanguageCode = language,
                Label = string.IsNullOrWhiteSpace(SubtitleLabelBox.Text)
                    ? Path.GetFileNameWithoutExtension(dialog.FileName) : SubtitleLabelBox.Text.Trim(),
                FilePath = target
            });
            await db.SaveChangesAsync();
            await LoadExtraAssetsAsync();
            MovieManager.Localization.LocalizedMessageBox.Show("Subtitle added and linked to the selected movie file.",
                "Subtitles", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Subtitles", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void AddAudio_Click(object sender, RoutedEventArgs e)
    {
        if (FilesGrid.SelectedItem is not MovieFile selectedFile)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie file first. Audio metadata will be linked to that file.",
                "Audio tracks", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var language = (AudioLanguageBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "fa";
            await using var db = DatabaseBootstrapper.CreateContext();
            db.AudioTracks.Add(new AudioTrack
            {
                MovieFileId = selectedFile.Id,
                LanguageCode = language,
                Label = string.IsNullOrWhiteSpace(AudioLabelBox.Text) ? null : AudioLabelBox.Text.Trim(),
                Codec = string.IsNullOrWhiteSpace(AudioCodecBox.Text) ? null : AudioCodecBox.Text.Trim(),
                IsDubbed = DubbedCheckBox.IsChecked == true
            });
            await db.SaveChangesAsync();
            await LoadExtraAssetsAsync();
            MovieManager.Localization.LocalizedMessageBox.Show("Audio track information saved.",
                "Audio tracks", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Audio tracks", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void EditSubtitle_Click(object sender, RoutedEventArgs e)
    {
        if (SubtitlesGrid.SelectedItem is not SubtitleTrack selected)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("ابتدا یک زیرنویس را انتخاب کنید.",
                "زیرنویس", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            await using var db = DatabaseBootstrapper.CreateContext();
            var track = await db.SubtitleTracks.FirstOrDefaultAsync(x => x.Id == selected.Id);
            if (track is null)
            {
                await LoadExtraAssetsAsync();
                return;
            }

            var isEmbedded = IsEmbeddedSubtitle(track);
            var draft = EditSubtitleDialog(track, isEmbedded);
            if (draft is null) return;

            track.LanguageCode = draft.LanguageCode;
            track.Label = string.IsNullOrWhiteSpace(draft.Label) ? null : draft.Label.Trim();
            track.IsDefault = draft.IsDefault;
            track.IsForced = draft.IsForced;
            if (!isEmbedded)
                track.FilePath = string.IsNullOrWhiteSpace(draft.FilePath) ? "" : draft.FilePath.Trim();

            await db.SaveChangesAsync();
            await LoadExtraAssetsAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "ویرایش زیرنویس", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void DeleteSubtitle_Click(object sender, RoutedEventArgs e)
    {
        if (SubtitlesGrid.SelectedItem is not SubtitleTrack selected)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("ابتدا یک زیرنویس را انتخاب کنید.",
                "زیرنویس", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MovieManager.Localization.LocalizedMessageBox.Show(
                "زیرنویس انتخاب‌شده از دیتابیس حذف شود؟",
                "حذف زیرنویس", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            await using var db = DatabaseBootstrapper.CreateContext();
            var track = await db.SubtitleTracks.FirstOrDefaultAsync(x => x.Id == selected.Id);
            if (track is null)
            {
                await LoadExtraAssetsAsync();
                return;
            }

            var deleteFile = !string.IsNullOrWhiteSpace(track.FilePath) &&
                track.FilePath.StartsWith(DatabaseBootstrapper.DataDirectory, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(track.FilePath);
            db.SubtitleTracks.Remove(track);
            await db.SaveChangesAsync();
            if (deleteFile)
            {
                try { File.Delete(track.FilePath); } catch { }
            }
            await LoadExtraAssetsAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "حذف زیرنویس", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void EditAudio_Click(object sender, RoutedEventArgs e)
    {
        if (AudioTracksGrid.SelectedItem is not AudioTrack selected)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("ابتدا یک ترک صوتی را انتخاب کنید.",
                "ترک صوتی", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            await using var db = DatabaseBootstrapper.CreateContext();
            var track = await db.AudioTracks.FirstOrDefaultAsync(x => x.Id == selected.Id);
            if (track is null)
            {
                await LoadExtraAssetsAsync();
                return;
            }

            var draft = EditAudioDialog(track);
            if (draft is null) return;

            track.LanguageCode = draft.LanguageCode;
            track.Label = string.IsNullOrWhiteSpace(draft.Label) ? null : draft.Label.Trim();
            track.Codec = string.IsNullOrWhiteSpace(draft.Codec) ? null : draft.Codec.Trim();
            track.IsDubbed = draft.IsDubbed;
            track.IsDefault = draft.IsDefault;
            await db.SaveChangesAsync();
            await LoadExtraAssetsAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "ویرایش ترک صوتی", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void DeleteAudio_Click(object sender, RoutedEventArgs e)
    {
        if (AudioTracksGrid.SelectedItem is not AudioTrack selected)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("ابتدا یک ترک صوتی را انتخاب کنید.",
                "ترک صوتی", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MovieManager.Localization.LocalizedMessageBox.Show(
                "ترک صوتی انتخاب‌شده از دیتابیس حذف شود؟",
                "حذف ترک صوتی", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            await using var db = DatabaseBootstrapper.CreateContext();
            var track = await db.AudioTracks.FirstOrDefaultAsync(x => x.Id == selected.Id);
            if (track is null)
            {
                await LoadExtraAssetsAsync();
                return;
            }

            db.AudioTracks.Remove(track);
            await db.SaveChangesAsync();
            await LoadExtraAssetsAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "حذف ترک صوتی", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static bool IsEmbeddedSubtitle(SubtitleTrack track) =>
        string.IsNullOrWhiteSpace(track.FilePath) ||
        (track.Label?.StartsWith("[ffprobe-subtitle:", StringComparison.OrdinalIgnoreCase) ?? false);

    private SubtitleTrackDraft? EditSubtitleDialog(SubtitleTrack track, bool isEmbedded)
    {
        var dialog = new Window
        {
            Owner = this,
            Title = "ویرایش زیرنویس",
            Width = 560,
            Height = isEmbedded ? 290 : 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FlowDirection = FlowDirection.RightToLeft,
            ResizeMode = ResizeMode.NoResize
        };

        var root = new DockPanel { Margin = new Thickness(16) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        var saveButton = new Button { Content = "ذخیره", MinWidth = 110, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancelButton = new Button { Content = "انصراف", MinWidth = 90, IsCancel = true };
        buttons.Children.Add(saveButton);
        buttons.Children.Add(cancelButton);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        var stack = new StackPanel();
        var languageBox = new TextBox { Text = track.LanguageCode ?? "fa", MinHeight = 30, Margin = new Thickness(0, 4, 0, 10) };
        var labelBox = new TextBox { Text = track.Label ?? "", MinHeight = 30, Margin = new Thickness(0, 4, 0, 10) };
        var pathBox = new TextBox { Text = track.FilePath ?? "", MinHeight = 30, Margin = new Thickness(0, 4, 0, 10), IsReadOnly = isEmbedded };
        var defaultBox = new CheckBox { Content = "پیش‌فرض", IsChecked = track.IsDefault, Margin = new Thickness(0, 4, 0, 6) };
        var forcedBox = new CheckBox { Content = "اجباری", IsChecked = track.IsForced, Margin = new Thickness(0, 4, 0, 6) };

        stack.Children.Add(new TextBlock { Text = "زبان" });
        stack.Children.Add(languageBox);
        stack.Children.Add(new TextBlock { Text = "برچسب" });
        stack.Children.Add(labelBox);
        stack.Children.Add(new TextBlock { Text = isEmbedded ? "مسیر فایل (برای زیرنویس داخلی قابل ویرایش نیست)" : "مسیر فایل" });
        stack.Children.Add(pathBox);
        if (isEmbedded)
            stack.Children.Add(new TextBlock
            {
                Text = "این زیرنویس داخل فایل ویدیویی است؛ فقط زبان، برچسب و پرچم‌ها قابل ویرایش‌اند.",
                Foreground = System.Windows.Media.Brushes.LightGray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });
        stack.Children.Add(defaultBox);
        stack.Children.Add(forcedBox);
        root.Children.Add(stack);
        dialog.Content = root;

        SubtitleTrackDraft? result = null;
        saveButton.Click += (_, _) =>
        {
            result = new SubtitleTrackDraft(
                string.IsNullOrWhiteSpace(languageBox.Text) ? "fa" : languageBox.Text.Trim(),
                labelBox.Text,
                pathBox.Text,
                defaultBox.IsChecked == true,
                forcedBox.IsChecked == true);
            dialog.DialogResult = true;
        };

        return dialog.ShowDialog() == true ? result : null;
    }

    private AudioTrackDraft? EditAudioDialog(AudioTrack track)
    {
        var dialog = new Window
        {
            Owner = this,
            Title = "ویرایش ترک صوتی",
            Width = 520,
            Height = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FlowDirection = FlowDirection.RightToLeft,
            ResizeMode = ResizeMode.NoResize
        };

        var root = new DockPanel { Margin = new Thickness(16) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        var saveButton = new Button { Content = "ذخیره", MinWidth = 110, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancelButton = new Button { Content = "انصراف", MinWidth = 90, IsCancel = true };
        buttons.Children.Add(saveButton);
        buttons.Children.Add(cancelButton);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        var stack = new StackPanel();
        var languageBox = new TextBox { Text = track.LanguageCode ?? "fa", MinHeight = 30, Margin = new Thickness(0, 4, 0, 10) };
        var labelBox = new TextBox { Text = track.Label ?? "", MinHeight = 30, Margin = new Thickness(0, 4, 0, 10) };
        var codecBox = new TextBox { Text = track.Codec ?? "", MinHeight = 30, Margin = new Thickness(0, 4, 0, 10) };
        var dubbedBox = new CheckBox { Content = "دوبله‌شده", IsChecked = track.IsDubbed, Margin = new Thickness(0, 4, 0, 6) };
        var defaultBox = new CheckBox { Content = "پیش‌فرض", IsChecked = track.IsDefault, Margin = new Thickness(0, 4, 0, 6) };

        stack.Children.Add(new TextBlock { Text = "زبان" });
        stack.Children.Add(languageBox);
        stack.Children.Add(new TextBlock { Text = "برچسب" });
        stack.Children.Add(labelBox);
        stack.Children.Add(new TextBlock { Text = "کدک" });
        stack.Children.Add(codecBox);
        stack.Children.Add(dubbedBox);
        stack.Children.Add(defaultBox);
        root.Children.Add(stack);
        dialog.Content = root;

        AudioTrackDraft? result = null;
        saveButton.Click += (_, _) =>
        {
            result = new AudioTrackDraft(
                string.IsNullOrWhiteSpace(languageBox.Text) ? "fa" : languageBox.Text.Trim(),
                labelBox.Text,
                codecBox.Text,
                dubbedBox.IsChecked == true,
                defaultBox.IsChecked == true);
            dialog.DialogResult = true;
        };

        return dialog.ShowDialog() == true ? result : null;
    }

    private sealed record SubtitleTrackDraft(string LanguageCode, string? Label, string? FilePath, bool IsDefault, bool IsForced);
    private sealed record AudioTrackDraft(string LanguageCode, string? Label, string? Codec, bool IsDubbed, bool IsDefault);

    private void Awards_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedMovie is null) return;
        var window = new AwardsReviewWindow(_loadedMovie.Id, _loadedMovie.ImdbId ?? "") { Owner = this };
        window.ShowDialog();
    }

    private async void EditMovie_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedMovie is null) return;
        var profileId = ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue)
        {
            await using var profileDb = DatabaseBootstrapper.CreateContext();
            profileId = await profileDb.UserProfiles.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync();
        }
        if (profileId.HasValue)
        {
            await using var stateDb = DatabaseBootstrapper.CreateContext();
            _loadedMovie.WatchStatus = await stateDb.ProfileCatalogWatchStates.AsNoTracking()
                .Where(x => x.ProfileId == profileId.Value && x.CatalogType == "Movie" &&
                    x.CatalogItemId == _movieId)
                .Select(x => x.Status).FirstOrDefaultAsync() ?? "PlanToWatch";
        }

        var dialog = new MovieEditorWindow(_loadedMovie)
        {
            Owner = this,
            Title = "Edit movie"
        };
        var accepted = dialog.ShowDialog() == true;
        if (!accepted || dialog.Movie is null)
        {
            if (dialog.MetadataWasRefreshed) await LoadMovieAsync();
            return;
        }

        try
        {
            await _repository.UpdateAsync(dialog.Movie, budget: dialog.BudgetEdit, worldwideGross: dialog.WorldwideGrossEdit);
            await dialog.SaveImdbTopRankAsync();
            await dialog.SaveMovieFilePathsAsync();
            if (dialog.RelatedMetadataWasEdited)
                await dialog.SaveRelatedMetadataAsync();
            if (dialog.SpokenLanguagesWasEdited)
                await dialog.SaveSpokenLanguagesAsync();
            if (dialog.PersianPosterWasEdited)
                await PersianPosterEditorService.SaveAsync(dialog.Movie.Id, dialog.PersianPosterEdit);
            if (profileId.HasValue)
                await _watchService.SetStatusAsync(profileId.Value, "Movie",
                    _movieId, dialog.Movie.WatchStatus);
            await LoadMovieAsync();
            await dialog.CaptureSelectedBaselinesAsync();
            await MoviePostSaveActions.RunAnalysisAsync(dialog.Movie.Id, onlyIfMissing: true);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Edit movie", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private sealed record PosterChoice(int Id, string Path, string Label);

    /// <summary>Keep job/category classification in the view only; persisted TMDB credit codes are unchanged.</summary>
    private static string GetCreditCategory(string? creditType, string? job, string? department)
    {
        var kind = (creditType ?? "").Trim();
        if (kind.Equals("Cast", StringComparison.OrdinalIgnoreCase) || kind.Equals("Actor", StringComparison.OrdinalIgnoreCase))
            return "Cast";

        var role = (job ?? "").Trim();
        var dept = (department ?? "").Trim();
        var combined = $"{kind} {role} {dept}".ToLowerInvariant();
        static bool Has(string value, params string[] terms) => terms.Any(term => value.Contains(term, StringComparison.Ordinal));

        // Check photography and assistant positions before the generic "director" keyword.
        if (Has(combined, "cinematograph", "director of photography", "camera operator", "مدیر فیلم", "فیلم‌بردار"))
            return "Cinematographer";
        if (Has(combined, "assistant director", "second unit director", "casting director", "art director"))
            return "Crew";
        if (Has(combined, "director", "directing", "کارگردان") && !Has(combined, "assistant", "second unit"))
            return "Director";
        if (Has(combined, "writer", "writing", "screenplay", "screenwriter", "written by", "story by", "novel", "adaptation", "نویسنده", "فیلمنامه"))
            return "Writer";
        if (Has(combined, "producer", "production manager", "تهیه‌کننده", "تهیه کننده"))
            return "Producer";
        if (Has(combined, "composer", "original music", "music by", "music department", "آهنگساز", "موسیقی متن"))
            return "Composer";
        if (Has(combined, "film editor", "editor", "editing", "تدوین"))
            return "Editor";
        return "Crew";
    }

    private static string GetCreditJobLabel(string? creditType, string? job)
    {
        var translator = MovieManager.Localization.LocalizationService.Current;
        if (!string.IsNullOrWhiteSpace(job))
        {
            // Preserve specific original job names, translating common titles for the selected UI language.
            var raw = job.Trim();
            var mapped = raw.ToLowerInvariant() switch
            {
                "director" => "Director",
                "writer" or "screenplay" or "screenwriter" or "story" => "Writer",
                "producer" or "executive producer" => "Producer",
                "director of photography" or "cinematographer" => "Cinematographer",
                "original music composer" or "composer" => "Composer",
                "editor" or "film editor" => "Editor",
                _ => raw
            };
            return translator.TranslateText(mapped);
        }
        if (string.Equals(creditType, "Cast", StringComparison.OrdinalIgnoreCase))
            return translator.TranslateText("Actor");
        return translator.TranslateText(string.IsNullOrWhiteSpace(creditType) ? "Crew" : creditType);
    }

    private sealed class MovieCreditGroup
    {
        public string Heading { get; init; } = "";
        public List<MovieCreditRow> Credits { get; init; } = [];
        public string CountLabel => Credits.Count.ToString(CultureInfo.CurrentCulture);
    }

    private sealed class MovieCreditRow
    {
        public int PersonId { get; init; }
        public string PersonName { get; init; } = "";
        public string? ProfilePath { get; init; }
        public Visibility ProfileFallback { get; init; }
        public string RoleDisplay { get; init; } = "";
        public string CharacterDisplay { get; init; } = "";
        public int LeadRank { get; set; }
        public string LeadBadgeLabel { get; set; } = "";
        public string LeadBadgeToolTip { get; set; } = "";
        public Visibility LeadBadgeVisibility => LeadRank is >= 1 and <= 3
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string FormatScore(double? score, string suffix) =>
        score.HasValue ? $"{score.Value.ToString("0.0", CultureInfo.InvariantCulture)}{suffix}" : "—";

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));

    private static string FormatGenres(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind == JsonValueKind.Array)
                return string.Join(", ", document.RootElement.EnumerateArray().Select(x =>
                    x.ValueKind == JsonValueKind.String ? x.GetString() :
                    x.ValueKind == JsonValueKind.Object && x.TryGetProperty("name", out var name) ? name.GetString() : null)
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
        }
        catch (JsonException) { }
        return value;
    }

    private static void SetImage(System.Windows.Controls.Image target,
        System.Windows.Controls.TextBlock? fallback, string? path)
    {
        target.Source = null;
        if (fallback is not null) fallback.Visibility = Visibility.Visible;
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            Uri imageUri;
            if (Uri.TryCreate(path.Trim(), UriKind.Absolute, out var remote) &&
                (remote.Scheme == Uri.UriSchemeHttp || remote.Scheme == Uri.UriSchemeHttps))
                imageUri = remote;
            else if (File.Exists(path))
                imageUri = new Uri(Path.GetFullPath(path), UriKind.Absolute);
            else if (System.Text.RegularExpressions.Regex.IsMatch(path,
                         @"^/[A-Za-z0-9_-]+\.(?:jpg|jpeg|png)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                imageUri = new Uri("https://image.tmdb.org/t/p/w500" + path);
            else return;

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = imageUri;
            bitmap.EndInit();
            bitmap.Freeze();
            target.Source = bitmap;
            if (fallback is not null) fallback.Visibility = Visibility.Collapsed;
        }
        catch
        {
            // A missing or unsupported image should not prevent the details page from opening.
        }
    }
}
