using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Net.Http;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using MovieManager.Modules.Metadata.Models;
using MovieManager.Modules.Metadata.Providers;
using MovieManager.Modules.Metadata.Services;
using MovieManager.Modules.Settings.Services;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace MovieManager.Modules.Metadata.Views;

public partial class ImdbTop250View : UserControl
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private readonly ImdbTop250PreviewService _chartService;
    private readonly ObservableCollection<Top250Row> _allRows = [];
    private readonly ObservableCollection<Top250Row> _visibleRows = [];
    private bool _showingLocalRanks;

    public ImdbTop250View() : this(new ImdbTop250PreviewService()) { }

    public ImdbTop250View(ImdbTop250PreviewService chartService)
    {
        InitializeComponent();
        _chartService = chartService;
        Top250Grid.ItemsSource = _visibleRows;
    }

    // The public IMDb chart and the user's saved ranks are deliberately separate.
    // Saved ranks come from MetadataRecords, the same source used by MovieImdbRankEditorService.
    // Reading and parsing after materialization avoids unsupported SQLite APPLY queries.
    public async Task LoadLibraryRanksAsync()
    {
        try
        {
            LibraryRanksButton.IsEnabled = false;
            StatusText.Text = "در حال خواندن رتبه‌های ثبت‌شدهٔ فیلم‌ها از کتابخانه…";
            await using var db = DatabaseBootstrapper.CreateContext();
            var movies = await db.Movies.AsNoTracking()
                .Where(x => x.ImdbId != null && x.ImdbId != "")
                .Select(x => new
                {
                    x.Id, x.ImdbId, x.TitleOriginal, x.TitleLocalized, x.ReleaseYear,
                    x.ImdbRating, x.PosterPath, x.BackdropPath
                })
                .ToListAsync();
            // Poster and backdrop are independent asset types. Never substitute a portrait
            // poster for a missing/invalid landscape backdrop.
            var movieIds = movies.Select(x => x.Id).ToArray();
            var artwork = await db.PosterAssets.AsNoTracking()
                .Where(x => x.CatalogType == "Movie" && movieIds.Contains(x.CatalogItemId))
                .OrderByDescending(x => x.DownloadedUtc).ThenByDescending(x => x.Id)
                .Select(x => new { x.CatalogItemId, x.AssetType, x.LanguageCode, x.LocalPath, x.Width, x.Height })
                .ToListAsync();
            var artworkByMovie = artwork.GroupBy(x => x.CatalogItemId)
                .ToDictionary(x => x.Key, x => x.ToArray());
            var rankRecords = await db.MetadataRecords.AsNoTracking()
                .Where(x => x.CatalogType == "Movie" && x.FieldName == "ImdbTopRank")
                .Select(x => new { x.Id, x.CatalogItemId, x.FieldValue, x.Provider, x.RetrievedUtc })
                .ToListAsync();

            // The newest record wins, including a deliberately cleared (empty) rank.
            var latestByMovie = rankRecords
                .GroupBy(x => x.CatalogItemId)
                .ToDictionary(x => x.Key, x => x.OrderByDescending(y => y.RetrievedUtc)
                    .ThenByDescending(y => y.Id).First());
            var ranked = new List<(ImdbTop250EntryPreview Entry, string Provider,
                string? PosterFa, string? PosterEn, string? Backdrop)>();
            foreach (var movie in movies)
            {
                if (string.IsNullOrWhiteSpace(movie.ImdbId) ||
                    !latestByMovie.TryGetValue(movie.Id, out var record) ||
                    !int.TryParse(record.FieldValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rank) ||
                    rank is < 1 or > 250)
                    continue;

                var imdbId = movie.ImdbId.Trim();
                if (!System.Text.RegularExpressions.Regex.IsMatch(imdbId, @"^tt[0-9]{5,12}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    continue;

                var title = string.IsNullOrWhiteSpace(movie.TitleLocalized) ? movie.TitleOriginal : movie.TitleLocalized!;
                artworkByMovie.TryGetValue(movie.Id, out var assets);
                var persianPoster = assets?.Where(x => x.AssetType == "Poster" &&
                        string.Equals(x.LanguageCode, "fa", StringComparison.OrdinalIgnoreCase))
                    .Select(x => ResolveArtworkPath(x.LocalPath)).FirstOrDefault(x => x is not null);
                var englishPoster = assets?.Where(x => x.AssetType == "Poster" &&
                        string.Equals(x.LanguageCode, "en", StringComparison.OrdinalIgnoreCase))
                    .Select(x => ResolveArtworkPath(x.LocalPath)).FirstOrDefault(x => x is not null);
                englishPoster ??= ResolveArtworkPath(movie.PosterPath);
                // If the saved record has no language tag, it is a fallback only.
                englishPoster ??= assets?.Where(x => x.AssetType == "Poster")
                    .Select(x => ResolveArtworkPath(x.LocalPath)).FirstOrDefault(x => x is not null);
                var backdrop = assets?.Where(x => x.AssetType == "Backdrop" &&
                        IsLandscapeBackdrop(x.LocalPath, x.Width, x.Height, englishPoster, persianPoster))
                    .Select(x => ResolveArtworkPath(x.LocalPath)).FirstOrDefault(x => x is not null);
                backdrop ??= IsLandscapeBackdrop(movie.BackdropPath, null, null, englishPoster, persianPoster)
                    ? ResolveArtworkPath(movie.BackdropPath) : null;
                ranked.Add((new ImdbTop250EntryPreview(
                    rank, imdbId, title, movie.ReleaseYear, movie.ImdbRating, null,
                    $"https://www.imdb.com/title/{imdbId}/"),
                    string.IsNullOrWhiteSpace(record.Provider) ? "ثبت‌شده" : record.Provider,
                    persianPoster, englishPoster, backdrop));
            }

            _showingLocalRanks = true;
            _allRows.Clear();
            foreach (var item in ranked.OrderBy(x => x.Entry.Rank).ThenBy(x => x.Entry.Title))
            {
                var row = new Top250Row(item.Entry, null, "کتابخانه · " + item.Provider, true);
                row.PosterFaUrl = item.PosterFa;
                row.PosterEnUrl = item.PosterEn;
                row.PosterUrl = item.PosterEn ?? item.PosterFa;
                row.BackdropUrl = item.Backdrop;
                row.PrimaryPosterLanguage = item.PosterFa is not null ? "fa" : "en";
                _allRows.Add(row);
            }
            ApplyFilter();
            StatusText.Text = _allRows.Count > 0
                ? $"{_allRows.Count} فیلم با رتبهٔ ۱ تا ۲۵۰ در کتابخانه ثبت شده است. این رتبه‌ها مقادیر ذخیره‌شده‌اند، نه تأیید فهرست زندهٔ IMDb."
                : "هنوز فیلمی با رتبهٔ معتبر IMDb Top 250 در کتابخانه ثبت نشده است. در ویرایش فیلم، رتبه را ذخیره کن و این دکمه را بزن.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "خواندن رتبه‌های کتابخانه ناموفق بود: " + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "رتبه‌های کتابخانه", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            LibraryRanksButton.IsEnabled = true;
            UpdateImportState();
        }
    }

    // Display valid local images and TMDB relative paths; ignore stale local files.
    private static string? ResolveArtworkPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var value = raw.Trim();
        if (File.Exists(value)) return value;
        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute) &&
            (absolute.Scheme == Uri.UriSchemeHttps || absolute.Scheme == Uri.UriSchemeHttp))
            return absolute.ToString();
        if (value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal) &&
            !value.Contains('\\') && value.IndexOf('/', 1) < 0)
            return "https://image.tmdb.org/t/p/w780" + value;
        return null;
    }

    private static bool IsLandscapeBackdrop(string? raw, int? width, int? height,
        string? englishPoster, string? persianPoster)
    {
        var path = ResolveArtworkPath(raw);
        if (path is null || string.Equals(path, englishPoster, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, persianPoster, StringComparison.OrdinalIgnoreCase)) return false;
        if (width is > 0 && height is > 0) return width.Value >= height.Value * 1.2;
        if (!File.Exists(path)) return true; // Remote TMDB URL: source type determines its role.
        try
        {
            using var stream = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            return frame.PixelWidth >= frame.PixelHeight * 1.2;
        }
        catch { return false; }
    }

    private async void LibraryRanks_Click(object sender, RoutedEventArgs e) => await LoadLibraryRanksAsync();

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            RefreshButton.IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Retrieving the publicly available IMDb Top 250 chart…");
            var preview = await _chartService.GetPreviewAsync();
            _showingLocalRanks = false;
            _allRows.Clear();
            IReadOnlyDictionary<string, ImdbTop250RankChange> changes =
                new Dictionary<string, ImdbTop250RankChange>(StringComparer.OrdinalIgnoreCase);
            string historyStatus = "";
            if (preview.Entries.Count > 0)
            {
                try
                {
                    await using var historyDb = DatabaseBootstrapper.CreateContext();
                    var history = new ImdbTop250HistoryService(historyDb);
                    changes = await history.RecordAndCompareAsync(preview);
                    var captures = await history.GetCaptureCountAsync();
                    historyStatus = $" · rank history captures: {captures}";
                }
                catch (Exception historyError)
                {
                    historyStatus = " · history could not be saved: " + historyError.Message;
                }
            }
            foreach (var entry in preview.Entries)
            {
                changes.TryGetValue(entry.ImdbId, out var change);
                _allRows.Add(new Top250Row(entry, change));
            }
            ApplyFilter();
            var warning = preview.Warnings.Count == 0 ? "" : " Warnings: " + string.Join(" | ", preview.Warnings);
            StatusText.Text = $"فهرست رسمی IMDb: دریافت {_allRows.Count} از ۲۵۰ فیلم · {preview.RetrievedUtc.ToLocalTime():g}{historyStatus}.{warning}";
            if (preview.Entries.Count == 0 && preview.Warnings.Count > 0)
                MovieManager.Localization.LocalizedMessageBox.Show(string.Join(Environment.NewLine, preview.Warnings), "IMDb Top 250", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Chart refresh failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "IMDb Top 250", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { RefreshButton.IsEnabled = true; UpdateImportState(); }
    }

    private async void LoadPosters_Click(object sender, RoutedEventArgs e)
    {
        if (_allRows.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Refresh the IMDb chart first.", "TMDB posters", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var settings = await new SettingsService().LoadAsync();
            var apiKey = !string.IsNullOrWhiteSpace(settings.TmdbApiKey)
                ? settings.TmdbApiKey.Trim()
                : Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY")?.Trim();
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("TMDB API Key is missing. Configure it in Settings > Providers first.");

            RefreshButton.IsEnabled = false;
            LoadPostersButtonState(false);
            var provider = new TmdbMovieProvider(_http, new TmdbOptions { ApiKey = apiKey, Language = "en-US" });
            var loaded = 0;
            var missing = 0;
            var total = _allRows.Count;

            // Deliberately sequential and throttled: avoid flooding TMDB with 250 parallel requests.
            foreach (var row in _allRows)
            {
                if (!string.IsNullOrWhiteSpace(row.PosterUrl)) { loaded++; continue; }
                StatusText.Text = $"Finding TMDB poster {loaded + missing + 1}/{total}: {row.Title}…";
                try
                {
                    var results = await provider.SearchAsync(row.Title, row.Year);
                    var match = results
                        .Select(x => new
                        {
                            Candidate = x,
                            TitleMatch = string.Equals(NormalizeTitle(x.Title), NormalizeTitle(row.Title), StringComparison.OrdinalIgnoreCase),
                            YearDistance = YearDistance(x.ReleaseDate, row.Year)
                        })
                        .Where(x => !string.IsNullOrWhiteSpace(x.Candidate.PosterPath))
                        .OrderByDescending(x => x.TitleMatch)
                        .ThenBy(x => x.YearDistance)
                        .ThenByDescending(x => x.Candidate.MatchConfidence)
                        .FirstOrDefault();

                    // Do not attach a poster unless title matches and release year is reasonably close.
                    if (match is not null && match.TitleMatch && match.YearDistance <= 1)
                    {
                        row.PosterUrl = match.Candidate.PosterPath;
                        row.PosterEnUrl ??= match.Candidate.PosterPath;
                        loaded++;
                    }
                    else missing++;
                }
                catch
                {
                    missing++;
                }
                Top250Grid.Items.Refresh();
                await Task.Delay(180);
            }

            StatusText.Text = $"TMDB poster lookup complete · found {loaded}, not matched {missing}. Posters are preview-only and were not saved to the library.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "TMDB posters", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("TMDB poster lookup could not be started.");
        }
        finally
        {
            RefreshButton.IsEnabled = true;
            LoadPostersButtonState(true);
        }
    }

    private async void LoadBilingualArtwork_Click(object sender, RoutedEventArgs e)
    {
        if (_allRows.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Refresh the IMDb chart first.", "TMDB artwork", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var settings = await new SettingsService().LoadAsync();
            var apiKey = !string.IsNullOrWhiteSpace(settings.TmdbApiKey)
                ? settings.TmdbApiKey.Trim()
                : Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY")?.Trim();
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("TMDB API Key is missing. Configure it in Settings > Providers first.");

            RefreshButton.IsEnabled = false;
            LoadPostersButtonState(false);
            var faProvider = new TmdbMovieProvider(_http, new TmdbOptions { ApiKey = apiKey, Language = "fa-IR" });
            var enProvider = new TmdbMovieProvider(_http, new TmdbOptions { ApiKey = apiKey, Language = "en-US" });
            var found = 0;
            var missing = 0;

            foreach (var row in _allRows)
            {
                StatusText.Text = $"Loading bilingual artwork {found + missing + 1}/{_allRows.Count}: {row.Title}…";
                try
                {
                    var fa = await FindArtworkAsync(faProvider, row);
                    var en = await FindArtworkAsync(enProvider, row);
                    if (fa is not null)
                    {
                        row.PosterFaUrl = fa.PosterPath;
                        row.BackdropUrl ??= fa.BackdropPath;
                    }
                    if (en is not null)
                    {
                        row.PosterEnUrl = en.PosterPath;
                        row.BackdropUrl ??= en.BackdropPath;
                    }
                    row.PrimaryPosterLanguage = !string.IsNullOrWhiteSpace(row.PosterFaUrl) ? "fa" : "en";
                    if (fa is not null || en is not null) found++; else missing++;
                }
                catch { missing++; }
                Top250Grid.Items.Refresh();
                await Task.Delay(180);
            }

            StatusText.Text = $"Bilingual artwork lookup complete · matched {found}, not matched {missing}. Nothing was imported into the library.";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "TMDB artwork", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Bilingual artwork lookup could not be started.");
        }
        finally
        {
            RefreshButton.IsEnabled = true;
            LoadPostersButtonState(true);
        }
    }

    private async Task<MovieMetadata?> FindArtworkAsync(TmdbMovieProvider provider, Top250Row row)
    {
        var results = await provider.SearchAsync(row.Title, row.Year);
        var match = results
            .Select(x => new { Candidate = x, TitleMatch = string.Equals(NormalizeTitle(x.Title), NormalizeTitle(row.Title), StringComparison.OrdinalIgnoreCase), YearDistance = YearDistance(x.ReleaseDate, row.Year) })
            .Where(x => x.TitleMatch && x.YearDistance <= 1 && !string.IsNullOrWhiteSpace(x.Candidate.ProviderId))
            .OrderBy(x => x.YearDistance).ThenByDescending(x => x.Candidate.MatchConfidence).FirstOrDefault();
        if (match is null) return null;
        return await provider.GetByIdAsync(match.Candidate.ProviderId);
    }

    private async void SaveArtwork_Click(object sender, RoutedEventArgs e)
    {
        var rows = _allRows.Where(x => !string.IsNullOrWhiteSpace(x.PosterFaUrl) || !string.IsNullOrWhiteSpace(x.PosterEnUrl) || !string.IsNullOrWhiteSpace(x.BackdropUrl)).ToArray();
        if (rows.Length == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Load bilingual artwork first.", "Save artwork", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            RefreshButton.IsEnabled = false;
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MovieManager", "Artwork", "IMDb-Top250");
            var saved = 0;
            foreach (var row in rows)
            {
                var folder = Path.Combine(root, SafeFileName(row.ImdbId));
                Directory.CreateDirectory(folder);
                row.LocalPosterFaPath = await DownloadTmdbImageAsync(row.PosterFaUrl, Path.Combine(folder, "poster-fa"));
                row.LocalPosterEnPath = await DownloadTmdbImageAsync(row.PosterEnUrl, Path.Combine(folder, "poster-en"));
                row.LocalBackdropPath = await DownloadTmdbImageAsync(row.BackdropUrl, Path.Combine(folder, "backdrop"));
                saved += new[] { row.LocalPosterFaPath, row.LocalPosterEnPath, row.LocalBackdropPath }.Count(x => !string.IsNullOrWhiteSpace(x));
            }
            StatusText.Text = $"Saved {saved} artwork files locally · {root}";
            MovieManager.Localization.LocalizedMessageBox.Show($"Saved {saved} images.\n\n{root}\n\nThe selected primary poster language is kept in this preview session; no movie record was created.", "Artwork saved", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Save artwork", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { RefreshButton.IsEnabled = true; }
    }

    private async void ImportArtworkToLibrary_Click(object sender, RoutedEventArgs e)
    {
        var selected = _allRows.Where(x => x.IsSelected &&
            (!string.IsNullOrWhiteSpace(x.PosterFaUrl) || !string.IsNullOrWhiteSpace(x.PosterEnUrl) || !string.IsNullOrWhiteSpace(x.BackdropUrl))).ToArray();
        if (selected.Length == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select movies and load their TMDB artwork first.", "Import artwork", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            RefreshButton.IsEnabled = false;
            var imported = 0;
            var skipped = 0;
            var failed = 0;
            var mediaRepository = new MediaRepository();
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MovieManager", "Artwork", "IMDb-Top250");

            foreach (var row in selected)
            {
                StatusText.Text = $"Attaching artwork {imported + skipped + failed + 1}/{selected.Length}: {row.Title}…";
                try
                {
                    int? movieId;
                    await using (var db = DatabaseBootstrapper.CreateContext())
                    {
                        movieId = await db.Movies.AsNoTracking()
                            .Where(x => x.ImdbId == row.ImdbId)
                            .Select(x => (int?)x.Id).FirstOrDefaultAsync();
                    }
                    if (movieId is null)
                    {
                        skipped++;
                        continue;
                    }

                    var folder = Path.Combine(root, SafeFileName(row.ImdbId));
                    Directory.CreateDirectory(folder);
                    row.LocalPosterFaPath ??= await DownloadTmdbImageAsync(row.PosterFaUrl, Path.Combine(folder, "poster-fa"));
                    row.LocalPosterEnPath ??= await DownloadTmdbImageAsync(row.PosterEnUrl, Path.Combine(folder, "poster-en"));
                    row.LocalBackdropPath ??= await DownloadTmdbImageAsync(row.BackdropUrl, Path.Combine(folder, "backdrop"));

                    // Import secondary artwork first; the selected primary poster is imported last
                    // so Movie.PosterPath points to the user's chosen language.
                    if (!string.IsNullOrWhiteSpace(row.LocalPosterFaPath) && row.PrimaryPosterLanguage != "fa")
                        await mediaRepository.ImportAsync("Movie", movieId.Value, "Poster", row.LocalPosterFaPath, "fa", sourceUrl: row.PosterFaUrl, sourceProvider: "TMDB");
                    if (!string.IsNullOrWhiteSpace(row.LocalPosterEnPath) && row.PrimaryPosterLanguage != "en")
                        await mediaRepository.ImportAsync("Movie", movieId.Value, "Poster", row.LocalPosterEnPath, "en", sourceUrl: row.PosterEnUrl, sourceProvider: "TMDB");
                    if (!string.IsNullOrWhiteSpace(row.LocalBackdropPath))
                        await mediaRepository.ImportAsync("Movie", movieId.Value, "Backdrop", row.LocalBackdropPath, null, sourceUrl: row.BackdropUrl, sourceProvider: "TMDB");

                    var primaryPath = row.PrimaryPosterLanguage == "fa" ? row.LocalPosterFaPath : row.LocalPosterEnPath;
                    var primaryUrl = row.PrimaryPosterLanguage == "fa" ? row.PosterFaUrl : row.PosterEnUrl;
                    var primaryLanguage = row.PrimaryPosterLanguage;
                    if (!string.IsNullOrWhiteSpace(primaryPath))
                    {
                        var primaryAsset = await mediaRepository.ImportAsync("Movie", movieId.Value, "Poster", primaryPath, primaryLanguage, sourceUrl: primaryUrl, sourceProvider: "TMDB");
                        await using var updateDb = DatabaseBootstrapper.CreateContext();
                        var movie = await updateDb.Movies.FirstAsync(x => x.Id == movieId.Value);
                        movie.PosterPath = primaryAsset.LocalPath;
                        movie.UpdatedUtc = DateTime.UtcNow;
                        await updateDb.SaveChangesAsync();
                    }
                    imported++;
                }
                catch
                {
                    failed++;
                }
            }

            StatusText.Text = $"Artwork import finished · attached {imported}, not in library {skipped}, failed {failed}.";
            MovieManager.Localization.LocalizedMessageBox.Show($@"Artwork import finished.
Attached: {imported}
Not found in your library: {skipped}
Failed: {failed}

Only existing movies matched by IMDb ID were updated.", "Artwork import", MessageBoxButton.OK, failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Artwork import", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { RefreshButton.IsEnabled = true; }
    }

    private async Task<string?> DownloadTmdbImageAsync(string? url, string destinationWithoutExtension)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Host != "image.tmdb.org")
            throw new InvalidDataException("Only HTTPS images hosted by image.tmdb.org can be saved.");
        using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var mediaType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        var extension = mediaType switch { "image/png" => ".png", "image/webp" => ".webp", "image/jpeg" => ".jpg", _ => ".jpg" };
        var path = destinationWithoutExtension + extension;
        await using var input = await response.Content.ReadAsStreamAsync();
        await using var output = File.Create(path);
        await input.CopyToAsync(output);
        return path;
    }

    private static string SafeFileName(string value) => string.Concat(value.Where(char.IsLetterOrDigit));

    private void LoadPostersButtonState(bool enabled)
    {
        var button = FindName("LoadPostersButton") as Button;
        if (button is not null) button.IsEnabled = enabled;
    }

    private static string NormalizeTitle(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : System.Text.RegularExpressions.Regex.Replace(value.Trim().ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();

    private static int YearDistance(string? releaseDate, int? chartYear)
    {
        if (chartYear is null || string.IsNullOrWhiteSpace(releaseDate) || releaseDate.Length < 4 ||
            !int.TryParse(releaseDate[..4], out var releaseYear)) return 99;
        return Math.Abs(releaseYear - chartYear.Value);
    }

    private void Analytics_Click(object sender, RoutedEventArgs e)
    {
        var window = new ImdbTop250DashboardWindow { Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        if (_visibleRows is null) return;
        var term = FilterBox.Text.Trim();
        _visibleRows.Clear();
        foreach (var row in _allRows.Where(x => string.IsNullOrWhiteSpace(term) ||
                     x.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                     x.ImdbId.Contains(term, StringComparison.OrdinalIgnoreCase)))
            _visibleRows.Add(row);
        UpdateImportState();
    }

    private void SelectVisible_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _visibleRows) row.IsSelected = true;
        Top250Grid.Items.Refresh();
        UpdateImportState();
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _allRows) row.IsSelected = false;
        Top250Grid.Items.Refresh();
        UpdateImportState();
    }

    private void UpdateImportState()
    {
        if (ImportSelectedButton is not null)
        {
            var count = _allRows.Count(x => x.IsSelected);
            ImportSelectedButton.IsEnabled = !_showingLocalRanks && count > 0;
            ImportSelectedButton.Content = _showingLocalRanks
                ? "این فیلم‌ها از قبل در کتابخانه هستند"
                : count > 0 ? $"Preview & import selected ({count})" : "Preview & import selected";
        }
    }

    private async void ImportSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = _allRows.Where(x => x.IsSelected).OrderBy(x => x.Rank).ToArray();
        if (selected.Length == 0) return;

        ImportSelectedButton.IsEnabled = false;
        var imported = 0;
        var failed = new List<string>();
        try
        {
            var settings = await new SettingsService().LoadAsync();
            var apiKey = !string.IsNullOrWhiteSpace(settings.TmdbApiKey)
                ? settings.TmdbApiKey.Trim()
                : Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY")?.Trim();
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("TMDB API Key is missing. Configure it in Settings > Providers first.");

            var metadata = new MetadataSyncService(
                new TmdbMovieProvider(_http, new TmdbOptions { ApiKey = apiKey, Language = "fa-IR" }),
                new TmdbMovieProvider(_http, new TmdbOptions { ApiKey = apiKey, Language = "en-US" }),
                new ImdbPageScraper(), new RottenTomatoesPageScraper(_http), _http);

            foreach (var row in selected)
            {
                try
                {
                    StatusText.Text = $"Matching IMDb #{row.Rank}: {row.Title}…";
                    var report = await metadata.SearchAllSourcesAsync(row.Title, row.Year, row.ImdbId, null);
                    var candidate = report.Results
                        .OrderByDescending(x => string.Equals(x.ImdbId, row.ImdbId, StringComparison.OrdinalIgnoreCase))
                        .ThenByDescending(x => x.MatchConfidence)
                        .FirstOrDefault();
                    if (candidate is null)
                    {
                        failed.Add($"#{row.Rank} {row.Title}: no reliable TMDB match");
                        continue;
                    }

                    var preview = await metadata.BuildImportPreviewAsync(candidate, row.ImdbId, null, settings: settings);
                    var window = new MetadataImportPreviewWindow(preview, new TmdbMovieProvider(_http, new TmdbOptions { ApiKey = apiKey, Language = "fa-IR" })) { Owner = Window.GetWindow(this) };
                    if (window.ShowDialog() != true) continue;

                    await using var db = DatabaseBootstrapper.CreateContext();
                    var commit = new MetadataImportCommitService(db);
                    var savedMovie = await commit.CommitMovieAsync(preview);
                    imported++;
                    StatusText.Text = $"Saved {savedMovie.TitleOriginal}; checking Cinema DNA…";
                    await MoviePostSaveActions.RunAnalysisAsync(savedMovie.Id, onlyIfMissing: true);
                }
                catch (Exception ex)
                {
                    failed.Add($"#{row.Rank} {row.Title}: {ex.Message}");
                }
            }

            StatusText.Text = $"Completed. Imported: {imported}; skipped/failed: {selected.Length - imported}.";
            var message = $"Imported: {imported}\nSkipped or failed: {selected.Length - imported}";
            if (failed.Count > 0) message += "\n\nDetails:\n" + string.Join("\n", failed.Take(12));
            MovieManager.Localization.LocalizedMessageBox.Show(message, "IMDb Top 250 import", MessageBoxButton.OK,
                failed.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Import preparation failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "IMDb Top 250", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { UpdateImportState(); }
    }

    private sealed class Top250Row : INotifyPropertyChanged
    {
        private bool _isSelected;
        public string RankSource { get; }
        public bool IsLibraryRecord { get; }
        public int Rank { get; }
        public string RankBadgeText => $"#{Rank}";
        public string ImdbId { get; }
        public string Title { get; }
        public int? Year { get; }
        public double? Rating { get; }
        public int? VoteCount { get; }
        public int? PreviousRank { get; }
        public string RankMovement { get; }
        public Uri SourceUrl { get; }
        private string? _posterUrl;
        private string? _posterFaUrl;
        private string? _posterEnUrl;
        private string? _backdropUrl;
        private string _primaryPosterLanguage = "fa";
        public string? PosterUrl { get => _posterUrl; set { if (_posterUrl == value) return; _posterUrl = value; OnPropertyChanged(); } }
        public string? PosterFaUrl { get => _posterFaUrl; set { if (_posterFaUrl == value) return; _posterFaUrl = value; OnPropertyChanged(); } }
        public string? PosterEnUrl { get => _posterEnUrl; set { if (_posterEnUrl == value) return; _posterEnUrl = value; OnPropertyChanged(); } }
        public string? BackdropUrl { get => _backdropUrl; set { if (_backdropUrl == value) return; _backdropUrl = value; OnPropertyChanged(); } }
        public string PrimaryPosterLanguage { get => _primaryPosterLanguage; set { if (_primaryPosterLanguage == value) return; _primaryPosterLanguage = value; OnPropertyChanged(); } }
        public string? LocalPosterFaPath { get; set; }
        public string? LocalPosterEnPath { get; set; }
        public string? LocalBackdropPath { get; set; }
        public bool IsSelected { get => _isSelected; set { if (_isSelected == value) return; _isSelected = value; OnPropertyChanged(); } }
        public Top250Row(ImdbTop250EntryPreview entry, ImdbTop250RankChange? change,
            string rankSource = "IMDb (آنلاین)", bool isLibraryRecord = false)
        {
            RankSource = rankSource;
            IsLibraryRecord = isLibraryRecord;
            Rank = entry.Rank; ImdbId = entry.ImdbId; Title = entry.Title; Year = entry.Year;
            Rating = entry.Rating; VoteCount = entry.VoteCount; SourceUrl = new Uri(entry.SourceUrl);
            PreviousRank = change?.PreviousRank;
            RankMovement = change?.Movement is int movement
                ? movement > 0 ? $"↑ {movement}" : movement < 0 ? $"↓ {Math.Abs(movement)}" : "—"
                : "New";
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
