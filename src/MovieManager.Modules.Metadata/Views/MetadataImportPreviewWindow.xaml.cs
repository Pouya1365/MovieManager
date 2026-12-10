using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Controls.Primitives;
using System.Text.Json;
using System.IO;
using MovieManager.Modules.Metadata.Models;
using MovieManager.Modules.Metadata.Providers;
using MovieManager.Modules.Metadata.Services;
using MovieManager.Modules.Settings.Services;

namespace MovieManager.Modules.Metadata.Views;

public partial class MetadataImportPreviewWindow : Window
{
    public MetadataImportPreview Preview { get; }

    private readonly TmdbMovieProvider? _tmdbPersian;
    private readonly MetadataPreviewIdentityMergeService _identityMerge;
    // Successful full fetches are reused across repeated roles and revisiting this preview.
    private readonly HashSet<string> _fullyFetchedPeople = new(StringComparer.OrdinalIgnoreCase);

    public MetadataImportPreviewWindow(MetadataImportPreview preview, TmdbMovieProvider? tmdbPersian = null)
    {
        InitializeComponent();
        MovieManager.Localization.LocalizationRuntime.Localize(this);
        Preview = preview ?? throw new ArgumentNullException(nameof(preview));
        _identityMerge = new MetadataPreviewIdentityMergeService(Preview);
        _tmdbPersian = tmdbPersian;
        IdentityText.Text = $"Query: {preview.Query}   ·   IMDb: {preview.ImdbId ?? "—"}   ·   TMDB: {preview.TmdbId?.ToString() ?? "—"}";
        DataContext = preview;
        PersianTitleEditor.DataContext = preview.Fields.FirstOrDefault(x => x.FieldKey == "TitlePersian");
        FieldsGrid.ItemsSource = preview.Fields.Where(x => x.FieldKey is not "PosterEnglish" and not "PosterPersian" and not "Backdrop"
            and not "Genres" and not "Countries" and not "ImdbScrapedGenres" and not "ImdbScrapedCountries"
            and not "ImdbScrapedLocations" and not "ImdbScrapedKeywords" and not "ImdbScrapedAwards"
            and not "TotalWins" and not "TotalNominations" and not "OscarWins" and not "OscarNominations" and not "OtherAwardWins" and not "OtherAwardNominations"
            and not "ImdbScrapedSpokenLanguages" and not "TaglineEnglish" and not "TaglinePersian"
            and not "ImdbScrapedTaglines" and not "ImdbScrapedReleaseDates" and not "ReleaseDate"
            && !x.FieldKey.StartsWith("TaglineItem", StringComparison.Ordinal)).ToArray();
        ImagesGrid.ItemsSource = preview.Fields.Where(x => x.FieldKey is "PosterEnglish" or "PosterPersian" or "Backdrop").ToArray();
        GenreKeywordGrid.ItemsSource = preview.Fields.Where(x => x.FieldKey == "Genres").ToArray();
        ApplyKeywordFilter();
        UpdateImdbSummary();
        GeographyGrid.ItemsSource = preview.References.Where(x => x.Kind is "Country" or "Language" or "Location").ToArray();
        TaglinesGrid.ItemsSource = preview.Fields.Where(x => x.FieldKey.StartsWith("TaglineItem", StringComparison.Ordinal)
            || x.FieldKey is "TaglineEnglish" or "TaglinePersian").ToArray();
        ReleaseDatesGrid.ItemsSource = preview.Fields.Where(x => x.FieldKey is "ReleaseDate" or "ImdbScrapedReleaseDates").ToArray();
        AwardsGrid.ItemsSource = preview.Fields.Where(x => x.FieldKey is "OscarWins" or "OscarNominations" or "OtherAwardWins" or "OtherAwardNominations").ToArray();
        _identityMerge.AutoLinkPeople();
        ApplyPeopleFilter();
        CompaniesGrid.ItemsSource = preview.Companies;
        CompaniesPanel.Visibility = Visibility.Visible;
        CollectionPanel.DataContext = preview.Collection;
        CollectionPanel.Visibility = preview.Collection is null ? Visibility.Collapsed : Visibility.Visible;
        EmptyCollectionMessage.Visibility = preview.Collection is null ? Visibility.Visible : Visibility.Collapsed;
        WarningsList.ItemsSource = preview.Warnings;
        UpdateStepButtons();
        Loaded += async (_, _) => await FetchDetailedAwardsAsync();
    }

    private readonly MovieAwardsPreviewService _awardsService = new();
    private List<DetailedAwardRow> _awardRows = [];
    private bool _awardsFetching;

    private async void FetchDetailedAwards_Click(object sender, RoutedEventArgs e) => await FetchDetailedAwardsAsync(true);

    private async Task FetchDetailedAwardsAsync(bool force = false)
    {
        if (_awardsFetching) return;
        if (Preview.DetailedAwards is not null && !force) { ShowDetailedAwards(); return; }
        if (string.IsNullOrWhiteSpace(Preview.ImdbId))
        {
            DetailedAwardsStatus.Text = "شناسه IMDb برای دریافت جوایز وجود ندارد.";
            return;
        }
        _awardsFetching = true;
        FetchDetailedAwardsButton.IsEnabled = false;
        DetailedAwardsStatus.Text = "در حال دریافت جوایز IMDb...";
        try
        {
            var awards = await _awardsService.FetchAsync(Preview.ImdbId);
            Preview.DetailedAwards = awards;
            ShowDetailedAwards();
        }
        catch (Exception ex)
        {
            DetailedAwardsStatus.Text = "دریافت جوایز ناموفق بود: " + ex.Message;
        }
        finally { _awardsFetching = false; FetchDetailedAwardsButton.IsEnabled = true; }
    }

    private void ShowDetailedAwards()
    {
        var awards = Preview.DetailedAwards;
        if (awards is null) return;
        _awardRows = awards.Items.Select(x => new DetailedAwardRow(x)).ToList();
        DetailedAwardsGrid.ItemsSource = _awardRows;
        AwardPreviewSummary.Apply(Preview, awards);
        AwardsGrid.Items.Refresh();
        var totalWins = Preview.Fields.FirstOrDefault(x => x.FieldKey == "TotalWins")?.SelectedValue;
        var totalNominations = Preview.Fields.FirstOrDefault(x => x.FieldKey == "TotalNominations")?.SelectedValue;
        DetailedAwardsStatus.Text = $"{_awardRows.Count} رکورد · {totalWins ?? "—"} برد · {totalNominations ?? "—"} نامزدی";
        if (awards.Warnings.Count > 0) DetailedAwardsStatus.Text += " · " + string.Join(" ", awards.Warnings);
    }

    private sealed class DetailedAwardRow
    {
        public DetailedAwardRow(MovieAwardItemPreview item) { Source = item; IsSelected = item.IsSelected; }
        public MovieAwardItemPreview Source { get; }
        public string AwardText => Source.AwardText;
        public string? AwardOrganization => Source.AwardOrganization;
        public string? Category => Source.Category;
        public string? Year => Source.Year;
        public string? Recipient => Source.Recipient;
        public string? NominationDetail => Source.NominationDetail;
        public string Outcome => Source.Rank > 1 ? $"مقام {Source.Rank}" : Source.IsWinner == true ? "برنده" : Source.IsWinner == false ? "نامزد" : "نامشخص";
        public bool IsSelected { get; set; }
    }

    private async void ExportKeywordDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "JSON (*.json)|*.json", FileName = $"IMDb-keywords-{Preview.ImdbId ?? "report"}.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            await File.WriteAllTextAsync(dialog.FileName, JsonSerializer.Serialize(new
            {
                Preview.ImdbId,
                Keywords = Preview.References.Where(x => x.Kind == "Keyword"),
                SourceResponses = Preview.ImdbKeywordDiagnostics
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { MessageBox.Show("ذخیرهٔ گزارش ناموفق بود: " + ex.Message); }
    }

    private void KeywordSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyKeywordFilter();
    private void ApplyKeywordFilter()
    {
        if (Preview is null || KeywordReferencesGrid is null || KeywordSearchBox is null || KeywordCountText is null) return;
        var all = Preview.References.Where(x => x.Kind == "Keyword").ToArray();
        var query = KeywordSearchBox.Text.Trim();
        var shown = all.Where(x => query.Length == 0 || x.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || x.ExternalId?.Contains(query, StringComparison.OrdinalIgnoreCase) == true).ToArray();
        KeywordReferencesGrid.ItemsSource = shown;
        KeywordCountText.Text = $"{shown.Length} از {all.Length} مورد · {all.Count(x => x.CanSelect)} دارای شناسه · {all.Count(x => !x.CanSelect)} شناسه دریافت نشده";
    }

    private void UpdateImdbSummary()
    {
        if (Preview is null || ImdbRatingSummaryText is null) return;
        string Value(string key) => Preview.Fields.FirstOrDefault(x => x.FieldKey == key)?.Candidates
            .FirstOrDefault(x => x.Provider == "IMDb" && !string.IsNullOrWhiteSpace(x.Value))?.Value ?? "دریافت نشده";
        ImdbRatingSummaryText.Text = $"IMDb: {Value("ImdbRating")} از ۱۰    |    رأی‌ها: {Value("ImdbVoteCount")}    |    رتبهٔ برترین‌ها: {Value("ImdbTopRank")}    |    رده‌بندی سنی: {Value("Certificate")}";
    }

    private GridLength _genreHeight = new(2, GridUnitType.Star);
    private GridLength _keywordHeight = new(3, GridUnitType.Star);
    private void ExpandGenres_Changed(object sender, RoutedEventArgs e)
    {
        if (GenreAreaRow is null || KeywordAreaRow is null || KeywordArea is null) return;
        if (ExpandGenresButton.IsChecked == true)
        {
            _genreHeight = GenreAreaRow.Height;
            _keywordHeight = KeywordAreaRow.Height;
            KeywordAreaRow.MinHeight = 0;
            KeywordAreaRow.Height = new GridLength(0);
            GenreAreaRow.Height = new GridLength(1, GridUnitType.Star);
            KeywordArea.Visibility = Visibility.Collapsed;
            GenreKeywordSplitter.Visibility = Visibility.Collapsed;
            ExpandGenresButton.Content = "بازگشت به ژانرها و کلیدواژه‌ها";
        }
        else
        {
            GenreAreaRow.Height = _genreHeight;
            KeywordAreaRow.MinHeight = 130;
            KeywordAreaRow.Height = _keywordHeight;
            KeywordArea.Visibility = Visibility.Visible;
            GenreKeywordSplitter.Visibility = Visibility.Visible;
            ExpandGenresButton.Content = "بزرگ‌نمایی ژانرها";
        }
    }

    private void PersonDetails_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MetadataCreditPreview person })
            person.NotifyPersonDetailsChanged();
    }

    private void ApplyPersonImdbId_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: MetadataCreditPreview person } button) return;
        var id = ImdbPersonIdentity.Parse(button.Tag as string);
        if (id is null)
        {
            person.PersonRefreshStatus = "شناسهٔ معتبر شخص (nm…) یا لینک پروفایل IMDb را وارد کنید.";
            return;
        }
        // Do not silently relink an already identified person or their stored database record.
        if (!string.IsNullOrWhiteSpace(person.ImdbPersonId) &&
            !string.Equals(person.ImdbPersonId, id, StringComparison.OrdinalIgnoreCase))
        {
            person.PersonRefreshStatus = "این شخص شناسهٔ دیگری دارد؛ تغییر هویت از بخش دریافت عکس انجام نمی‌شود.";
            return;
        }
        person.ImdbPersonId = id;
        person.NotifyPersonDetailsChanged();
        ApplyPeopleFilter();
        RetryPersonPhoto_Click(sender, e);
    }

    private void ApplyManualImdbPhoto_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MetadataCreditPreview person }) return;
        var input = ManualImdbPhotoUrl.Text.Trim();
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            uri.Host is not ("m.media-amazon.com" or "images-na.ssl-images-amazon.com") ||
            !System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath,
                @"^/images/M/MV5[^/]+\.(?:jpg|jpeg|png|webp)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            person.PersonRefreshStatus = "آدرس تصویر IMDb معتبر نیست؛ لینک مستقیم https://m.media-amazon.com/images/M/MV5…._V1_.jpg وارد کنید.";
            return;
        }
        person.ImdbProfileUrl = uri.AbsoluteUri;
        person.SelectedImageSource = "IMDb";
        person.SelectedProfileUrl = uri.AbsoluteUri;
        person.NotifyPersonDetailsChanged();
        person.PersonRefreshStatus = "لینک عکس IMDb اعمال شد؛ نتیجه دانلود در پایین پیش‌نمایش تصویر نمایش داده می‌شود. ثبت دائمی با ذخیره نهایی است.";
    }

    private async void RetryPersonPhoto_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: MetadataCreditPreview person } button) return;
        button.IsEnabled = false;
        try
        {
            person.PersonRefreshStatus = "در حال دریافت نام و عکس از IMDb…";
            if (string.IsNullOrWhiteSpace(person.ImdbPersonId) && person.TmdbPersonId is > 0 && _tmdbPersian is not null)
                person.ImdbPersonId = await _tmdbPersian.GetPersonImdbIdAsync(person.TmdbPersonId.Value, CancellationToken.None);
            if (string.IsNullOrWhiteSpace(person.ImdbPersonId))
                throw new InvalidOperationException("شناسهٔ IMDb پیدا نشد؛ لینک یا شناسهٔ پروفایل را در کادر بالا وارد کنید و «اعمال شناسه و دریافت نام و عکس» را بزنید.");
            await using var browser = new ImdbNextDataBrowser();
            var results = new List<string>();
            // A single IMDb navigation yields both name and portrait.
            var identity = await browser.LoadPersonIdentityAsync(person.ImdbPersonId, CancellationToken.None);
            try
            {
                var name = identity.Name;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    person.ImdbNameEnglish = name;
                    if (string.Equals(person.SelectedNameSource, "IMDb", StringComparison.OrdinalIgnoreCase))
                        person.NameEnglish = name;
                    results.Add("نام IMDb دریافت شد");
                }
                else results.Add("نام IMDb در پاسخ پیدا نشد؛ نام قبلی حفظ شد");
            }
            catch (Exception ex) { results.Add("دریافت نام ناموفق: " + ex.Message); }
            try
            {
                var photo = identity.Photo;
                if (!string.IsNullOrWhiteSpace(photo)) person.ImdbProfileUrl = photo;
                if (person.SelectedImageSource == "IMDb") person.SelectedProfileUrl = person.ImdbProfileUrl;
                results.Add(string.IsNullOrWhiteSpace(photo) ? "عکس تازه دریافت نشد؛ عکس قبلی حفظ شد" : "لینک عکس IMDb پیدا شد؛ نتیجهٔ بارگذاری در زیر عکس نمایش داده می‌شود");
            }
            catch (Exception ex) { results.Add("دریافت عکس ناموفق: " + ex.Message); }
            person.NotifyPersonDetailsChanged();
            person.PersonRefreshStatus = string.Join("؛ ", results) + ". ذخیره با تأیید نهایی انجام می‌شود.";
        }
        catch (Exception ex) { person.PersonRefreshStatus = "دریافت اطلاعات IMDb ناموفق بود: " + ex.Message; }
        finally { button.IsEnabled = true; }
    }

    private async void RefreshPersonFromImdb_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MetadataCreditPreview person }) return;

        if (person.IsExistingPerson)
        {
            var isOverdue = person.ExistingPersonUpdatedUtc is DateTime updated && updated <= DateTime.UtcNow.AddYears(-1);
            var ageMessage = isOverdue
                ? "بیش از یک سال از آخرین به‌روزرسانی این شخص گذشته است."
                : person.ExistingPersonUpdatedUtc is DateTime last
                    ? $"آخرین به‌روزرسانی این شخص در {last.ToLocalTime():yyyy-MM-dd} بوده است."
                    : "تاریخ آخرین به‌روزرسانی این شخص مشخص نیست.";
            var answer = MessageBox.Show(
                $"{ageMessage}\n\nآیا می‌خواهید اطلاعات این شخص اکنون از IMDb و TMDB فارسی دوباره دریافت شود؟\n\nفقط مقادیر غیرخالی جایگزین می‌شوند و ذخیره نهایی با تأیید شما انجام خواهد شد.",
                "تأیید به‌روزرسانی شخص موجود", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                person.PersonRefreshStatus = "به‌روزرسانی لغو شد؛ اطلاعات دیتابیس بدون تغییر باقی می‌ماند.";
                return;
            }
        }

        if (!string.IsNullOrWhiteSpace(person.ImdbPersonId) &&
            _fullyFetchedPeople.Contains(person.ImdbPersonId))
        {
            person.PersonRefreshStatus = "اطلاعات این شخص در همین پیش‌نویس قبلاً دریافت شده و دوباره دانلود نشد.";
            return;
        }
        if (sender is Button refreshButton) refreshButton.IsEnabled = false;
        person.PersonRefreshStatus = "در حال شناسایی شناسه‌ها و دریافت اطلاعات…";
        var received = new List<string>();
        var failures = new List<string>();
        try
        {
            // If the IMDb ID is missing, first resolve it from TMDB's external_ids.
            if (string.IsNullOrWhiteSpace(person.ImdbPersonId) && person.TmdbPersonId is > 0)
            {
                try
                {
                    if (_tmdbPersian is null) throw new InvalidOperationException("سرویس TMDB پیکربندی نشده است.");
                    person.ImdbPersonId = await _tmdbPersian.GetPersonImdbIdAsync(person.TmdbPersonId.Value, CancellationToken.None);
                    if (string.IsNullOrWhiteSpace(person.ImdbPersonId)) failures.Add("شناسه IMDb در external_ids مربوط به TMDB پیدا نشد");
                }
                catch (Exception ex) { failures.Add("شناسایی IMDb: " + ex.Message); }
            }

            if (string.IsNullOrWhiteSpace(person.ImdbPersonId))
            {
                person.PersonRefreshSucceeded = false;
                person.RefreshExistingPersonRequested = false;
                person.PersonRefreshStatus = "شناسه IMDb در دسترس نیست؛ " + string.Join("؛ ", failures);
                return;
            }

            await using var browser = new ImdbNextDataBrowser();
            // One IMDb profile visit supplies name, photo, facts and mini-biography.
            // No extra /bio/ visit and no separate facts navigation.
            try
            {
                var snapshot = await browser.LoadPersonSnapshotAsync(person.ImdbPersonId, CancellationToken.None);
                if (!string.IsNullOrWhiteSpace(snapshot.Name))
                {
                    person.ImdbNameEnglish = snapshot.Name;
                    if (person.SelectedNameSource == "IMDb") person.NameEnglish = snapshot.Name;
                    received.Add("نام IMDb");
                }
                if (!string.IsNullOrWhiteSpace(snapshot.Photo))
                {
                    person.ImdbProfileUrl = snapshot.Photo;
                    if (person.SelectedImageSource == "IMDb") person.SelectedProfileUrl = snapshot.Photo;
                    received.Add("تصویر IMDb");
                }
                if (!string.IsNullOrWhiteSpace(snapshot.NextDataJson))
                {
                    using var doc = JsonDocument.Parse(snapshot.NextDataJson);
                    var facts = ImdbPersonFactsProvider.Parse(doc.RootElement);
                    person.BirthDateText = PreferIncoming(facts.BirthDate, person.BirthDateText);
                    person.PlaceOfBirth = PreferIncoming(facts.BirthPlace, person.PlaceOfBirth);
                    person.DeathDateText = PreferIncoming(facts.DeathDate, person.DeathDateText);
                    person.PlaceOfDeath = PreferIncoming(facts.DeathPlace, person.PlaceOfDeath);
                    person.DeathCause = NonEmptyOrExisting(person.DeathCause, facts.DeathCause);
                    person.Height = PreferIncoming(facts.Height, person.Height);
                    AddIf(facts.BirthDate, "تاریخ تولد", received);
                    AddIf(facts.BirthPlace, "محل تولد", received);
                    AddIf(facts.DeathDate, "تاریخ فوت", received);
                    AddIf(facts.DeathPlace, "محل فوت", received);
                    AddIf(facts.DeathCause, "دلیل فوت", received);
                    AddIf(facts.Height, "قد", received);
                    if (string.IsNullOrWhiteSpace(facts.Height))
                        failures.Add("قد در اطلاعات دریافت‌شده IMDb موجود نبود");
                }
                else failures.Add("داده‌های شخصی IMDb (__NEXT_DATA__) در پاسخ موجود نبود");

                if (!string.IsNullOrWhiteSpace(snapshot.Biography))
                {
                    person.ImdbBiography = snapshot.Biography;
                    person.SelectedBiographySource = "IMDb";
                    person.ApplyBiographySourceSelection();
                    received.Add("بیوگرافی IMDb");
                }
                else failures.Add("بیوگرافی IMDb در صفحه اصلی پیدا نشد");
            }
            catch (Exception ex) { failures.Add("پروفایل IMDb: " + ex.Message); }

            if (person.TmdbPersonId is > 0)
            {
                try
                {
                    if (_tmdbPersian is null) throw new InvalidOperationException("سرویس TMDB پیکربندی نشده است؛ API Key را بررسی کنید.");
                    var persianBiography = await _tmdbPersian.GetPersonBiographyAsync(person.TmdbPersonId.Value, "fa-IR", CancellationToken.None);
                    if (!string.IsNullOrWhiteSpace(persianBiography))
                    {
                        person.TmdbBiographyPersian = persianBiography;
                        person.SelectedPersianBiographySource = "TMDB فارسی";
                        person.ApplyPersianBiographySourceSelection();
                        received.Add("بیوگرافی فارسی TMDB");
                    }
                    else failures.Add("بیوگرافی فارسی TMDB خالی بود");
                }
                catch (Exception ex) { failures.Add("بیوگرافی فارسی TMDB: " + ex.Message); }
            }
            else failures.Add("شناسه TMDB شخص موجود نیست؛ بیوگرافی فارسی قابل دریافت نبود");

            // Do not cache total failures; allow the user to retry an unavailable source.
            if (received.Count > 0 && failures.Count == 0) _fullyFetchedPeople.Add(person.ImdbPersonId);
            person.PersonRefreshSucceeded = received.Count > 0;
            person.RefreshExistingPersonRequested = person.IsExistingPerson && person.PersonRefreshSucceeded;
            var resolvedIdNote = !string.IsNullOrWhiteSpace(person.ImdbPersonId) ? $"IMDb ID: {person.ImdbPersonId}. " : "";
            person.PersonRefreshStatus = received.Count > 0
                ? resolvedIdNote + "دریافت شد: " + string.Join("، ", received) + (failures.Count > 0 ? " | دریافت‌نشده: " + string.Join("؛ ", failures) : "")
                : "هیچ داده‌ای دریافت نشد: " + string.Join("؛ ", failures);
            CreditsGrid.Items.Refresh();
            var selected = CreditsGrid.SelectedItem;
            CreditsGrid.SelectedItem = null;
            CreditsGrid.SelectedItem = selected;
            person.NotifyPersonDetailsChanged();
        }
        catch (Exception ex)
        {
            person.PersonRefreshSucceeded = false;
            person.RefreshExistingPersonRequested = false;
            person.PersonRefreshStatus = "دریافت ناموفق: " + ex.Message;
        }
        finally
        {
            if (sender is Button finalButton) finalButton.IsEnabled = true;
        }
    }

    private static void AddIf(string? value, string label, List<string> received)
    {
        if (!string.IsNullOrWhiteSpace(value)) received.Add(label);
    }

    private static string? NonEmptyOrExisting(string? current, string? incoming) =>
        string.IsNullOrWhiteSpace(current) && !string.IsNullOrWhiteSpace(incoming) ? incoming : current;

    private static string? PreferIncoming(string? incoming, string? current) =>
        !string.IsNullOrWhiteSpace(incoming) ? incoming : current;

    private void CrewDisplayFilter_Changed(object sender, RoutedEventArgs e) => ApplyPeopleFilter();
    private void MissingImdbFilter_Changed(object sender, RoutedEventArgs e) => ApplyPeopleFilter();
    private void PeopleSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyPeopleFilter();
    private void PeopleTypeFilter_Changed(object sender, SelectionChangedEventArgs e) => ApplyPeopleFilter();

    private void ApplyPeopleFilter()
    {
        // XAML events may fire before the preview has been assigned in the constructor.
        if (CreditsGrid is null || Preview is null || PeopleSearchBox is null || PeopleTypeFilter is null) return;
        var selected = CreditsGrid.SelectedItem as MetadataCreditPreview;
        var query = PeopleSearchBox.Text.Trim();
        var type = PeopleTypeFilter.SelectedIndex;
        var visible = Preview.Credits.Where(x =>
            (ShowAllCrewCheckBox.IsChecked == true || x.IsCast || x.IsSelected) &&
            (type != 1 || x.IsCast) && (type != 2 || !x.IsCast) &&
            (MissingImdbOnlyCheckBox?.IsChecked != true || x.ImdbIdStatus != "Valid") &&
            (query.Length == 0 || new[] { x.NameEnglish, x.NamePersian, x.CharacterName, x.CharacterNamePersian, x.Job,
                x.ImdbNameEnglish, x.TmdbNameEnglish, x.Department }
                .Any(value => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)))
            .OrderBy(x => x.IsCast ? 0 : 1).ThenBy(x => x.SortOrder).ToArray();
        CreditsGrid.ItemsSource = visible;
        CreditsGrid.SelectedItem = selected is not null && visible.Contains(selected) ? selected : visible.FirstOrDefault();
        if (MissingImdbCountText is not null)
        {
            var missing = Preview.Credits.Count(x => x.ImdbIdStatus == "Missing");
            var invalid = Preview.Credits.Count(x => x.ImdbIdStatus == "Invalid");
            MissingImdbCountText.Text = $"IMDb: {missing} فاقد شناسه، {invalid} نامعتبر";
        }
        if (PeopleCountText is not null) PeopleCountText.Text = $"{visible.Length} نفر از {Preview.Credits.Count}";
        if (PeopleEmptyText is not null) PeopleEmptyText.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FeaturedActor_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { DataContext: MetadataCreditPreview credit } button ||
            Preview is null) return;
        if (credit.CreditType != "Cast" || Preview.Credits.Count(x => x.IsTopStar && x.CreditType == "Cast") > 3)
        {
            button.IsChecked = false;
            credit.IsTopStar = false;
        }
    }

    private void PersonSource_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { DataContext: MetadataCreditPreview credit })
        {
            credit.ApplySourceSelection();
            _identityMerge.SynchronizeFrom(credit);
        }
    }

    private void PersonPersianBiographySource_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { DataContext: MetadataCreditPreview credit })
        {
            credit.ApplyPersianBiographySourceSelection();
            _identityMerge.SynchronizeFrom(credit);
        }
    }

    // Retry ONLY the English IMDb biography. No photos, dates, or manual selections are overwritten.
    private async void RetryImdbBiography_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MetadataCreditPreview person }) return;
        var button = sender as Button;
        if (button is not null) button.IsEnabled = false;
        try
        {
            person.PersonRefreshStatus = "در حال دریافت بیوگرافی IMDb…";
            if (string.IsNullOrWhiteSpace(person.ImdbPersonId) && person.TmdbPersonId is > 0 && _tmdbPersian is not null)
                person.ImdbPersonId = await _tmdbPersian.GetPersonImdbIdAsync(person.TmdbPersonId.Value, CancellationToken.None);
            if (string.IsNullOrWhiteSpace(person.ImdbPersonId))
            {
                person.PersonRefreshStatus = "شناسه IMDb شخص پیدا نشد؛ دریافت بیوگرافی ممکن نیست.";
                return;
            }
            await using var browser = new ImdbNextDataBrowser();
            var fetched = await ImdbPersonBiographyProvider.GetBiographyAsync(person.ImdbPersonId, browser, CancellationToken.None);
            if (string.IsNullOrWhiteSpace(fetched))
            {
                person.PersonRefreshStatus = "بیوگرافی در پاسخ IMDb پیدا نشد؛ اطلاعات قبلی حفظ شدند.";
                return;
            }
            person.ImdbBiography = fetched;
            // A new person should default back to IMDb when a previously missing
            // IMDb biography is retrieved explicitly. Preserve manual selections.
            if (!person.IsExistingPerson && person.SelectedBiographySource != "دستی")
                person.SelectedBiographySource = "IMDb";
            if (person.SelectedBiographySource == "IMDb") person.ApplyBiographySourceSelection();
            person.NotifyPersonDetailsChanged();
            person.PersonRefreshStatus = "بیوگرافی IMDb دریافت شد. برای ذخیره آن، منبع IMDb را انتخاب کرده و ذخیره نهایی را تأیید کنید.";
        }
        catch (Exception ex)
        {
            person.PersonRefreshStatus = "خطا در دریافت بیوگرافی IMDb: " + ex.Message;
        }
        finally
        {
            if (button is not null) button.IsEnabled = true;
        }
    }

    private async void FetchEnglishDeathCauseFromImdb_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not MetadataCreditPreview person) return;
        if (!string.IsNullOrWhiteSpace(person.DeathCause))
        {
            person.PersonRefreshStatus = "عنوان انگلیسی دلیل فوت از قبل ثبت شده است؛ برای جلوگیری از بازنویسی، مقدار موجود حفظ شد. در صورت نیاز ابتدا آن را پاک کنید.";
            return;
        }

        button.IsEnabled = false;
        try
        {
            // A valid IMDb nm ID is required. TMDB is only used to resolve that IMDb ID,
            // never as a source for either death-cause title.
            if (string.IsNullOrWhiteSpace(person.ImdbPersonId) && person.TmdbPersonId is > 0 && _tmdbPersian is not null)
                person.ImdbPersonId = await _tmdbPersian.GetPersonImdbIdAsync(person.TmdbPersonId.Value, CancellationToken.None);
            if (string.IsNullOrWhiteSpace(person.ImdbPersonId))
            {
                person.PersonRefreshStatus = "شناسه IMDb این شخص موجود نیست؛ عنوان انگلیسی تغییر نکرد.";
                return;
            }

            await using var browser = new ImdbNextDataBrowser();
            var facts = await ImdbPersonFactsProvider.GetAsync(person.ImdbPersonId, browser, CancellationToken.None);
            if (string.IsNullOrWhiteSpace(facts.DeathCause))
            {
                person.PersonRefreshStatus = "IMDb دلیل فوت صریحی برای این شخص ارائه نکرد؛ هیچ مقداری حدس زده یا ترجمه نشد.";
                return;
            }

            // Only fill an empty English title. The Persian title must always be typed by the user.
            if (string.IsNullOrWhiteSpace(person.DeathCause))
            {
                person.DeathCause = facts.DeathCause.Trim();
                // Explicitly requested provider fill should also persist for people already in the database.
                person.DeathCauseEdited = true;
                person.PersonRefreshStatus = "عنوان انگلیسی دلیل فوت از IMDb دریافت شد. عنوان فارسی را در صورت نیاز دستی وارد کنید؛ ثبت نهایی هر دو عنوان را ذخیره می‌کند.";
            }
        }
        catch (Exception ex)
        {
            person.PersonRefreshStatus = "دریافت دلیل فوت از IMDb ناموفق بود؛ عنوان‌های قبلی حفظ شدند: " + ex.Message;
        }
        finally { button.IsEnabled = true; }
    }

    private void PersonDeathCause_TextChanged(object sender, TextChangedEventArgs e)
    {
        // WPF also raises TextChanged for binding initialization. Only a focused user edit
        // updates an already-saved person's basic information during final import.
        if (sender is TextBox box && box.IsKeyboardFocusWithin && box.DataContext is MetadataCreditPreview credit)
            credit.DeathCauseEdited = true;
        PersonDetails_TextChanged(sender, e);
    }

    private void PersonDeathCauseLocalized_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox box && box.IsKeyboardFocusWithin && box.DataContext is MetadataCreditPreview credit)
            credit.DeathCauseLocalizedEdited = true;
        PersonDetails_TextChanged(sender, e);
    }

    private void ConfirmExistingBiographyChange_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MetadataCreditPreview person }) return;
        if (!person.IsExistingPerson)
        {
            person.PersonRefreshStatus = "شخص جدید است؛ بیوگرافی انتخابی هنگام ثبت نهایی ذخیره می‌شود.";
            return;
        }
        if (string.IsNullOrWhiteSpace(person.Biography) && string.IsNullOrWhiteSpace(person.BiographyPersian))
        {
            person.PersonRefreshStatus = "بیوگرافی انتخاب‌شده خالی است؛ هیچ تغییری ثبت نشد.";
            return;
        }
        var confirm = MessageBox.Show("تنها بیوگرافی انگلیسی و فارسی انتخابی برای شخص موجود هنگام ذخیره نهایی به‌روزرسانی شود؟ سایر مشخصات تغییر نمی‌کنند.",
            "تأیید تغییر بیوگرافی", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        person.ExistingBiographyUpdateRequested = true;
        person.PersonRefreshStatus = "تغییر بیوگرافی تأیید شد؛ پس از ذخیره نهایی اعمال خواهد شد.";
    }

    private void PersonBiographySource_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { DataContext: MetadataCreditPreview credit })
        {
            credit.ApplyBiographySourceSelection();
            _identityMerge.SynchronizeFrom(credit);
        }
    }

    private void AutoLinkPeople_Click(object sender, RoutedEventArgs e)
    {
        var count = _identityMerge.AutoLinkPeople();
        ApplyPeopleFilter();
        PeopleMergeStatus.Text = count == 0
            ? "هویت تکراری جدید با شناسه مشترک پیدا نشد. برای نام‌های متفاوت می‌توانید دو ردیف را با Ctrl انتخاب کنید."
            : $"{count} اتصال هویت انجام شد؛ نام و مشخصات فرد مشترک است، اما نقش‌ها جدا مانده‌اند.";
    }

    private void LinkSelectedPeople_Click(object sender, RoutedEventArgs e)
    {
        var selected = CreditsGrid.SelectedItems.Cast<MetadataCreditPreview>().ToArray();
        if (selected.Length < 2)
        {
            PeopleMergeStatus.Text = "برای ادغام هویت، حداقل دو ردیف را با نگه‌داشتن Ctrl انتخاب کنید.";
            return;
        }
        var names = string.Join("، ", selected.Take(5).Select(x => x.NameEnglish));
        if (MessageBox.Show($"هویت {selected.Length} ردیف به یک شخص متصل شود؟\n{names}\n\nنقش‌ها/سمت‌ها جدا باقی می‌مانند و مشخصات شخصی در تمام ردیف‌ها یکسان می‌شوند.",
            "تأیید پیوند اشخاص", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (!_identityMerge.LinkPeople(selected, out var error))
        {
            PeopleMergeStatus.Text = error;
            MessageBox.Show(error, "ادغام انجام نشد", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ApplyPeopleFilter();
        PeopleMergeStatus.Text = $"هویت {selected.Length} ردیف متصل شد. ویرایش نام، عکس یا بیوگرافی در یک ردیف روی بقیه هم اعمال می‌شود.";
    }

    private void AutoMergeCompanies_Click(object sender, RoutedEventArgs e)
    {
        CompaniesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        CompaniesGrid.CommitEdit(DataGridEditingUnit.Row, true);
        var count = _identityMerge.AutoMergeCompanies();
        CompaniesGrid.Items.Refresh();
        CompaniesMergeStatus.Text = count == 0
            ? "شرکت تکراری دیگری با شناسه قطعی یکسان پیدا نشد. موارد مشابه با نام متفاوت را دستی انتخاب کنید."
            : $"{count} شرکت تکراری ادغام شد؛ نام‌ها و لوگوهای IMDb/TMDB برای انتخاب باقی هستند.";
    }

    private void MergeSelectedCompanies_Click(object sender, RoutedEventArgs e)
    {
        CompaniesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        CompaniesGrid.CommitEdit(DataGridEditingUnit.Row, true);
        var chosen = CompaniesGrid.SelectedItems.Cast<ProductionCompanyPreview>().ToArray();
        if (chosen.Length < 2)
        {
            CompaniesMergeStatus.Text = "دو یا چند شرکت را با Ctrl انتخاب کنید.";
            return;
        }
        var names = string.Join("، ", chosen.Select(x => x.NameEnglish));
        if (MessageBox.Show($"آیا این شرکت‌ها واقعاً یک شرکت هستند؟\n{names}\n\nاطلاعات IMDb/TMDB یکجا نگهداری می‌شوند و فقط یک شرکت ذخیره خواهد شد.",
            "تأیید ادغام شرکت‌ها", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (!_identityMerge.MergeCompanies(chosen, out var error))
        {
            CompaniesMergeStatus.Text = error;
            MessageBox.Show(error, "ادغام انجام نشد", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        CompaniesGrid.Items.Refresh();
        CompaniesMergeStatus.Text = $"{chosen.Length} ردیف در یک شرکت ادغام شد. نام و لوگوی نهایی را قبل از ذخیره بررسی کنید.";
    }

    private void CompaniesGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        // A manually entered English name must not be overwritten by ApplySourceSelection
        // when moving between wizard steps or confirming the import.
        if (e.Row.Item is ProductionCompanyPreview company && e.EditingElement is TextBox &&
            e.Column is DataGridBoundColumn { Binding: Binding binding } &&
            binding.Path?.Path == nameof(ProductionCompanyPreview.NameEnglish))
            company.SelectedNameSource = "Manual";
    }

    private void CompanySource_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { DataContext: ProductionCompanyPreview company })
        {
            company.ApplySourceSelection();
        }
    }

    private async Task<bool> SaveCurrentDraftAsync()
    {
        try
        {
            await MetadataImportDraftStore.SaveAsync(Preview);
            return true;
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(
                $"ذخیره پیش‌نویس انجام نشد: {ex.Message}", "Metadata Draft",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void UpdateStepButtons()
    {
        if (ImportSteps is null) return;
        PreviousStepButton.IsEnabled = ImportSteps.SelectedIndex > 0;
        NextStepButton.Visibility = ImportSteps.SelectedIndex < ImportSteps.Items.Count - 1
            ? Visibility.Visible : Visibility.Collapsed;
        ConfirmButton.Visibility = ImportSteps.SelectedIndex == ImportSteps.Items.Count - 1
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ImportSteps_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || e.Source != ImportSteps) return;
        await SaveCurrentDraftAsync();
        UpdateStepButtons();
        if (ImportSteps.SelectedIndex == ImportSteps.Items.Count - 1) RefreshPreSaveChecks();
    }

    private async void NextStep_Click(object sender, RoutedEventArgs e)
    {
        FieldsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        FieldsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        CreditsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        CreditsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        CompaniesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        CompaniesGrid.CommitEdit(DataGridEditingUnit.Row, true);
        foreach (var credit in Preview.Credits) credit.ApplySourceSelection();
        foreach (var company in Preview.Companies) company.ApplySourceSelection();
        await SaveCurrentDraftAsync();
        if (ImportSteps.SelectedIndex < ImportSteps.Items.Count - 1)
            ImportSteps.SelectedIndex++;
    }

    private void PreviousStep_Click(object sender, RoutedEventArgs e)
    {
        if (ImportSteps.SelectedIndex > 0) ImportSteps.SelectedIndex--;
    }

    private async void SaveDraftAndClose_Click(object sender, RoutedEventArgs e)
    {
        // Commit the focused cell before serializing; otherwise its latest edit may be lost.
        FieldsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        FieldsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        CreditsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        CreditsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        CompaniesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        CompaniesGrid.CommitEdit(DataGridEditingUnit.Row, true);
        foreach (var credit in Preview.Credits) credit.ApplySourceSelection();
        foreach (var company in Preview.Companies) company.ApplySourceSelection();
        // Do not close on an I/O error: otherwise the user can lose unsaved selections.
        if (await SaveCurrentDraftAsync()) DialogResult = false;
    }

    private void FieldsGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
    {
        if (e.Row.Item is MetadataImportFieldPreview field && field.Candidates.Count == 0)
            e.Cancel = true;
    }

    private void FieldsGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.Row.Item is not MetadataImportFieldPreview field || e.EditingElement is not TextBox editor) return;
        var value = editor.Text?.Trim();
        if (e.Column.DisplayIndex == 1)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            field.SelectedProvider = "Manual";
            field.SelectedValue = value;
            return;
        }
        if (e.Column.DisplayIndex == 2 && !string.IsNullOrWhiteSpace(value))
        {
            var candidate = field.Candidates.FirstOrDefault(x =>
                string.Equals(x.Provider, value, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(x.Value));
            if (candidate is null)
            {
                field.SelectedProvider = "Manual";
                return;
            }
            field.SelectedProvider = candidate.Provider;
            field.SelectedValue = candidate.Value;
        }
    }


    private void PersianTitle_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox { IsKeyboardFocusWithin: true, DataContext: MetadataImportFieldPreview field }
            && field.FieldKey == "TitlePersian")
        {
            field.SelectedProvider = "Manual";
            field.IsUserLocked = true;
        }
    }

    private void CandidateCell_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.Tag is not MetadataImportFieldPreview field ||
            button.DataContext is not MetadataFieldCandidate candidate ||
            string.IsNullOrWhiteSpace(candidate.Value))
            return;

        // Candidate ownership and notifications keep English/Persian rows independent.
        field.SelectCandidate(candidate);
    }


    private void SetPersianPosterUrl_Click(object sender, RoutedEventArgs e)
    {
        var url = ManualPersianPosterUrl.Text.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            uri.Host is not ("image.tmdb.org" or "m.media-amazon.com" or "images-na.ssl-images-amazon.com") ||
            !new[] { ".jpg", ".jpeg", ".png", ".webp" }.Contains(
                Path.GetExtension(uri.AbsolutePath), StringComparer.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "لینک مستقیم HTTPS تصویر JPG، PNG یا WEBP از TMDB/IMDb را وارد کنید.",
                "پوستر فارسی", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var field = Preview.Fields.FirstOrDefault(x => x.FieldKey == "PosterPersian");
        if (field is null) return;
        field.SelectedProvider = "Manual";
        field.SelectedValue = url;
        field.IsUserLocked = true;
    }

    private void SelectedImage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not MetadataImportFieldPreview field) return;
        // Selection remains per image row (English poster, Persian poster, backdrop).
        if (field.Candidates.Count == 1)
        {
            field.SelectedProvider = field.Candidates[0].Provider;
            field.SelectedValue = field.Candidates[0].Value;
        }
        ImagesGrid.Items.Refresh();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private bool RefreshPreSaveChecks()
    {
        // Run while the editable preview is still open; no database writes here.
        foreach (var person in Preview.Credits) person.ApplySourceSelection();
        var errors = new List<string>();
        foreach (var financial in Preview.Fields.Where(x => x.FieldKey is "Budget" or "Revenue"))
            if (!string.IsNullOrWhiteSpace(financial.SelectedValue) && MovieBudgetValue.Parse(financial.SelectedValue) is null)
                errors.Add($"{financial.DisplayName} معتبر نیست؛ در تب فیلم منبع را دوباره انتخاب کنید.");
        if (!Preview.CanImport) errors.Add("عنوان انگلیسی یا یکی از فیلدهای الزامی انتخاب نشده است؛ تب فیلم را بررسی کنید.");
        if (Preview.ExpiresUtc <= DateTime.UtcNow) errors.Add("مهلت پیش‌نمایش تمام شده است؛ اطلاعات فیلم را دوباره دریافت کنید.");
        if (Preview.ReferenceDataVersion < 1) errors.Add("پیش‌نویس فاقد شناسهٔ موجودیت‌هاست؛ اطلاعات فیلم را دوباره دریافت کنید.");
        var featured = Preview.Credits.Where(x => x.IsSelected && x.IsTopStar).ToArray();
        if (featured.Length > 3 || featured.Any(x => !x.IsCast))
            errors.Add("حداکثر سه بازیگر را به‌عنوان بازیگر اصلی انتخاب کنید.");
        var unnamed = Preview.Credits.Where(x => x.IsSelected && string.IsNullOrWhiteSpace(x.NameEnglish)).ToArray();
        foreach (var person in unnamed)
        {
            var label = new[] { person.ImdbNameEnglish, person.TmdbNameEnglish, person.NamePersian, person.ImdbPersonId }
                .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "شخص بدون نام";
            errors.Add($"نام انتخابی خالی: {label} — منبع نام را اصلاح کنید یا تیک ذخیرهٔ شخص را بردارید.");
        }
        PreSaveStatus.Text = errors.Count == 0
            ? "بررسی اولیه موفق بود؛ خطای مسدودکننده‌ای در اطلاعات انتخابی پیدا نشد. ذخیره هنوز انجام نشده است."
            : $"ذخیره هنوز انجام نشده است. ابتدا {errors.Count} مورد زیر را اصلاح کنید:";
        PreSaveErrors.ItemsSource = errors;
        FixPeopleButton.Visibility = unnamed.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        return errors.Count == 0;
    }

    private void CheckBeforeSave_Click(object sender, RoutedEventArgs e) => RefreshPreSaveChecks();

    private void FixPeopleBeforeSave_Click(object sender, RoutedEventArgs e)
    {
        var person = Preview.Credits.FirstOrDefault(x => x.IsSelected && string.IsNullOrWhiteSpace(x.NameEnglish));
        ImportSteps.SelectedIndex = 3;
        PeopleSearchBox.Text = "";
        PeopleTypeFilter.SelectedIndex = 0;
        ShowAllCrewCheckBox.IsChecked = true;
        ApplyPeopleFilter();
        if (person is not null)
        {
            CreditsGrid.SelectedItem = person;
            CreditsGrid.ScrollIntoView(person);
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        FieldsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        FieldsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        CreditsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        CreditsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        CompaniesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        CompaniesGrid.CommitEdit(DataGridEditingUnit.Row, true);
        foreach (var credit in Preview.Credits) credit.ApplySourceSelection();
        foreach (var company in Preview.Companies) company.ApplySourceSelection();
        if (!RefreshPreSaveChecks())
        {
            ImportSteps.SelectedIndex = ImportSteps.Items.Count - 1;
            return;
        }
        var featured = Preview.Credits.Where(x => x.IsSelected && x.IsTopStar).ToArray();
        if (featured.Length > 3 || featured.Any(x => x.CreditType != "Cast"))
        {
            MovieManager.Localization.LocalizedMessageBox.Show(
                "حداکثر سه بازیگر (فقط Cast) را می‌توان به‌عنوان بازیگر اصلی انتخاب کرد.",
                "Metadata Preview", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!Preview.CanImport)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("عنوان انگلیسی معتبر انتخاب نشده است. ابتدا یک مقدار برای فیلد الزامی انتخاب کنید.",
                "Metadata Preview", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var missingPeople = Preview.Credits.Where(x => x.IsSelected)
            .Select(x => new { Name = x.NameEnglish ?? "شخص بدون نام", x.MissingFieldsSummary })
            .Where(x => x.MissingFieldsSummary.StartsWith("خالی در پیش‌نمایش", StringComparison.Ordinal))
            .ToArray();
        if (missingPeople.Length > 0)
        {
            var sample = string.Join("\n", missingPeople.Take(5).Select(x => x.Name + ": " + x.MissingFieldsSummary));
            var response = MovieManager.Localization.LocalizedMessageBox.Show(
                $"{missingPeople.Length} شخص دارای فیلدهای خالی در پیش‌نمایش هستند. پس از ذخیره خودکار تکمیل نمی‌شوند.\n{sample}\n\nبا همین اطلاعات ادامه می‌دهید؟",
                "بررسی اطلاعات ناقص", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (response != MessageBoxResult.Yes) return;
        }
        if (Preview.DetailedAwards is { } awards)
            Preview.DetailedAwards = new MovieAwardsPreview
            {
                ImdbId = awards.ImdbId, Items = _awardRows.Select(x => x.Source with { IsSelected = x.IsSelected }).ToArray(),
                Wins = awards.Wins, Nominations = awards.Nominations, OscarWins = awards.OscarWins, OscarNominations = awards.OscarNominations, Provider = awards.Provider,
                SourceUrl = awards.SourceUrl, RetrievedUtc = awards.RetrievedUtc, Warnings = awards.Warnings
            };
        DialogResult = true;
    }
}
