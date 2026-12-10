using MovieManager.Themes;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using MovieManager.Localization;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Settings.Models;
using MovieManager.Modules.Settings.Services;

namespace MovieManager.Modules.Settings.Views;

public partial class SettingsView : UserControl
{
    private readonly SettingsService _service = new();
    private AppSettings _settings = new();
    private MediaLifecyclePreferences _lifecycle = new();
    // Preserve the message key separately from executable/version/error data so the
    // status message can be re-rendered whenever the application language changes.
    private string _mediaInfoStatusKey = "MediaInfo CLI has not been tested.";
    private string _mediaInfoStatusDetail = string.Empty;
    private string? _mediaInfoStatusNextKey;


    public SettingsView()
    {
        InitializeComponent();
        InitializeLayoutControls();
        InitializeAdvancedAppearance();
        BuildThemeCards();
        // This runtime status contains tool output (version / error details). Keep it
        // out of generic text localization; RenderMediaInfoStatus translates only its
        // stable UI message keys when the language changes.
        LocalizationRuntime.SetPreserveText(MediaInfoCliStatusText, true);
        // Apply the persisted application language immediately, then re-apply on Loaded
        // so tab content created lazily by WPF is localized before the user interacts.
        LocalizationRuntime.Localize(this);
        Loaded += SettingsView_Loaded;
        Unloaded += SettingsView_Unloaded;
    }

    private async void SettingsView_Loaded(object sender, RoutedEventArgs e)
    {
        LocalizationService.Current.PropertyChanged -= Localization_PropertyChanged;
        LocalizationService.Current.PropertyChanged += Localization_PropertyChanged;
        await LoadAsync();
        // Apply the persisted language before translating this view on first open.
        // Previously the global language was only changed after the user pressed Save.
        LocalizationService.Current.SetLanguage(_settings.Language);
        ApplyBackupTabLocalization();
        ApplyMediaInfoTabLocalization();
        ApplyExternalToolsLocalization();
        LocalizeLayoutChoices();
        LocalizeAdvancedAppearance();
        LocalizationRuntime.Localize(this);
        RefreshLayoutPreview();
    }

    private readonly Dictionary<string, ComboBox> _advancedChoices = new();
    private readonly Dictionary<string, TextBlock> _advancedLabels = new();
    private void InitializeAdvancedAppearance()
    {
        foreach (var group in AdvancedAppearance.Groups)
        {
            var panel = new StackPanel { Margin = new Thickness(5) };
            var title = new TextBlock { Text=group.Label, TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,0,4) };
            var combo = new ComboBox { Padding=new Thickness(7), MinWidth=160, MaxDropDownHeight=380 };
            LocalizationRuntime.SetPreserveText(title, true);
            for (int i=0;i<=group.Count;i++) { var option=new ComboBoxItem { Tag=i, Content=group.Choice(i) }; LocalizationRuntime.SetPreserveText(option,true); combo.Items.Add(option); }
            combo.SelectedIndex=0;
            _advancedChoices.Add(group.Id,combo); _advancedLabels.Add(group.Id,title);
            panel.Children.Add(title); panel.Children.Add(combo); AdvancedAppearanceChoices.Children.Add(panel);
        }
        LocalizeAdvancedAppearance();
    }
    private void LocalizeAdvancedAppearance()
    {
        var tr = new Func<string,string>(LocalizationService.Current.TranslateText);
        foreach(var g in AdvancedAppearance.Groups)
        {
            _advancedLabels[g.Id].Text=tr(g.Label);
            foreach(var item in _advancedChoices[g.Id].Items.OfType<ComboBoxItem>())
            {
                int id=(int)item.Tag;
                item.Content=id==0?tr("Original appearance"):$"{tr(g.Families[(id-1)/g.Variants.Length])} · {tr(g.Variants[(id-1)%g.Variants.Length])}";
            }
        }
    }
    private void LoadAdvancedAppearance(Dictionary<string,int>? presets)
    {
        var values=AdvancedAppearance.Normalize(presets);
        foreach(var g in AdvancedAppearance.Groups) _advancedChoices[g.Id].SelectedIndex=values[g.Id];
    }
    private Dictionary<string,int> ReadAdvancedAppearance() => AdvancedAppearance.Normalize(_advancedChoices.ToDictionary(x=>x.Key,x=>Math.Max(0,x.Value.SelectedIndex)));
    private bool _advancedPreviewActive;
    private void PreviewAdvancedAppearance_Click(object sender,RoutedEventArgs e)
    {
        _advancedPreviewActive=true;
        AdvancedAppearance.Configure(ReadAdvancedAppearance(), AnimationsCheck.IsChecked==true);
        StatusText.Text=LocalizationService.Current.TranslateText("Advanced appearance preview active. Save settings to keep it.");
    }
    private void ResetAdvancedAppearance_Click(object sender,RoutedEventArgs e) => LoadAdvancedAppearance(null);

    private void SettingsView_Unloaded(object sender, RoutedEventArgs e)
    {
        LocalizationService.Current.PropertyChanged -= Localization_PropertyChanged;
        if (_advancedPreviewActive) { _advancedPreviewActive=false; AdvancedAppearance.Configure(_settings.AdvancedAppearancePresets,_settings.EnableAnimations); }
    }

    private void Localization_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LocalizationService.Language)) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            var selectedTheme = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? _settings.Theme;
            UpdatePremiumThemeCards(selectedTheme);
            ApplyBackupTabLocalization();
            ApplyMediaInfoTabLocalization();
            ApplyExternalToolsLocalization();
            LocalizeLayoutChoices();
            LocalizeAdvancedAppearance();
            LocalizationRuntime.Localize(this);
            RefreshLayoutPreview();
        }));
    }

    /// <summary>
    /// Applies reviewed language-pack strings to the Backup & Safety tab explicitly.
    /// This avoids relying solely on the generic WPF tree walker for lazily-created tab content.
    /// </summary>
    private void ApplyBackupTabLocalization()
    {
        var localize = new Func<string, string>(LocalizationService.Current.TranslateText);
        BackupSafetyTab.Header = localize("Backup & Safety");
        BackupSafetyTab.FlowDirection = LocalizationService.Current.Direction;

        BackupBehaviorHeader.Text = localize("Application behavior");
        ConfirmDeleteCheck.Content = localize("Ask before deleting records");
        MaximizedCheck.Content = localize("Start maximized");
        AnimationsCheck.Content = localize("Enable animations");
        BackupBeforeRestoreCheck.Content = localize("Create safety backup before restore");
        AutomaticBackupsHeader.Text = localize("Automatic backups");
        AutoBackupCheck.Content = localize("Create backup automatically on startup when due");
        BackupEveryDaysLabel.Text = localize("Every (days)");
        BackupKeepLatestLabel.Text = localize("Keep latest");
        BackupCreateVerifyRestoreHeader.Text = localize("Create / verify / restore");
        BackupDescriptionText.Text = localize("A full archive includes the SQLite database, app settings, images, subtitles and custom themes. Optionally protect it with a password.");
        BackupPasswordLabel.Text = localize("Backup password (optional for encrypted export)");

        CreateFullBackupButton.Content = localize("Create full backup");
        ImportBackupButton.Content = localize("Import backup file");
        ExportSelectedBackupButton.Content = localize("Export selected");
        RefreshBackupListButton.Content = localize("Refresh list");
        RestoreAssetsCheck.Content = localize("Restore images, subtitles and custom themes too (uncheck for database/config only)");
        VerifySelectedBackupButton.Content = localize("Verify selected");
        RestoreSelectedBackupButton.Content = localize("Restore selected");
        DeleteSelectedBackupButton.Content = localize("Delete selected");
        PruneOldBackupsButton.Content = localize("Prune old backups");
        OpenApplicationDataFolderButton.Content = localize("Open application data folder");
    }

    /// <summary>
    /// The Technical tools tab is realized lazily by WPF. Translate its named
    /// controls from stable English resource keys on load and language changes,
    /// including the last CLI test status, without translating the executable path.
    /// </summary>
    private void ApplyMediaInfoTabLocalization()
    {
        var translate = new Func<string, string>(LocalizationService.Current.TranslateText);
        TechnicalToolsTab.Header = translate("Technical tools");
        TechnicalToolsTab.FlowDirection = LocalizationService.Current.Direction;
        MediaInfoCliSettingsHeader.Text = translate("MediaInfo CLI settings");
        MediaInfoCliDescriptionText.Text = translate("Configure the MediaInfo CLI once; its path is used for advanced scans of all movie files.");
        MediaInfoCliPathLabel.Text = translate("MediaInfo CLI executable path");
        BrowseMediaInfoCliButton.Content = translate("Select mediainfo.exe");
        TestMediaInfoCliButton.Content = translate("Test MediaInfo CLI");
        MediaInfoCliHelpText.Text = translate("You need the CLI version, not just the MediaInfo graphical application. Leave mediainfo.exe to use the Windows PATH.");
        MediaInfoCliSaveHelpText.Text = translate("Save settings to apply this path to movie scans. MediaInfo remains optional; ffprobe and manual editing are unaffected.");
        RenderMediaInfoStatus();
    }

    private void ApplyExternalToolsLocalization()
    {
        var tr = new Func<string, string>(LocalizationService.Current.TranslateText);
        FfprobeSettingsHeader.Text = tr("FFprobe settings");
        FfprobePathLabel.Text = tr("FFprobe executable path");
        BrowseFfprobeButton.Content = tr("Browse ffprobe.exe");
        TestFfprobeButton.Content = tr("Test FFprobe");
        OpenSubtitlesSettingsHeader.Text = tr("OpenSubtitles.com settings");
        OpenSubtitlesApiKeyLabel.Text = tr("OpenSubtitles API key");
        OpenSubtitlesUsernameLabel.Text = tr("OpenSubtitles username");
        OpenSubtitlesPasswordNote.Text = tr("Your account password is requested only when downloading; it is not stored in settings.");
    }

    private void BrowseFfprobe_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Select ffprobe.exe", Filter = "FFprobe|ffprobe.exe|Executables|*.exe", CheckFileExists = true };
        if (dialog.ShowDialog() == true) FfprobePathBox.Text = dialog.FileName;
    }

    private async void TestFfprobe_Click(object sender, RoutedEventArgs e)
    {
        var path = string.IsNullOrWhiteSpace(FfprobePathBox.Text) ? "ffprobe.exe" : FfprobePathBox.Text.Trim().Trim('"');
        try
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo(path, "-version")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };
            process.Start();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var output = await process.StandardOutput.ReadLineAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            FfprobeStatusText.Text = process.ExitCode == 0 ? (output ?? "FFprobe OK") : $"FFprobe exit code: {process.ExitCode}";
        }
        catch (Exception ex) { FfprobeStatusText.Text = ex.Message; }
    }

    private void SetMediaInfoStatus(string messageKey, string? detail = null, string? nextKey = null)
    {
        _mediaInfoStatusKey = messageKey;
        _mediaInfoStatusDetail = detail ?? string.Empty;
        _mediaInfoStatusNextKey = nextKey;
        RenderMediaInfoStatus();
    }

    private void RenderMediaInfoStatus()
    {
        var translate = new Func<string, string>(LocalizationService.Current.TranslateText);
        var result = translate(_mediaInfoStatusKey);
        if (!string.IsNullOrWhiteSpace(_mediaInfoStatusDetail))
            result += " " + _mediaInfoStatusDetail;
        if (!string.IsNullOrWhiteSpace(_mediaInfoStatusNextKey))
            result += " — " + translate(_mediaInfoStatusNextKey);
        MediaInfoCliStatusText.Text = result;
    }

    private async Task LoadAsync()
    {
        try
        {
            _settings = await _service.LoadAsync();
            LoadAdvancedAppearance(_settings.AdvancedAppearancePresets);
            _lifecycle = await _service.LoadLifecyclePolicyAsync();
            LifecycleHotDaysBox.Text = _lifecycle.HotDays.ToString();
            LifecycleColdDaysBox.Text = _lifecycle.ColdDays.ToString();
            LifecycleArchiveDaysBox.Text = _lifecycle.ArchiveAfterDays.ToString();
            LifecycleKeepVersionsBox.Text = _lifecycle.KeepNewestVersions.ToString();
            LifecycleArchiveRootBox.Text = _lifecycle.ArchiveRoot ?? "";
            LanguageBox.SelectedItem = FindTag(LanguageBox, _settings.Language);
            ThemeBox.SelectedItem = FindTag(ThemeBox, _settings.Theme);
            AppLayoutBox.SelectedItem = FindTag(AppLayoutBox, _settings.AppLayout);
            AppDensityBox.SelectedItem = FindTag(AppDensityBox, _settings.AppDensity);
            DesignStyleBox.SelectedItem = FindTag(DesignStyleBox, _settings.DesignStyle);
            UseDesignPaletteCheck.IsChecked = _settings.UseDesignPalette;
            UpdatePremiumThemeCards(_settings.Theme);
            MpvExecutableBox.Text = _settings.MpvExecutablePath;
            MediaInfoCliPathBox.Text = _settings.MediaInfoCliPath;
            FfprobePathBox.Text = _settings.FfprobeExecutablePath;
            OpenSubtitlesApiKeyBox.Password = _settings.OpenSubtitlesApiKey;
            OpenSubtitlesUsernameBox.Text = _settings.OpenSubtitlesUsername;
            FontBox.Text = _settings.FontFamily;
            FontAvailabilityText.Text = IsFontInstalled(_settings.FontFamily)
                ? LocalizationService.Current.TranslateText("Selected font is installed and ready.")
                : LocalizationService.Current.TranslateText("Selected font is not installed. Tahoma fallback is active; install the licensed font in Windows to use it.");
            FontSizeBox.SelectedItem = FontSizeBox.Items.Cast<ComboBoxItem>()
                .FirstOrDefault(x => x.Content?.ToString() == _settings.FontSize.ToString("0"));
            PosterLayoutBox.SelectedItem = FindTag(PosterLayoutBox, _settings.PosterLayout);
            PosterCardThemeBox.SelectedItem = FindTag(PosterCardThemeBox, _settings.PosterCardTheme);
            PeopleLayoutBox.SelectedItem = FindTag(PeopleLayoutBox, _settings.PeopleLayout);
            PosterSizeBox.SelectedItem = FindTag(PosterSizeBox, _settings.PosterSize);
            LoadCardAppearance(_settings);
            DataDirectoryBox.Text = _settings.DataDirectory;
            ImageDirectoryBox.Text = _settings.ImageDirectory;
            CacheDirectoryBox.Text = _settings.CacheDirectory;
            CacheLimitBox.Text = _settings.CacheLimitMb.ToString();
            AutoPostersCheck.IsChecked = _settings.AutoDownloadPosters;
            AutoPeopleCheck.IsChecked = _settings.AutoDownloadPeopleImages;
            PersianMetadataCheck.IsChecked = _settings.PreferPersianMetadata;
            PersianSubtitlesCheck.IsChecked = _settings.PreferPersianSubtitles;
            LibraryMonitoringEnabledCheck.IsChecked = _settings.LibraryMonitoringEnabled;
            DefaultSubtitleDelayBox.Text = _settings.DefaultSubtitleDelaySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            DefaultAudioLanguageBox.Text = _settings.DefaultPlaybackAudioLanguage;
            DefaultSubtitleLanguageBox.Text = _settings.DefaultPlaybackSubtitleLanguage;
            DefaultSubtitleSizeBox.Text = _settings.DefaultPlaybackSubtitleFontSize.ToString();
            DefaultSubtitlePositionBox.Text = _settings.DefaultPlaybackSubtitlePosition.ToString();
            TmdbKeyBox.Password = _settings.TmdbApiKey;
            OllamaEnabledCheck.IsChecked = _settings.OllamaEnabled;
            OllamaUrlBox.Text = _settings.OllamaBaseUrl;
            OllamaModelBox.Text = _settings.OllamaModel;
            PersianVoiceEnabledCheck.IsChecked = _settings.PersianVoiceAssistantEnabled;
            WhisperCliPathBox.Text = _settings.WhisperCliPath;
            WhisperModelPathBox.Text = _settings.WhisperModelPath;
            PiperExecutablePathBox.Text = _settings.PiperExecutablePath;
            PersianPiperModelPathBox.Text = _settings.PersianPiperModelPath;
            ImdbModeBox.SelectedItem = FindTag(ImdbModeBox, _settings.ImdbScrapingMode);
            CustomThemeNameBox.Text = _settings.CustomThemeName;
            CustomBackgroundBox.Text = _settings.CustomBackground;
            CustomSurfaceBox.Text = _settings.CustomSurface;
            CustomTextBox.Text = _settings.CustomText;
            CustomAccentBox.Text = _settings.CustomAccent;
            ConfirmDeleteCheck.IsChecked = _settings.ConfirmBeforeDelete;
            MaximizedCheck.IsChecked = _settings.StartMaximized;
            AnimationsCheck.IsChecked = _settings.EnableAnimations;
            BackupBeforeRestoreCheck.IsChecked = _settings.CreateBackupBeforeRestore;
            AutoBackupCheck.IsChecked = _settings.AutomaticBackupEnabled;
            BackupIntervalBox.Text = _settings.AutomaticBackupIntervalDays.ToString();
            BackupRetentionBox.Text = _settings.BackupRetentionCount.ToString();
            await RefreshBackupListAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private bool _layoutControlsReady;
    private void InitializeLayoutControls()
    {
        foreach (var layout in LibraryLayouts.Movies) PosterLayoutBox.Items.Add(new ComboBoxItem { Tag=layout.Id, Content="Layout." + layout.Id });
        foreach (var layout in LibraryLayouts.People) PeopleLayoutBox.Items.Add(new ComboBoxItem { Tag=layout.Id, Content="Layout." + layout.Id });
        foreach (var item in LibraryLayouts.CardThemes) { if (FindTag(PosterCardThemeBox,item) is null) PosterCardThemeBox.Items.Add(new ComboBoxItem {Tag=item,Content="CardTheme."+item}); PeopleCardThemeBox.Items.Add(new ComboBoxItem {Tag=item,Content="CardTheme."+item}); }
        foreach (var combo in new[] { PosterLayoutBox, PeopleLayoutBox, PosterSizeBox, PosterCardThemeBox, PeopleCardThemeBox }) combo.SelectionChanged += (_,_) => RefreshLayoutPreview();
        foreach (var slider in new[] { CardSpacingSlider, CardColumnsSlider, CardCornerRadiusSlider, CardShadowSlider, CardOpacitySlider }) slider.ValueChanged += (_,_) => RefreshLayoutPreview();
        foreach (var check in new[] { CardHoverZoomCheck, CardTooltipsCheck, CardShowTitleCheck, CardShowYearCheck, CardShowRatingCheck, CardShowGenreCheck }) { check.Checked += (_,_) => RefreshLayoutPreview(); check.Unchecked += (_,_) => RefreshLayoutPreview(); }
        _layoutControlsReady = true;
    }
    private void LocalizeLayoutChoices()
    {
        foreach (var combo in new[] { PosterLayoutBox, PeopleLayoutBox })
            foreach (ComboBoxItem item in combo.Items) item.Content = LocalizationService.Current.TranslateText("Layout." + item.Tag);
        foreach (var combo in new[] { PosterCardThemeBox, PeopleCardThemeBox })
            foreach (ComboBoxItem item in combo.Items) item.Content = LocalizationService.Current.TranslateText("CardTheme." + item.Tag);
    }
    private void LoadCardAppearance(AppSettings s)
    {
        _layoutControlsReady = false;
        PeopleCardThemeBox.SelectedItem = FindTag(PeopleCardThemeBox,s.PeopleCardTheme);
        CardSpacingSlider.Value = s.CardSpacing;
        CardColumnsSlider.Value = s.CardColumns;
        CardCornerRadiusSlider.Value = s.CardCornerRadius;
        CardShadowSlider.Value = s.CardShadow;
        CardOpacitySlider.Value = s.CardOpacity;
        CardHoverZoomCheck.IsChecked = s.CardHoverZoom;
        CardTooltipsCheck.IsChecked = s.CardTooltips;
        CardShowTitleCheck.IsChecked = s.CardShowTitle;
        CardShowYearCheck.IsChecked = s.CardShowYear;
        CardShowRatingCheck.IsChecked = s.CardShowRating;
        CardShowGenreCheck.IsChecked = s.CardShowGenre;
        _layoutControlsReady = true;
        RefreshLayoutPreview();
    }
    private void ReadCardAppearance(AppSettings s)
    {
        s.PeopleCardTheme = (PeopleCardThemeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Cinema";
        s.CardSpacing = CardSpacingSlider.Value;
        s.CardColumns = (int)CardColumnsSlider.Value;
        s.CardCornerRadius = CardCornerRadiusSlider.Value;
        s.CardShadow = CardShadowSlider.Value;
        s.CardOpacity = CardOpacitySlider.Value;
        s.CardHoverZoom = CardHoverZoomCheck.IsChecked == true;
        s.CardTooltips = CardTooltipsCheck.IsChecked == true;
        s.CardShowTitle = CardShowTitleCheck.IsChecked == true;
        s.CardShowYear = CardShowYearCheck.IsChecked == true;
        s.CardShowRating = CardShowRatingCheck.IsChecked == true;
        s.CardShowGenre = CardShowGenreCheck.IsChecked == true;
    }
    private void ResetCardAppearance_Click(object sender, RoutedEventArgs e)
    {
        var defaults = new AppSettings();
        PosterLayoutBox.SelectedItem = FindTag(PosterLayoutBox, defaults.PosterLayout);
        PeopleLayoutBox.SelectedItem = FindTag(PeopleLayoutBox, defaults.PeopleLayout);
        PosterSizeBox.SelectedItem = FindTag(PosterSizeBox, defaults.PosterSize);
        PosterCardThemeBox.SelectedItem = FindTag(PosterCardThemeBox, defaults.PosterCardTheme);
        LoadCardAppearance(defaults);
    }
    private void RefreshLayoutPreview()
    {
        if (!_layoutControlsReady) return;
        var p = new AppSettings { PosterSize=(PosterSizeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Medium", PosterCardTheme=(PosterCardThemeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Cinema" };
        ReadCardAppearance(p);
        // Render sample data with the same templates as the actual catalog, scaled to preview size.
        var movies = LibraryLayouts.Get(false,(PosterLayoutBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Grid");
        var people = LibraryLayouts.Get(true,(PeopleLayoutBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Cards");
        MovieLayoutPreview.ItemsSource = Enumerable.Range(1,8).Select(i => new LayoutSample(i,false)).ToList();
        PeopleLayoutPreview.ItemsSource = Enumerable.Range(1,8).Select(i => new LayoutSample(i,true)).ToList();
        MovieLayoutPreview.LayoutTransform = new ScaleTransform(.55,.55);
        PeopleLayoutPreview.LayoutTransform = new ScaleTransform(.55,.55);
        LibraryLayouts.Apply(MovieLayoutPreview,movies,p,false);
        LibraryLayouts.Apply(PeopleLayoutPreview,people,p,true);
    }
    private sealed class LayoutSample
    {
        public LayoutSample(int id, bool people) { Id=id; Title=LocalizationService.Current.TranslateText(people?"Sample person":"Sample movie")+" "+id; }
        public int Id { get; }
        public string Title { get; }
        public string DisplayName => Title;
        public string OriginalTitle => Title;
        public int Year => 2000 + Id%3;
        public string BirthDate => "1980-01-01";
        public string Genre => Id%2==0?"Drama":"Action";
        public string Roles => Id%2==0?"Cast":"Director";
        public string PrimaryRole => Roles;
        public string Initial => Id%2==0?"A":"B";
        public string ImdbStatus => "nm000000"+Id;
        public string Top250BadgeText => "";
        public double Rating => 7.5;
        public int MovieCount => Id*3;
        public int CreditCount => Id*4;
        public string KnownFor => Roles;
        public string OriginalName => Title;
        public string Birthplace => Id%2==0 ? "Paris" : "London";
        public string BirthMonth => "0"+(Id%3+1);
        public string BirthYear => "1980";
        public string AgeBand => "40–49";
        public string ImdbGroup => "IMDb";
        public string Country => Id%2==0 ? "FR" : "GB";
        public string Decade => "2000s";
        public string RatingBand => "7–8";
        public double ImdbRating => 7.5;
        public string RuntimeBand => "90–119 min";
        public DateTime Added => new DateTime(2025,Id,1);
        public string AddedMonth => Added.ToString("yyyy-MM");
        public bool Featured => Id%3==0;
        public string Status => LocalizationService.Current.TranslateText("Watched");
        public string Overview => Title+" · "+Title+" · "+Title;
        public string Biography => Overview;
        public string? PosterPath => null;
        public string? WidePath => null;
        public string? ProfilePath => null;
    }

    private static ComboBoxItem? FindTag(ComboBox box, string value) =>
        box.Items.Cast<ComboBoxItem>().FirstOrDefault(x =>
            string.Equals(x.Tag?.ToString(), value, StringComparison.OrdinalIgnoreCase));

    private static ComboBoxItem? FindContent(ComboBox box, string value) =>
        box.Items.Cast<ComboBoxItem>().FirstOrDefault(x =>
            string.Equals(x.Content?.ToString(), value, StringComparison.OrdinalIgnoreCase));

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _settings.Language = (LanguageBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "fa";
            _settings.Theme = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Dark";
            _settings.AppLayout = (AppLayoutBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "SidebarLeft";
            _settings.AppDensity = (AppDensityBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Standard";
            _settings.DesignStyle = (DesignStyleBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "CinemaPremium";
            _settings.UseDesignPalette = UseDesignPaletteCheck.IsChecked == true;
            _settings.MpvExecutablePath = string.IsNullOrWhiteSpace(MpvExecutableBox.Text) ? "mpv.exe" : MpvExecutableBox.Text.Trim();
            _settings.MediaInfoCliPath = string.IsNullOrWhiteSpace(MediaInfoCliPathBox.Text) ? "mediainfo.exe" : MediaInfoCliPathBox.Text.Trim().Trim('"');
            _settings.FfprobeExecutablePath = string.IsNullOrWhiteSpace(FfprobePathBox.Text) ? "ffprobe.exe" : FfprobePathBox.Text.Trim().Trim('"');
            _settings.OpenSubtitlesApiKey = OpenSubtitlesApiKeyBox.Password.Trim();
            _settings.OpenSubtitlesUsername = OpenSubtitlesUsernameBox.Text.Trim();
            _settings.FontFamily = string.IsNullOrWhiteSpace(FontBox.Text) ? "Segoe UI" : FontBox.Text.Trim();
            _settings.FontSize = double.TryParse((FontSizeBox.SelectedItem as ComboBoxItem)?.Content?.ToString(), out var size) ? size : 13;
            _settings.PosterLayout = (PosterLayoutBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Grid";
            _settings.PosterCardTheme = (PosterCardThemeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Cinema";
            _settings.PeopleLayout = (PeopleLayoutBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Cards";
            _settings.PosterSize = (PosterSizeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Medium";
            ReadCardAppearance(_settings);
            _settings.AdvancedAppearancePresets = ReadAdvancedAppearance();
            _settings.DataDirectory = DataDirectoryBox.Text.Trim();
            _settings.ImageDirectory = ImageDirectoryBox.Text.Trim();
            _settings.CacheDirectory = CacheDirectoryBox.Text.Trim();
            _settings.CacheLimitMb = int.TryParse(CacheLimitBox.Text, out var limit) ? Math.Clamp(limit, 64, 102400) : 1024;
            _settings.AutoDownloadPosters = AutoPostersCheck.IsChecked == true;
            _settings.AutoDownloadPeopleImages = AutoPeopleCheck.IsChecked == true;
            _settings.PreferPersianMetadata = PersianMetadataCheck.IsChecked == true;
            _settings.PreferPersianSubtitles = PersianSubtitlesCheck.IsChecked == true;
            _settings.LibraryMonitoringEnabled = LibraryMonitoringEnabledCheck.IsChecked == true;
            if (!double.TryParse(DefaultSubtitleDelayBox.Text, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var defaultDelay) ||
                !double.IsFinite(defaultDelay) || defaultDelay < -30 || defaultDelay > 30)
                throw new InvalidOperationException("Default subtitle delay must be between -30 and +30 seconds.");
            _settings.DefaultSubtitleDelaySeconds = defaultDelay;
            _settings.DefaultPlaybackAudioLanguage = string.IsNullOrWhiteSpace(DefaultAudioLanguageBox.Text) ? "auto" : DefaultAudioLanguageBox.Text.Trim();
            _settings.DefaultPlaybackSubtitleLanguage = string.IsNullOrWhiteSpace(DefaultSubtitleLanguageBox.Text) ? "auto" : DefaultSubtitleLanguageBox.Text.Trim();
            if (!int.TryParse(DefaultSubtitleSizeBox.Text, out var subtitleSize) || subtitleSize < 16 || subtitleSize > 60)
                throw new InvalidOperationException("Default subtitle font size must be between 16 and 60.");
            if (!int.TryParse(DefaultSubtitlePositionBox.Text, out var subtitlePosition) || subtitlePosition < 0 || subtitlePosition > 100)
                throw new InvalidOperationException("Default subtitle position must be between 0 and 100.");
            _settings.DefaultPlaybackSubtitleFontSize = subtitleSize;
            _settings.DefaultPlaybackSubtitlePosition = subtitlePosition;
            _settings.TmdbApiKey = TmdbKeyBox.Password;
            _settings.OllamaEnabled = OllamaEnabledCheck.IsChecked == true;
            _settings.OllamaBaseUrl = string.IsNullOrWhiteSpace(OllamaUrlBox.Text)
                ? "http://localhost:11434" : OllamaUrlBox.Text.Trim().TrimEnd('/');
            _settings.OllamaModel = OllamaModelBox.Text.Trim();
            _settings.PersianVoiceAssistantEnabled = PersianVoiceEnabledCheck.IsChecked == true;
            _settings.WhisperCliPath = string.IsNullOrWhiteSpace(WhisperCliPathBox.Text) ? "whisper-cli.exe" : WhisperCliPathBox.Text.Trim();
            _settings.WhisperModelPath = WhisperModelPathBox.Text.Trim();
            _settings.PiperExecutablePath = string.IsNullOrWhiteSpace(PiperExecutablePathBox.Text) ? "piper.exe" : PiperExecutablePathBox.Text.Trim();
            _settings.PersianPiperModelPath = PersianPiperModelPathBox.Text.Trim();
            _settings.ImdbScrapingMode = (ImdbModeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Enabled";
            _settings.ConfirmBeforeDelete = ConfirmDeleteCheck.IsChecked == true;
            _settings.StartMaximized = MaximizedCheck.IsChecked == true;
            _settings.EnableAnimations = AnimationsCheck.IsChecked == true;
            _settings.CreateBackupBeforeRestore = BackupBeforeRestoreCheck.IsChecked == true;
            _settings.AutomaticBackupEnabled = AutoBackupCheck.IsChecked == true;
            _settings.AutomaticBackupIntervalDays = int.TryParse(BackupIntervalBox.Text, out var interval) ? Math.Clamp(interval, 1, 365) : 7;
            _settings.BackupRetentionCount = int.TryParse(BackupRetentionBox.Text, out var retention) ? Math.Clamp(retention, 1, 100) : 10;

            if (string.IsNullOrWhiteSpace(_settings.DataDirectory) ||
                string.IsNullOrWhiteSpace(_settings.ImageDirectory) ||
                string.IsNullOrWhiteSpace(_settings.CacheDirectory))
                throw new InvalidOperationException("Storage paths cannot be empty.");

            if (!int.TryParse(LifecycleHotDaysBox.Text, out var hotDays) ||
                !int.TryParse(LifecycleColdDaysBox.Text, out var coldDays) ||
                !int.TryParse(LifecycleArchiveDaysBox.Text, out var archiveDays) ||
                !int.TryParse(LifecycleKeepVersionsBox.Text, out var keepVersions))
                throw new InvalidOperationException("Lifecycle thresholds must be whole numbers.");
            _lifecycle.HotDays = hotDays;
            _lifecycle.ColdDays = coldDays;
            _lifecycle.ArchiveAfterDays = archiveDays;
            _lifecycle.KeepNewestVersions = keepVersions;
            _lifecycle.ArchiveRoot = string.IsNullOrWhiteSpace(LifecycleArchiveRootBox.Text)
                ? null : Path.GetFullPath(LifecycleArchiveRootBox.Text.Trim());
            await _service.SaveLifecyclePolicyAsync(_lifecycle);
            await _service.SaveAsync(_settings);
            _advancedPreviewActive=false;
            ApplyPreferences();
            ApplyBackupTabLocalization();
            ApplyMediaInfoTabLocalization();
            ApplyExternalToolsLocalization();
            LocalizationRuntime.Localize(this);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Settings saved. Data directory changes require restarting the application.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void RefreshOllamaModels_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            OllamaStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Connecting to Ollama and reading installed models…");
            var models = await new OllamaConnectionService().GetModelsAsync(OllamaUrlBox.Text);
            var selected = OllamaModelBox.Text.Trim();
            OllamaModelBox.ItemsSource = models;
            OllamaModelBox.Text = models.FirstOrDefault(x =>
                string.Equals(x, selected, StringComparison.OrdinalIgnoreCase))
                ?? (models.Count > 0 ? models[0] : selected);
            OllamaStatusText.Text = models.Count == 0
                ? "Ollama is reachable, but no models are installed. Run: ollama pull qwen3.5:4b"
                : $"Ollama is reachable. {models.Count} model(s) found: {string.Join(", ", models)}";
        }
        catch (Exception ex)
        {
            OllamaStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not reach Ollama: ") + ex.Message;
        }
    }

    private async void TestOllama_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            OllamaStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Checking Ollama server and sending a short test prompt…");
            var connection = new OllamaConnectionService();
            var models = await connection.GetModelsAsync(OllamaUrlBox.Text);
            var modelName = OllamaModelBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(modelName))
                modelName = models.FirstOrDefault() ?? "";

            if (string.IsNullOrWhiteSpace(modelName))
                throw new InvalidOperationException(
                    "Ollama is running, but no model is installed. Run: ollama pull qwen3.5:4b");

            var reply = await connection.TestModelAsync(OllamaUrlBox.Text, modelName);
            OllamaModelBox.Text = modelName;
            OllamaStatusText.Text = $"Connection successful. Model: {modelName}\nModel reply: {reply}";
        }
        catch (Exception ex)
        {
            OllamaStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Connection test failed: ") + ex.Message;
        }
    }

    private void ApplyPreferences()
    {
        LocalizationService.Current.SetLanguage(_settings.Language);
        var resolvedFont = ResolveInstalledFont(_settings.FontFamily);
        Application.Current.Resources["AppFontFamily"] = resolvedFont;
        if (Application.Current.MainWindow is Window mainWindow)
        {
            mainWindow.FontFamily = resolvedFont;
            mainWindow.FontSize = _settings.FontSize;
            var applyLayout = mainWindow.GetType().GetMethod("ApplyUserLayout");

            applyLayout?.Invoke(
                mainWindow,
                new object[]
                {
        _settings.AppLayout,
        _settings.AppDensity
                });
        }
        var source = ThemeSource(_settings.Theme, _settings.CustomThemeName);
        var dictionary = Application.Current.Resources.MergedDictionaries
            .FirstOrDefault(x => x.Contains("AppBackground"));
        if (dictionary is not null) dictionary.Source = source;
        ThemeCatalog.ClearDesignPalette();
        if (_settings.UseDesignPalette) ApplyDesignStyle(_settings.DesignStyle);
        AdvancedAppearance.Configure(_settings.AdvancedAppearancePresets, _settings.EnableAnimations);
    }

    private void DesignStyleBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || DesignStyleBox.SelectedItem is not ComboBoxItem selected) return;
        var style = selected.Tag?.ToString() ?? "CinemaPremium";
        if (UseDesignPaletteCheck.IsChecked == true) ApplyDesignStyle(style);
        StatusText.Text = LocalizationService.Current.TranslateText(
            "Design preview active. Save settings to keep this choice.");
    }

    private void DesignPalette_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || DesignStyleBox is null) return;
        ThemeCatalog.ClearDesignPalette();
        if (UseDesignPaletteCheck.IsChecked == true)
            ApplyDesignStyle((DesignStyleBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? _settings.DesignStyle);
    }

    private static void ApplyDesignStyle(string style)
    {
        var palette = style switch
        {
            "RetroCinema" => new[] { "#1A1410", "#261B14", "#34261B", "#493528", "#6A4A35", "#F7E9D2", "#CDB89A", "#D99A4E", "#D99A4E" },
            "CyberpunkNeon" => new[] { "#090B18", "#11162B", "#1A2240", "#26345C", "#3E5285", "#F0F4FF", "#A8B5D8", "#FF3EA5", "#FF3EA5" },
            "OceanGlass" => new[] { "#071722", "#0B2433", "#103347", "#19465C", "#2D657C", "#E8F8FF", "#A9C9D8", "#43D9C5", "#43D9C5" },
            "NordicLight" => new[] { "#E9EEF2", "#F5F7F9", "#FFFFFF", "#E8EDF2", "#C5D0D9", "#202A33", "#657481", "#477D91", "#477D91" },
            "WarmPaper" => new[] { "#F2EBDD", "#FAF5EA", "#FFFDF7", "#EFE6D6", "#D7C8B2", "#30271F", "#76695B", "#A85E3D", "#A85E3D" },
            "ForestNight" => new[] { "#0D1713", "#13231B", "#1B3025", "#294333", "#3B5C48", "#EDF7EF", "#B2C9B8", "#77C58A", "#77C58A" },
            "MonochromePro" => new[] { "#111315", "#191C1F", "#24282C", "#30363B", "#485158", "#F4F6F7", "#ADB6BC", "#DCE3E7", "#DCE3E7" },
            "SunsetCinema" => new[] { "#1B1118", "#291923", "#392331", "#513040", "#714253", "#FFF0E8", "#D8B9B2", "#FF946B", "#FF946B" },
            "ModernStreaming" => new[] { "#101014", "#17171E", "#22222B", "#30303B", "#41414E", "#F7F7FA", "#B9BAC5", "#E50914", "#E50914" },
            "AppleMinimal" => new[] { "#101114", "#17191E", "#202329", "#2B3038", "#3B424C", "#F5F6F8", "#B9C0CA", "#8FA9FF", "#8FA9FF" },
            "ProfessionalStudio" => new[] { "#151B22", "#1B2530", "#222F3B", "#2B3A48", "#435363", "#F0F4F8", "#AAB8C5", "#42A5F5", "#42A5F5" },
            _ => new[] { "#111014", "#1A171D", "#25212A", "#342B38", "#514253", "#F8F3FA", "#C5B8C9", "#D6AE65", "#D6AE65" }
        };
        var keys = new[] { "AppBackground", "SidebarBackground", "Surface", "SurfaceHover", "BorderColor", "TextPrimary", "TextSecondary", "AccentBrush", "AccentSoftBrush" };
        for (var i = 0; i < keys.Length; i++)
        {
            var color = (Color)ColorConverter.ConvertFromString(palette[i]);
            Application.Current.Resources[keys[i]] =
                new SolidColorBrush(color) { Opacity = i == 8 ? 0.18 : 1.0 };
        }
    }

    private static bool IsFontInstalled(string familyName) =>
        Fonts.SystemFontFamilies.Any(font =>
            string.Equals(font.Source, familyName, StringComparison.OrdinalIgnoreCase));

    private static FontFamily ResolveInstalledFont(string requested) =>
        IsFontInstalled(requested) ? new FontFamily(requested) : new FontFamily("Tahoma");

    private static string SafeThemeName(string name) =>
        string.Concat(name.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));

    private static Uri ThemeSource(string theme, string customName)
    {
        if (theme == "Custom")
            return new Uri(Path.Combine(DatabaseBootstrapper.DataDirectory,
                "Themes", SafeThemeName(customName) + ".xaml"), UriKind.Absolute);
        var safe = ThemeCatalog.ResolveId(theme);
        return new Uri($"/MovieManager.Themes;component/Themes/{safe}.xaml", UriKind.Relative);
    }


    private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || ThemeBox.SelectedItem is not ComboBoxItem selected) return;
        var themeId = selected.Tag?.ToString() ?? "Dark";
        UpdatePremiumThemeCards(themeId);
        try
        {
            var source = ThemeSource(themeId, _settings.CustomThemeName);
            var dictionary = Application.Current.Resources.MergedDictionaries
                .FirstOrDefault(x => x.Contains("AppBackground"));
            if (dictionary is not null) dictionary.Source = source;
            ThemeCatalog.ClearDesignPalette();
            if (UseDesignPaletteCheck.IsChecked == true) ApplyDesignStyle((DesignStyleBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? _settings.DesignStyle);
            StatusText.Text = LocalizationService.Current.TranslateText("Theme preview active. Save settings to keep this choice.");
        }
        catch (Exception ex)
        {
            StatusText.Text = LocalizationService.Current.TranslateText("Theme preview could not be loaded: ") + ex.Message;
        }
    }

    private void CheckPersianVoiceSetup_Click(object sender, RoutedEventArgs e)
    {
        var issues = new List<string>();
        if (!CanResolveExecutable(WhisperCliPathBox.Text)) issues.Add("Whisper CLI executable not found");
        if (!File.Exists(WhisperModelPathBox.Text.Trim())) issues.Add("Whisper model file not found");
        if (!CanResolveExecutable(PiperExecutablePathBox.Text)) issues.Add("Piper executable not found");
        var piperModel = PersianPiperModelPathBox.Text.Trim();
        if (!File.Exists(piperModel)) issues.Add("Persian Piper ONNX model not found");
        else if (!File.Exists(piperModel + ".json")) issues.Add("Piper model configuration (.onnx.json) not found");

        PersianVoiceSetupStatusText.Text = issues.Count == 0
            ? LocalizationService.Current.TranslateText("Voice setup files found. Microphone and model execution still need a live test.")
            : LocalizationService.Current.TranslateText("Voice setup needs attention: ") + string.Join(" · ", issues.Select(LocalizationService.Current.TranslateText));
        PersianVoiceSetupStatusText.Foreground = new SolidColorBrush(issues.Count == 0
            ? Color.FromRgb(52, 211, 153) : Color.FromRgb(251, 191, 36));
    }

    private static bool CanResolveExecutable(string? configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath)) return false;
        if (File.Exists(configuredPath)) return true;
        if (Path.IsPathRooted(configuredPath) || configuredPath.Contains(Path.DirectorySeparatorChar) || configuredPath.Contains(Path.AltDirectorySeparatorChar)) return false;
        var pathValue = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        return pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(directory => File.Exists(Path.Combine(directory.Trim(), configuredPath)));
    }

    private void SelectPremiumTheme_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string themeId) return;
        UseDesignPaletteCheck.IsChecked = false;
        ThemeBox.SelectedItem = FindTag(ThemeBox, themeId);
        UpdatePremiumThemeCards(themeId);
        StatusText.Text = LocalizationService.Current.TranslateText("Theme preview active. Save settings to keep this choice.");
    }

    private readonly Dictionary<string, Button> _themeCards = new();
    private void BuildThemeCards()
    {
        foreach (var theme in new ThemeCatalog().BuiltInThemes)
        {
            var dictionary = new ResourceDictionary { Source = ThemeSource(theme.Id, "") };
            var label = new TextBlock { Text = theme.DisplayName, TextWrapping = TextWrapping.Wrap, FontSize = 11, FontWeight = FontWeights.SemiBold };
            LocalizationRuntime.SetPreserveText(label, true);
            var accent = (Brush)dictionary["AccentBrush"];
            var panel = new StackPanel();
            panel.Children.Add(new Border { Background = accent, Height = 5, CornerRadius = new CornerRadius(2), Margin = new Thickness(0,0,0,5) });
            panel.Children.Add(label);
            var card = new Button { Tag=theme.Id, Content=panel, Background=(Brush)dictionary["Surface"], Foreground=(Brush)dictionary["TextPrimary"], BorderBrush=accent, Padding=new Thickness(7), Margin=new Thickness(3), MinHeight=48 };
            label.Foreground = card.Foreground;
            card.Click += SelectPremiumTheme_Click;
            _themeCards.Add(theme.Id,card);
            ThemeCardsPanel.Children.Add(card);
        }
    }
    private void ThemeSearch_Changed(object sender, RoutedEventArgs e)
    {
        if (ThemeMatchCount is null || ThemeSearchBox is null) return;
        UpdatePremiumThemeCards((ThemeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? _settings.Theme);
    }
    private void UpdatePremiumThemeCards(string selectedTheme)
    {
        var search = ThemeSearchBox.Text.Trim();
        int count = 0;
        foreach (var theme in new ThemeCatalog().BuiltInThemes)
        {
            if (!_themeCards.TryGetValue(theme.Id,out var card)) continue;
            var name = LocalizationService.Current.TranslateText(theme.DisplayName);
            bool favorite = _settings.FavoriteThemes?.Contains(theme.Id) == true;
            ((TextBlock)((StackPanel)card.Content).Children[1]).Text = (favorite ? "★ " : "") + name;
            bool visible = search.Length == 0 || name.Contains(search,StringComparison.CurrentCultureIgnoreCase) || theme.DisplayName.Contains(search,StringComparison.OrdinalIgnoreCase);
            visible = visible && (FavoriteThemesOnly.IsChecked != true || favorite);
            card.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible) count++;
            bool selected = theme.Id == selectedTheme;
            card.BorderThickness = new Thickness(selected ? 3 : 1);
            card.Opacity = selected ? 1 : .9;
        }
        ThemeMatchCount.Text = $"{count} / { _themeCards.Count }";
        var display = new ThemeCatalog().BuiltInThemes.FirstOrDefault(x => x.Id == selectedTheme)?.DisplayName ?? selectedTheme;
        SelectedThemeText.Text = LocalizationService.Current.TranslateText("Selected theme:") + " " + LocalizationService.Current.TranslateText(display);
    }

    private void ToggleThemeFavorite_Click(object sender, RoutedEventArgs e)
    {
        var id = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Dark";
        if (id == "Custom") return;
        _settings.FavoriteThemes ??= new List<string>();
        if (!_settings.FavoriteThemes.Remove(id)) _settings.FavoriteThemes.Add(id);
        UpdatePremiumThemeCards(id);
    }

    // Only visual fields travel in a preset. Never export credentials, file paths or other settings.
    private sealed class AppearancePreset
    {
        public AppearancePreset() { }
        public Dictionary<string,int>? AdvancedAppearancePresets {get;set;}
        public string Theme {get;set;} = "Dark";
        public string PosterLayout {get;set;} = "Grid";
        public string PeopleLayout {get;set;} = "Cards";
        public string PosterCardTheme {get;set;} = "Cinema";
        public string PeopleCardTheme {get;set;} = "Cinema";
        public string PosterSize {get;set;} = "Medium";
        public double CardSpacing {get;set;} = 14;
        public int CardColumns {get;set;}
        public double CardCornerRadius {get;set;} = 10;
        public double CardShadow {get;set;} = .15;
        public double CardOpacity {get;set;} = 1;
        public bool CardHoverZoom {get;set;} = true;
        public bool CardTooltips {get;set;} = true;
        public bool CardShowTitle {get;set;} = true;
        public bool CardShowYear {get;set;} = true;
        public bool CardShowRating {get;set;} = true;
        public bool CardShowGenre {get;set;} = true;
    }
    private void ExportAppearance_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var s = new AppSettings(); ReadCardAppearance(s);
            var p = new AppearancePreset { AdvancedAppearancePresets=ReadAdvancedAppearance(), Theme = ThemeCatalog.ResolveId((ThemeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()), PosterLayout=(PosterLayoutBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Grid", PeopleLayout=(PeopleLayoutBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Cards", PosterCardTheme=(PosterCardThemeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Cinema", PeopleCardTheme=s.PeopleCardTheme, PosterSize=(PosterSizeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Medium", CardSpacing=s.CardSpacing, CardColumns=s.CardColumns, CardCornerRadius=s.CardCornerRadius, CardShadow=s.CardShadow, CardOpacity=s.CardOpacity, CardHoverZoom=s.CardHoverZoom, CardTooltips=s.CardTooltips, CardShowTitle=s.CardShowTitle, CardShowYear=s.CardShowYear, CardShowRating=s.CardShowRating, CardShowGenre=s.CardShowGenre };
            var dialog = new SaveFileDialog { Filter="MovieManager appearance (*.json)|*.json", FileName="MovieManager-Appearance.json" };
            if (dialog.ShowDialog() == true) File.WriteAllText(dialog.FileName,System.Text.Json.JsonSerializer.Serialize(p,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex) { ShowError(ex); }
    }
    private void ImportAppearance_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog { Filter="MovieManager appearance (*.json)|*.json" };
            if (dialog.ShowDialog() != true) return;
            if (new FileInfo(dialog.FileName).Length > 65536) throw new InvalidOperationException("Appearance preset is too large.");
            var p = System.Text.Json.JsonSerializer.Deserialize<AppearancePreset>(File.ReadAllText(dialog.FileName)) ?? throw new InvalidOperationException("Invalid appearance preset.");
            ThemeBox.SelectedItem = FindTag(ThemeBox,ThemeCatalog.ResolveId(p.Theme));
            UseDesignPaletteCheck.IsChecked=false;
            PosterLayoutBox.SelectedItem=FindTag(PosterLayoutBox,LibraryLayouts.Get(false,p.PosterLayout).Id);
            PeopleLayoutBox.SelectedItem=FindTag(PeopleLayoutBox,LibraryLayouts.Get(true,p.PeopleLayout).Id);
            PosterCardThemeBox.SelectedItem=FindTag(PosterCardThemeBox,LibraryLayouts.CardThemes.Contains(p.PosterCardTheme)?p.PosterCardTheme:"Cinema");
            PosterSizeBox.SelectedItem=FindTag(PosterSizeBox,p.PosterSize) ?? FindTag(PosterSizeBox,"Medium");
            LoadCardAppearance(new AppSettings { PeopleCardTheme=LibraryLayouts.CardThemes.Contains(p.PeopleCardTheme)?p.PeopleCardTheme:"Cinema", CardSpacing=Math.Clamp(p.CardSpacing,0,30), CardColumns=Math.Clamp(p.CardColumns,0,12), CardCornerRadius=Math.Clamp(p.CardCornerRadius,0,32), CardShadow=Math.Clamp(p.CardShadow,0,1), CardOpacity=Math.Clamp(p.CardOpacity,.3,1), CardHoverZoom=p.CardHoverZoom, CardTooltips=p.CardTooltips, CardShowTitle=p.CardShowTitle, CardShowYear=p.CardShowYear, CardShowRating=p.CardShowRating, CardShowGenre=p.CardShowGenre });
            if(p.AdvancedAppearancePresets is not null) LoadAdvancedAppearance(p.AdvancedAppearancePresets);
            StatusText.Text=LocalizationService.Current.TranslateText("Appearance preset imported. Save settings to apply.");
        }
        catch(Exception ex) { ShowError(ex); }
    }

    private void GenerateTheme_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _settings.CustomThemeName = CustomThemeNameBox.Text;
            _settings.CustomBackground = CustomBackgroundBox.Text.Trim();
            _settings.CustomSurface = CustomSurfaceBox.Text.Trim();
            _settings.CustomText = CustomTextBox.Text.Trim();
            _settings.CustomAccent = CustomAccentBox.Text.Trim();
            var path = _service.CreateCustomTheme(_settings);
            _settings.Theme = "Custom";
            _settings.UseDesignPalette = false;
            UseDesignPaletteCheck.IsChecked = false;
            ThemeBox.SelectedItem = FindTag(ThemeBox, "Custom");
            ApplyPreferences();
            StatusText.Text = $"Custom theme created: {path}";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void BrowseMediaInfoCli_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = LocalizationService.Current.TranslateText("Select MediaInfo CLI executable"),
            Filter = "MediaInfo CLI|mediainfo.exe|" + LocalizationService.Current.TranslateText("Executable files") + "|*.exe",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true) return;
        MediaInfoCliPathBox.Text = dialog.FileName;
        SetMediaInfoStatus("MediaInfo CLI path selected. Test it, then save settings.");
    }

    private async void TestMediaInfoCli_Click(object sender, RoutedEventArgs e)
    {
        var executable = MediaInfoCliPathBox.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(executable)) executable = "mediainfo.exe";
        TestMediaInfoCliButton.IsEnabled = false;
        SetMediaInfoStatus("Testing MediaInfo CLI…");
        using var process = new Process();
        try
        {
            process.StartInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            process.StartInfo.ArgumentList.Add("--Version");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if (!process.Start()) throw new InvalidOperationException(LocalizationService.Current.TranslateText("MediaInfo CLI could not start."));
            var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            var output = (await outputTask).Trim();
            var error = (await errorTask).Trim();
            if (process.ExitCode != 0 || !((output + "\n" + error).Contains("MediaInfo", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(LocalizationService.Current.TranslateText("The selected file does not appear to be MediaInfo CLI.") + " " + error);
            var version = (output + "\n" + error).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(line => line.Contains("MediaInfo", StringComparison.OrdinalIgnoreCase))?.Trim() ?? "MediaInfo CLI";
            SetMediaInfoStatus("MediaInfo CLI is ready.", version, "Save settings to use this path for every movie.");
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            SetMediaInfoStatus("MediaInfo CLI test timed out. Choose the CLI executable, not the graphical app.");
        }
        catch (Exception ex)
        {
            SetMediaInfoStatus("MediaInfo CLI could not be started:", ex.Message);
        }
        finally { TestMediaInfoCliButton.IsEnabled = true; }
    }

    private void BrowseWhisperCli_Click(object sender, RoutedEventArgs e) => BrowseExecutable(WhisperCliPathBox, "whisper-cli.exe");
    private void BrowsePiperExe_Click(object sender, RoutedEventArgs e) => BrowseExecutable(PiperExecutablePathBox, "piper.exe");
    private void BrowseWhisperModel_Click(object sender, RoutedEventArgs e) => BrowseModel(WhisperModelPathBox, "Whisper GGML model|*.bin|All files|*.*");
    private void BrowsePiperModel_Click(object sender, RoutedEventArgs e) => BrowseModel(PersianPiperModelPathBox, "Piper voice model|*.onnx|All files|*.*");

    private static void BrowseExecutable(TextBox target, string preferredName)
    {
        var dialog = new OpenFileDialog { Title = "Select " + preferredName, Filter = "Executable files|*.exe|All files|*.*", CheckFileExists = true };
        if (dialog.ShowDialog() == true) target.Text = dialog.FileName;
    }

    private static void BrowseModel(TextBox target, string filter)
    {
        var dialog = new OpenFileDialog { Title = "Select local speech model", Filter = filter, CheckFileExists = true };
        if (dialog.ShowDialog() == true) target.Text = dialog.FileName;
    }

    private void BrowseMpv_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select mpv.exe",
            Filter = "MPV executable|mpv.exe|Executable files|*.exe|All files|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() == true) MpvExecutableBox.Text = dialog.FileName;
    }

    private void BrowseData_Click(object sender, RoutedEventArgs e) => BrowseFolder(DataDirectoryBox);
    private void BrowseImages_Click(object sender, RoutedEventArgs e) => BrowseFolder(ImageDirectoryBox);
    private void BrowseCache_Click(object sender, RoutedEventArgs e) => BrowseFolder(CacheDirectoryBox);

    private static void BrowseFolder(TextBox target)
    {
        var dialog = new OpenFolderDialog { Title = "Select folder", Multiselect = false };
        if (dialog.ShowDialog() == true) target.Text = dialog.FolderName;
    }

    private async void Backup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = await new BackupService().CreateBackupAsync(BackupPasswordBox.Password);
            var removed = new BackupService().PruneOldBackups(_settings.BackupRetentionCount);
            await RefreshBackupListAsync();
            StatusText.Text = $"Full backup created. Old backups removed: {removed}.";
            MovieManager.Localization.LocalizedMessageBox.Show(path, "Backup complete", MessageBoxButton.OK, MessageBoxImage.Information);
            BackupPasswordBox.Clear();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task RefreshBackupListAsync()
    {
        BackupsList.ItemsSource = new BackupService().ListBackups();
        BackupsList.SelectedIndex = 0;
        await Task.CompletedTask;
    }

    private async void RefreshBackups_Click(object sender, RoutedEventArgs e) =>
        await RefreshBackupListAsync();

    private async void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import Movie Manager backup",
            Filter = "Movie Manager backup|*.zip;*.mmbak|All files|*.*"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var destination = Path.Combine(new BackupService().BackupDirectory, Path.GetFileName(dialog.FileName));
            if (!string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
                File.Copy(dialog.FileName, destination, true);
            await RefreshBackupListAsync();
            BackupsList.SelectedItem = ((IEnumerable<BackupInfo>)BackupsList.ItemsSource!)
                .FirstOrDefault(x => string.Equals(x.FilePath, destination, StringComparison.OrdinalIgnoreCase));
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Backup imported. Verify it before restoring.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        if (BackupsList.SelectedItem is not BackupInfo backup) return;
        var dialog = new SaveFileDialog
        {
            FileName = backup.FileName,
            Filter = "Movie Manager backup|*.zip;*.mmbak|All files|*.*"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            File.Copy(backup.FilePath, dialog.FileName, true);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Backup exported to the selected location.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void VerifyBackup_Click(object sender, RoutedEventArgs e)
    {
        if (BackupsList.SelectedItem is not BackupInfo backup) return;
        try
        {
            await new BackupService().VerifyAsync(backup.FilePath, BackupPasswordBox.Password);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Backup verified: archive is readable and database integrity check passed.");
            BackupPasswordBox.Clear();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (BackupsList.SelectedItem is not BackupInfo backup) return;
        var answer = MovieManager.Localization.LocalizedMessageBox.Show(
            "Restore this backup? The current database will be replaced. A safety backup is created first when enabled. Restart the application after restore.",
            "Confirm restore", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;
        try
        {
            await new BackupService().RestoreAsync(
                backup.FilePath,
                BackupPasswordBox.Password,
                restoreAssets: RestoreAssetsCheck.IsChecked == true,
                createSafetyBackup: _settings.CreateBackupBeforeRestore);
            BackupPasswordBox.Clear();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Restore completed. Close and restart Movie Manager to reload all data.");
            MovieManager.Localization.LocalizedMessageBox.Show("Restore completed. Please close and restart Movie Manager.",
                "Restore complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void DeleteBackup_Click(object sender, RoutedEventArgs e)
    {
        if (BackupsList.SelectedItem is not BackupInfo backup) return;
        if (MovieManager.Localization.LocalizedMessageBox.Show($"Delete {backup.FileName}?", "Delete backup",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            File.Delete(backup.FilePath);
            await RefreshBackupListAsync();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Backup deleted.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void PruneBackups_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var keep = int.TryParse(BackupRetentionBox.Text, out var count) ? count : 10;
            var removed = new BackupService().PruneOldBackups(keep);
            await RefreshBackupListAsync();
            StatusText.Text = $"Removed {removed} old backup(s).";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var count = _service.ClearCache(CacheDirectoryBox.Text);
            StatusText.Text = $"Cache cleared. Deleted {count} files.";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = MovieManager.Infrastructure.Data.DatabaseBootstrapper.DataDirectory;
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ShowError(Exception ex)
    {
        StatusText.Text = ex.Message;
        MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Settings", MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
