using System.Windows;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using MovieManager.Infrastructure.Data;
using MovieManager.Core.Entities;

using MovieManager.Modules.Settings.Services;
namespace MovieManager.Modules.People.Views;

public partial class PersonEditorWindow : Window
{
    private readonly int _personId;
    private static readonly HttpClient ImageClient = new() { Timeout = TimeSpan.FromSeconds(25) };
    public Person? Person { get; private set; }

    public PersonEditorWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            await ApplyDesignPresentationAsync();
            UpdateImdbWarning();
        };
    }

    private async Task ApplyDesignPresentationAsync()
    {
        try
        {
            var settings = await new SettingsService().LoadAsync();
            var style = settings.DesignStyle ?? "CinemaPremium";
            var compact = style is "ProfessionalStudio" or "MonochromePro";
            var root = Content as FrameworkElement;
            if (root is not null) root.Margin = compact ? new Thickness(16) : style == "AppleMinimal" ? new Thickness(30) : new Thickness(22);
            foreach (var control in new System.Windows.Controls.Control[] { NameBox, LocalizedNameBox, PlaceBox, PlaceOfDeathBox, DeathCauseBox, DeathCauseLocalizedBox, HeightBox, ImdbBox, TmdbBox, ProfilePathBox, BiographyBox, LocalizedBiographyBox })
                control.FontSize = compact ? 11 : 13;
        }
        catch { }
    }

    public PersonEditorWindow(Person person) : this()
    {
        _personId = person.Id;
        HeaderText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Edit person");
        NameBox.Text = person.Name;
        LocalizedNameBox.Text = person.NameLocalized ?? "";
        BirthDatePicker.SelectedDate = person.BirthDate;
        DeathDatePicker.SelectedDate = person.DeathDate;
        PlaceBox.Text = person.PlaceOfBirth ?? "";
        ImdbBox.Text = person.ImdbId ?? "";
        TmdbBox.Text = person.TmdbId?.ToString() ?? "";
        ProfilePathBox.Text = person.ProfilePath ?? "";
        BiographyBox.Text = person.Biography ?? "";
        LocalizedBiographyBox.Text = person.BiographyLocalized ?? "";
        PlaceOfDeathBox.Text = person.PlaceOfDeath ?? "";
        DeathCauseBox.Text = person.DeathCause ?? "";
        DeathCauseLocalizedBox.Text = person.DeathCauseLocalized ?? "";
        HeightBox.Text = person.Height ?? "";
        UpdatePhotoPreview();
    }

    private void ImdbBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ImdbWarningText is not null) UpdateImdbWarning();
    }

    private void UpdateImdbWarning()
    {
        var valid = MovieManager.Modules.People.ViewModels.PersonRow.HasValidImdbId(ImdbBox.Text);
        ImdbWarningText.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
        ImdbWarningText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Missing or invalid IMDb ID");
        ImdbBox.BorderBrush = valid ? (System.Windows.Media.Brush)FindResource("BorderColor")
                                  : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(246, 184, 77));
        FindImdbButton.Content = MovieManager.Localization.LocalizationService.Current.TranslateText("Search IMDb for this person");
    }

    private void FindImdb_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;
        var url = "https://www.imdb.com/find/?s=nm&q=" + Uri.EscapeDataString(name);
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "IMDb", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Name is required.", "People", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        int? tmdbId = null;
        if (!string.IsNullOrWhiteSpace(TmdbBox.Text))
        {
            if (!int.TryParse(TmdbBox.Text, out var parsed) || parsed <= 0)
            {
                MovieManager.Localization.LocalizedMessageBox.Show("TMDB ID must be a positive number.", "People", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            tmdbId = parsed;
        }

        if (BirthDatePicker.SelectedDate.HasValue && DeathDatePicker.SelectedDate.HasValue &&
            DeathDatePicker.SelectedDate < BirthDatePicker.SelectedDate)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Death date cannot be earlier than birth date.", "People", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string? photo;
        try { photo = StoreProfilePhoto(NullIfEmpty(ProfilePathBox.Text)); }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "تصویر شخص", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Person = new Person
        {
            Id = _personId,
            Name = NameBox.Text.Trim(),
            NameLocalized = NullIfEmpty(LocalizedNameBox.Text),
            BirthDate = BirthDatePicker.SelectedDate,
            DeathDate = DeathDatePicker.SelectedDate,
            PlaceOfBirth = NullIfEmpty(PlaceBox.Text),
            PlaceOfDeath = NullIfEmpty(PlaceOfDeathBox.Text),
            DeathCause = NullIfEmpty(DeathCauseBox.Text),
            DeathCauseLocalized = NullIfEmpty(DeathCauseLocalizedBox.Text),
            Height = NullIfEmpty(HeightBox.Text),
            ImdbId = NullIfEmpty(ImdbBox.Text),
            TmdbId = tmdbId,
            ProfilePath = photo,
            Biography = NullIfEmpty(BiographyBox.Text),
            BiographyLocalized = NullIfEmpty(LocalizedBiographyBox.Text)
        };
        DialogResult = true;
    }

    private async void FetchTmdbImage_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(TmdbBox.Text, out var personId) || personId <= 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("ابتدا شناسه TMDB شخص را وارد کنید.",
                "عکس شخص", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        FetchTmdbImageButton.IsEnabled = false;
        try
        {
            var settings = await new SettingsService().LoadAsync();
            var apiKey = !string.IsNullOrWhiteSpace(settings.TmdbApiKey) ? settings.TmdbApiKey.Trim() :
                Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY");
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("کلید TMDB در تنظیمات برنامه ثبت نشده است.");
            var detailsUrl = $"https://api.themoviedb.org/3/person/{personId}?api_key={Uri.EscapeDataString(apiKey)}";
            using var detailsResponse = await ImageClient.GetAsync(detailsUrl);
            detailsResponse.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await detailsResponse.Content.ReadAsStringAsync());
            var profilePath = json.RootElement.TryGetProperty("profile_path", out var entry) &&
                              entry.ValueKind == JsonValueKind.String ? entry.GetString() : null;
            if (string.IsNullOrWhiteSpace(profilePath) || !profilePath.StartsWith("/", StringComparison.Ordinal) ||
                profilePath.StartsWith("//", StringComparison.Ordinal))
                throw new InvalidOperationException("TMDB برای این شخص تصویر پروفایل ندارد.");
            var imageUrl = "https://image.tmdb.org/t/p/w500" + profilePath;
            using var response = await ImageClient.GetAsync(imageUrl, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > 5 * 1024 * 1024)
                throw new IOException("حجم تصویر بیش از ۵ مگابایت است.");
            var bytes = await response.Content.ReadAsByteArrayAsync();
            if (bytes.Length is < 100 or > 5 * 1024 * 1024)
                throw new IOException("فایل تصویر TMDB معتبر نیست.");
            var ext = bytes[0] == 0x89 && bytes[1] == 0x50 ? ".png" :
                      bytes[0] == 0xff && bytes[1] == 0xd8 ? ".jpg" : null;
            if (ext is null) throw new IOException("فرمت تصویر TMDB معتبر نیست.");
            var folder = Path.Combine(DatabaseBootstrapper.DataDirectory, "Images", "People", "Custom");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"tmdb_person_{personId}_{Guid.NewGuid():N}{ext}");
            await File.WriteAllBytesAsync(path, bytes);
            ProfilePathBox.Text = path;
            UpdatePhotoPreview();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "دریافت تصویر شخص", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { FetchTmdbImageButton.IsEnabled = true; }
    }

    private void ChooseProfilePhoto_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "عکس بازیگر یا عامل را انتخاب کنید",
            Filter = "Images|*.jpg;*.jpeg;*.png;*.webp;*.bmp|All files|*.*",
            CheckFileExists = true
        };
        if (picker.ShowDialog(this) != true) return;
        ProfilePathBox.Text = picker.FileName;
        UpdatePhotoPreview();
    }

    private void RefreshProfilePhoto_Click(object sender, RoutedEventArgs e) => UpdatePhotoPreview();
    private void ProfilePath_Changed(object sender, TextChangedEventArgs e) => UpdatePhotoPreview();

    private void UpdatePhotoPreview()
    {
        if (PhotoPreview is null || PhotoEmpty is null || ProfilePathBox is null) return;
        PhotoPreview.Source = null;
        PhotoEmpty.Visibility = Visibility.Visible;
        var path = ProfilePathBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            Uri imageUri;
            if (Uri.TryCreate(path, UriKind.Absolute, out var remote) &&
                (remote.Scheme == Uri.UriSchemeHttps || remote.Scheme == Uri.UriSchemeHttp))
                imageUri = remote;
            else if (File.Exists(path))
                imageUri = new Uri(Path.GetFullPath(path), UriKind.Absolute);
            else return;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.DecodePixelWidth = 300;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = imageUri;
            bitmap.EndInit();
            bitmap.Freeze();
            PhotoPreview.Source = bitmap;
            PhotoEmpty.Visibility = Visibility.Collapsed;
        }
        catch { PhotoEmpty.Text = "تصویر بارگذاری نشد"; }
    }

    // Copy user-selected files into the application, so later source-file moves do not break photos.
    // Existing imported local images and remote addresses are preserved.
    private static string? StoreProfilePhoto(string? source)
    {
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) return source;
        var fullPath = Path.GetFullPath(source);
        var photoFolder = Path.Combine(DatabaseBootstrapper.DataDirectory, "Images", "People", "Custom");
        if (Path.GetDirectoryName(fullPath)?.StartsWith(
                Path.Combine(DatabaseBootstrapper.DataDirectory, "Images"), StringComparison.OrdinalIgnoreCase) == true)
            return fullPath;
        var ext = Path.GetExtension(fullPath).ToLowerInvariant();
        if (ext is not (".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp"))
            throw new InvalidOperationException("فرمت فایل تصویر پشتیبانی نمی‌شود.");
        if (new FileInfo(fullPath).Length > 15 * 1024 * 1024)
            throw new InvalidOperationException("حجم تصویر بیش از ۱۵ مگابایت است.");
        Directory.CreateDirectory(photoFolder);
        var target = Path.Combine(photoFolder, $"person_{Guid.NewGuid():N}{ext}");
        File.Copy(fullPath, target, false);
        return target;
    }

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
