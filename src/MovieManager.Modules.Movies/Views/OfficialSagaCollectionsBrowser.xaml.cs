using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using MovieManager.Modules.Movies.Services;

namespace MovieManager.Modules.Movies.Views;

public partial class OfficialSagaCollectionsBrowser : UserControl
{
    private readonly MovieSagaCollectionBrowserService _browser = new();
    private CancellationTokenSource? _repairCancellation;
    private int _selectionVersion;
    private bool _loading;
    private bool _initialized;

    /// <summary>Optional internal collection ID to open when the browser loads.</summary>
    public int? InitialCollectionId { get; set; }

    public OfficialSagaCollectionsBrowser()
    {
        InitializeComponent();
        Loaded += Browser_Loaded;
        Unloaded += (_, _) => _repairCancellation?.Cancel();
    }

    private async void Browser_Loaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;
        await ReloadAsync(InitialCollectionId);
    }

    private async Task ReloadAsync(int? wantedId = null)
    {
        if (_loading) return;
        _loading = true;
        ReloadButton.IsEnabled = false;
        try
        {
            var currentId = wantedId ?? (OfficialCollectionsList.SelectedItem as MovieSagaCollectionBrowserService.SagaCard)?.Id;
            var cards = await _browser.GetCollectionsAsync();
            OfficialCollectionsList.ItemsSource = cards;
            var selected = cards.FirstOrDefault(x => x.Id == currentId) ?? cards.FirstOrDefault();
            OfficialCollectionsList.SelectedItem = selected;
            if (selected is null)
            {
                CollectionNameText.Text = "هنوز کالکشن رسمی ذخیره نشده است";
                CollectionEnglishText.Text = "";
                CollectionOverviewText.Text = "";
                CollectionTmdbText.Text = "";
                CollectionMovieCountText.Text = "";
                CollectionPosterPreview.Source = null;
                OfficialMoviesList.ItemsSource = null;
                FetchMembersButton.IsEnabled = false;
                BrowserStatusText.Text = "دکمه «بازیابی کالکشن‌های فیلم‌های من» را بزنید تا کالکشن‌های رسمی فیلم‌های دارای TMDB ID شناسایی و ثبت شوند.";
            }
            else
            {
                FetchMembersButton.IsEnabled = true;
                await SelectCollectionAsync(selected, false);
            }
        }
        catch (Exception ex)
        {
            BrowserStatusText.Text = "خطا در بارگذاری کالکشن‌ها: " + ex.Message;
        }
        finally
        {
            _loading = false;
            ReloadButton.IsEnabled = true;
        }
    }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await ReloadAsync();

    private async void OfficialCollection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || OfficialCollectionsList.SelectedItem is not MovieSagaCollectionBrowserService.SagaCard card)
            return;
        await SelectCollectionAsync(card, false);
    }

    private async Task SelectCollectionAsync(MovieSagaCollectionBrowserService.SagaCard card, bool includeOnline)
    {
        var version = ++_selectionVersion;
        FetchMembersButton.IsEnabled = false;
        BrowserStatusText.Text = includeOnline ? "در حال دریافت فهرست کامل اعضای کالکشن از TMDB…" : "در حال خواندن اعضای ذخیره‌شده…";
        try
        {
            var details = await _browser.GetDetailsAsync(card.Id, includeOnline);
            if (version != _selectionVersion) return;
            CollectionNameText.Text = details.Name;
            CollectionEnglishText.Text = details.EnglishName;
            CollectionTmdbText.Text = $"TMDB: {details.TmdbId}";
            CollectionOverviewText.Text = details.Description;
            SetImage(CollectionPosterPreview, details.PosterUri);
            OfficialMoviesList.ItemsSource = details.Movies;
            CollectionMovieCountText.Text = $"فیلم‌های مجموعه: {details.Movies.Count}";
            MemberHelpText.Text = details.HasOfficialParts
                ? "فیلم‌های موجود و ناموجود کتابخانه از فهرست رسمی TMDB تفکیک شده‌اند. روی فیلم موجود دوبار کلیک کنید تا جزئیات آن باز شود."
                : "فقط فیلم‌هایی که در کتابخانه به این کالکشن متصل شده‌اند نمایش داده می‌شوند؛ برای دریافت تمام قسمت‌های رسمی دکمه بالا را بزنید.";
            BrowserStatusText.Text = details.HasOfficialParts
                ? $"فهرست رسمی دریافت شد. {details.Movies.Count(x => x.IsInLibrary)} فیلم در کتابخانه موجود است."
                : $"{details.Movies.Count} فیلم متصل به این کالکشن در دیتابیس موجود است.";
        }
        catch (Exception ex)
        {
            if (version != _selectionVersion) return;
            BrowserStatusText.Text = "دریافت اعضا ناموفق بود: " + ex.Message;
            if (includeOnline)
                MessageBox.Show(ex.Message, "دریافت از TMDB", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (version == _selectionVersion) FetchMembersButton.IsEnabled = true;
        }
    }

    private async void FetchMembers_Click(object sender, RoutedEventArgs e)
    {
        if (OfficialCollectionsList.SelectedItem is MovieSagaCollectionBrowserService.SagaCard card)
            await SelectCollectionAsync(card, true);
    }

    private void Movie_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (OfficialMoviesList.SelectedItem is not MovieSagaCollectionBrowserService.SagaMovieCard
            { LocalMovieId: int movieId }) return;
        var window = new MovieDetailsWindow(movieId)
        {
            Owner = Window.GetWindow(this)
        };
        window.ShowDialog();
    }

    private void CancelRepair_Click(object sender, RoutedEventArgs e) => _repairCancellation?.Cancel();

    private async void Repair_Click(object sender, RoutedEventArgs e)
    {
        if (_repairCancellation is not null) return;
        using var source = new CancellationTokenSource();
        _repairCancellation = source;
        RepairButton.IsEnabled = false;
        CancelRepairButton.IsEnabled = true;
        var success = 0;
        var notFound = 0;
        var failed = 0;
        try
        {
            var ids = await _browser.FindMoviesNeedingSyncAsync(source.Token);
            var total = ids.Count;
            var sync = new MovieSagaCollectionSyncService();
            for (var i = 0; i < total; i++)
            {
                source.Token.ThrowIfCancellationRequested();
                BrowserStatusText.Text = $"بررسی کالکشن فیلم {i + 1} از {total}… ثبت‌شده: {success}، بدون کالکشن: {notFound}، خطا: {failed}";
                try
                {
                    await sync.SyncAsync(ids[i], source.Token);
                    success++;
                }
                catch (OperationCanceledException) when (source.IsCancellationRequested) { throw; }
                catch (InvalidOperationException ex) when (ex.Message.Contains("کالکشن رسمی ثبت نکرده", StringComparison.Ordinal))
                {
                    notFound++;
                }
                catch (Exception ex)
                {
                    failed++;
                    System.Diagnostics.Trace.TraceWarning($"Saga repair movie {ids[i]} failed: {ex.Message}");
                }
            }
            await ReloadAsync();
            BrowserStatusText.Text = $"بازیابی تمام شد: {success} کالکشن فیلم ثبت شد، {notFound} فیلم کالکشن رسمی ندارند، {failed} مورد خطا داشت.";
        }
        catch (OperationCanceledException)
        {
            await ReloadAsync();
            BrowserStatusText.Text = $"بازیابی لغو شد. {success} مورد ذخیره شد و از بین نرفته است.";
        }
        catch (Exception ex)
        {
            BrowserStatusText.Text = "بازیابی کالکشن‌ها ناموفق بود: " + ex.Message;
        }
        finally
        {
            _repairCancellation = null;
            RepairButton.IsEnabled = true;
            CancelRepairButton.IsEnabled = false;
        }
    }

    private static void SetImage(Image target, string? source)
    {
        target.Source = null;
        if (string.IsNullOrWhiteSpace(source)) return;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 340;
            bitmap.UriSource = File.Exists(source)
                ? new Uri(Path.GetFullPath(source), UriKind.Absolute)
                : new Uri(source, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            target.Source = bitmap;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UriFormatException)
        {
            // Missing artwork never blocks browsing the collection.
        }
    }
}
