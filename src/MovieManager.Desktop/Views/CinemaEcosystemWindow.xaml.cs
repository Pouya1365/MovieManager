using System.IO;
using System.ComponentModel;
using MovieManager.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using MovieManager.Core.Entities;
using MovieManager.Desktop.Services;
using MovieManager.Modules.Profiles.Services;
using MovieManager.Modules.Movies.Views;

namespace MovieManager.Desktop.Views;

public partial class CinemaEcosystemWindow : Window
{
    private readonly CinemaEcosystemService _service = new();
    private readonly PluginCatalogService _plugins = new();
    private readonly LocalPublicApiService _api = new();
    private int ProfileId => ActiveProfileContext.Current?.Id ?? 1;

    public CinemaEcosystemWindow()
    {
        InitializeComponent();
        ApplyEcosystemLanguage();
        LocalizationService.Current.PropertyChanged += LanguageChanged;
        Loaded += async (_, _) => { ApplyEcosystemLanguage(); await RefreshCommandCenterAsync(); await LoadValuationsAsync(); await RefreshMetadataPolicyAsync(); };
        Closed += async (_, _) => { LocalizationService.Current.PropertyChanged -= LanguageChanged; await _api.DisposeAsync(); };
    }


    // UI language is applied explicitly because runtime localization of dynamically generated
    // DataGrid columns and programmatic Button.Content can occur after the initial Loaded pass.
    private static bool IsFa => LocalizationService.Current.Language.Equals("fa", StringComparison.OrdinalIgnoreCase);
    private static string Ui(string english, string persian) => IsFa ? persian : LocalizationService.Current.TranslateText(english);

    private static readonly Dictionary<string, string> ColumnNamesFa = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Metric"] = "شاخص", ["Value"] = "مقدار", ["Id"] = "شناسه", ["ProfileId"] = "شناسه پروفایل",
        ["CollectionId"] = "شناسه مجموعه", ["CatalogType"] = "نوع محتوای آرشیو", ["CatalogItemId"] = "شناسه اثر",
        ["EstimatedValue"] = "ارزش تخمینی", ["PurchaseCost"] = "قیمت خرید", ["CurrencyCode"] = "کد ارز",
        ["ConditionGrade"] = "وضعیت فیزیکی", ["ValuationMethod"] = "روش ارزش‌گذاری", ["SourceName"] = "نام منبع",
        ["SourceUrl"] = "نشانی منبع", ["ValuedUtc"] = "زمان ارزش‌گذاری", ["FieldKey"] = "کلید فراداده",
        ["PreferredProvider"] = "منبع ترجیحی", ["AllowOllamaFallback"] = "جایگزین Ollama مجاز",
        ["RequirePreviewApproval"] = "تأیید پیش‌نمایش لازم", ["UpdatedUtc"] = "آخرین به‌روزرسانی",
        ["SourceMovieId"] = "شناسه فیلم مبدأ", ["TargetMovieId"] = "شناسه فیلم پیشنهادی",
        ["TargetTitle"] = "عنوان فیلم پیشنهادی", ["Score"] = "امتیاز ارتباط", ["Reasons"] = "دلایل پیشنهاد",
        ["Name"] = "نام افزونه", ["Version"] = "نسخه", ["ManifestPath"] = "مسیر مانیفست",
        ["AssemblyPath"] = "مسیر فایل اجرایی", ["Sha256"] = "اثر انگشت SHA-256", ["IsEnabled"] = "فعال",
        ["IsTrusted"] = "مورد اعتماد", ["SignatureVerified"] = "امضای تأییدشده",
        ["PublisherFingerprint"] = "اثر انگشت ناشر",
    };

    private void LocalizedColumn_AutoGeneratingColumn(object? sender, DataGridAutoGeneratingColumnEventArgs e)
    {
        if (e.Column is null) return;
        e.Column.Header = ColumnName(e.PropertyName);
    }

    private static string ColumnName(string propertyName) =>
        IsFa && ColumnNamesFa.TryGetValue(propertyName, out var fa) ? fa :
            LocalizationService.Current.TranslateText(propertyName);

    private static string LocalizeCondition(string grade) => grade switch
    {
        "Unknown" => Ui("Unknown", "نامشخص"),
        "Mint" => Ui("Mint", "کاملاً نو"),
        "Like New" => Ui("Like New", "در حد نو"),
        "Very Good" => Ui("Very Good", "بسیار خوب"),
        "Good" => Ui("Good", "خوب"),
        "Fair" => Ui("Fair", "قابل قبول"),
        _ => grade
    };

    private static string LocalizeGenre(string genre)
    {
        if (!IsFa) return genre;
        return genre.ToLowerInvariant() switch
        {
            "action" => "اکشن", "adventure" => "ماجراجویی", "animation" => "انیمیشن",
            "comedy" => "کمدی", "crime" => "جنایی", "documentary" => "مستند", "drama" => "درام",
            "family" => "خانوادگی", "fantasy" => "فانتزی", "history" => "تاریخی",
            "horror" => "ترسناک", "music" => "موسیقی", "mystery" => "معمایی",
            "romance" => "عاشقانه", "science fiction" or "sci-fi" => "علمی‌تخیلی",
            "thriller" => "هیجان‌انگیز", "war" => "جنگی", "western" => "وسترن",
            _ => genre
        };
    }

    private void LanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LocalizationService.Language)) return;
        Dispatcher.InvokeAsync(async () =>
        {
            if (!IsLoaded) return;
            ApplyEcosystemLanguage();
            await RefreshCommandCenterAsync();
            await LoadValuationsAsync();
            await RefreshMetadataPolicyAsync();
            if (StatsGrid.ItemsSource is not null) RefreshStats_Click(this, new RoutedEventArgs());
            if (RecommendationsGrid.ItemsSource is not null) LoadRecommendations_Click(this, new RoutedEventArgs());
        });
    }

    private void ApplyEcosystemLanguage()
    {
        RefreshStatusButton.Content = Ui("Refresh status", "به‌روزرسانی وضعیت");
        MaintenanceButton.Content = Ui("Run safe maintenance", "انجام نگهداری ایمن");
        DiscoverPluginsButton.Content = Ui("Discover plugins", "جستجوی افزونه‌ها");
        StartApiButton.Content = Ui("Start local API", "راه‌اندازی API محلی");
        StopApiButton.Content = Ui("Stop local API", "توقف API محلی");
        RefreshStatisticsButton.Content = Ui("Refresh statistics", "به‌روزرسانی آمار");
        BuildGraphButton.Content = Ui("Build recommendation graph", "ساخت نمودار پیشنهادها");
        LoadGraphButton.Content = Ui("Load graph", "بارگذاری نمودار");
        SaveValuationButton.Content = Ui("Save valuation", "ذخیره ارزش‌گذاری");
        ExportMarketplaceButton.Content = Ui("Export share package", "خروجی بسته اشتراک");
        ImportMarketplaceButton.Content = Ui("Import package", "ورود بسته");
        ExportSyncButton.Content = Ui("Export pending sync package", "خروجی تغییرات در انتظار");
        ImportSyncButton.Content = Ui("Import sync package", "ورود بسته همگام‌سازی");
        SaveMetadataPolicyButton.Content = Ui("Save field policy", "ذخیره سیاست فیلد");
        RefreshMetadataPolicyButton.Content = Ui("Refresh", "تازه‌سازی");
        InstallPluginButton.Content = Ui("Install plugin package", "نصب بسته افزونه");
        UninstallPluginButton.Content = Ui("Uninstall selected", "حذف افزونه انتخاب‌شده");
        ReviewSignatureButton.Content = Ui("Review signature", "بررسی امضای دیجیتال");
        TrustPublisherButton.Content = Ui("Trust publisher", "اعتماد به ناشر");
        RevokePublisherButton.Content = Ui("Revoke publisher", "لغو اعتماد به ناشر");
        TrustPluginButton.Content = Ui("Trust selected plugin", "اعتماد به افزونه انتخاب‌شده");
        RevokeTrustButton.Content = Ui("Revoke trust", "لغو اعتماد");
        CreateTokenButton.Content = Ui("Create read-only API token", "ساخت توکن API فقط‌خواندنی");
        OpenCinemaAiButton.Content = Ui("Open Cinema AI", "باز کردن هوش مصنوعی سینما");
        ScanPluginFolderButton.Content = Ui("Scan plugin folder", "اسکن پوشه افزونه‌ها");
        OllamaFallbackCheck.Content = Ui("Ollama fallback", "استفاده از Ollama در صورت نبود داده");
        PreviewApprovalCheck.Content = Ui("Preview approval always required", "تأیید پیش‌نمایش همیشه الزامی است");
        // The visible labels change; Tag retains the exact persisted condition/provider code.
        foreach (var item in ConditionBox.Items.OfType<ComboBoxItem>())
            item.Content = LocalizeCondition(item.Tag?.ToString() ?? "Unknown");
        foreach (var item in MetadataProviderBox.Items.OfType<ComboBoxItem>())
        {
            var key = item.Tag?.ToString() ?? "TMDB";
            item.Content = key == "Manual" ? Ui("Manual", "دستی") : key;
        }
        // Static DataGrid columns are created before Loaded; generated columns use the
        // AutoGeneratingColumn hook. Re-apply names when the active UI language changes.
        foreach (var column in StatsGrid.Columns)
        {
            if (column is DataGridBoundColumn bound && bound.Binding is System.Windows.Data.Binding b)
                column.Header = ColumnName(b.Path?.Path ?? column.Header?.ToString() ?? "");
        }
        foreach (var grid in new[] { RecommendationsGrid, ValuationsGrid, MetadataPolicyGrid, PluginsGrid })
        {
            foreach (var col in grid.Columns)
            {
                if (col is DataGridBoundColumn bound && bound.Binding is System.Windows.Data.Binding binding)
                    col.Header = ColumnName(binding.Path?.Path ?? col.Header?.ToString() ?? "");
            }
        }
    }

    private async void RefreshCommandCenter_Click(object sender, RoutedEventArgs e) => await RefreshCommandCenterAsync();
    private async Task RefreshCommandCenterAsync()
    {
        try
        {
            var s = await _service.GetCommandCenterSnapshotAsync();
            MoviesValue.Text = s.Movies.ToString("N0"); SeriesValue.Text = s.Series.ToString("N0");
            MissingValue.Text = (s.MissingMovieFiles + s.MissingEpisodeFiles).ToString("N0");
            SyncValue.Text = s.PendingSyncChanges.ToString("N0"); AlertsValue.Text = s.UnresolvedAlerts.ToString("N0");
            CommandLog.Text = $"{Ui("Updated", "آخرین به‌روزرسانی")}: {s.GeneratedUtc.ToLocalTime():g}\n{Ui("Media files", "فایل‌های رسانه‌ای")}: {s.MovieFiles + s.EpisodeFiles}\n{Ui("Missing movie files", "فایل‌های فیلم مفقود")}: {s.MissingMovieFiles}\n{Ui("Missing episode files", "فایل‌های قسمت‌های مفقود")}: {s.MissingEpisodeFiles}\n{Ui("Enabled plugins", "افزونه‌های فعال")}: {s.EnabledPlugins}\n{Ui("Unresolved alerts", "هشدارهای حل‌نشده")}: {s.UnresolvedAlerts}\n{Ui("Local API", "رابط API محلی")}: {(_api.IsRunning ? Ui("Running on 127.0.0.1:18765", "فعال در 127.0.0.1:18765") : Ui("Stopped", "متوقف"))}";
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Command Center refreshed.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void RunMaintenance_Click(object sender, RoutedEventArgs e)
    {
        try { var result = await _service.RunSafeMaintenanceAsync(); await RefreshCommandCenterAsync(); CommandLog.Text = result.Summary; StatusText.Text = Ui($"Maintenance run #{result.RunId} completed.", $"عملیات نگهداری شماره {result.RunId} انجام شد."); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void RefreshStats_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var s = await _service.GetWatchStatisticsAsync(ProfileId);
            StatsGrid.ItemsSource = new[]
            {
                new { Metric = Ui("Movie sessions", "جلسات تماشای فیلم"), Value = s.MovieSessions.ToString("N0") },
                new { Metric = Ui("Episode sessions", "جلسات تماشای قسمت‌ها"), Value = s.EpisodeSessions.ToString("N0") },
                new { Metric = Ui("Watch hours", "ساعت‌های تماشا"), Value = s.WatchHours.ToString("N1") },
                new { Metric = Ui("Average personal rating", "میانگین امتیاز شخصی"), Value = s.AverageRating.ToString("0.0") },
                new { Metric = Ui("Monthly activity", "فعالیت ماهانه"), Value = string.Join(" | ", s.MonthlySessions.Select(x => $"{x.Key}: {x.Value}")) },
                new { Metric = Ui("Top genres", "ژانرهای پرتماشا"), Value = string.Join(", ", s.GenreCounts.OrderByDescending(x => x.Value).Take(8).Select(x => $"{LocalizeGenre(x.Key)} ({x.Value})")) },
                new { Metric = Ui("Most watched directors", "کارگردانان پرتماشا"), Value = string.Join(", ", s.MostWatchedDirectors) }
            };
            StatusText.Text = s.MovieSessions + s.EpisodeSessions == 0
                ? Ui("No watch sessions recorded for this profile yet.", "برای این پروفایل هنوز جلسه تماشایی ثبت نشده است؛ از پخش‌کننده داخلی استفاده کنید.")
                : Ui("Profile-specific watch statistics loaded.", "آمار تماشای پروفایل بارگذاری شد.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void BuildRecommendations_Click(object sender, RoutedEventArgs e)
    {
        try { var results = await _service.RebuildRecommendationGraphAsync(ProfileId); DisplayRecommendations(results); RenderRecommendationGraph(results); if (results.Count > 0) StatusText.Text = Ui($"Generated {results.Count} explainable recommendation edges.", $"{results.Count} ارتباط پیشنهادی قابل توضیح ساخته شد."); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void LoadRecommendations_Click(object sender, RoutedEventArgs e)
    {
        try { var results = await _service.GetRecommendationGraphAsync(ProfileId); DisplayRecommendations(results); RenderRecommendationGraph(results); }
        catch (Exception ex) { ShowError(ex); }
    }

    private void DisplayRecommendations(IReadOnlyList<RecommendationResult> results)
    {
        RecommendationsGrid.ItemsSource = results.Select(x => new
        {
            x.SourceMovieId, x.TargetMovieId, x.TargetTitle,
            Score = x.Score.ToString("0.00"),
            Reasons = string.Join("؛ ", x.Reasons.Select(LocalizeRecommendationReason))
        }).ToList();
        if (results.Count == 0)
            StatusText.Text = Ui("No recommendation links found. Register films and their watch states, then build the graph.",
                "ارتباط پیشنهادی پیدا نشد؛ ابتدا فیلم و وضعیت تماشا را ثبت کنید و نمودار را بسازید.");
    }

    private static string LocalizeRecommendationReason(string reason)
    {
        if (!IsFa) return reason;
        if (reason.StartsWith("Shared genres: ", StringComparison.Ordinal))
            return "ژانرهای مشترک: " + string.Join("، ", reason["Shared genres: ".Length..].Split(',', StringSplitOptions.TrimEntries).Select(LocalizeGenre));
        if (reason.StartsWith("Shared cast/crew: ", StringComparison.Ordinal))
            return "بازیگران و عوامل مشترک: " + reason["Shared cast/crew: ".Length..];
        return reason switch
        {
            "Linked in Cinema Universe" => "دارای ارتباط در جهان سینمایی",
            "Previously liked by this profile" => "قبلاً مورد پسند این پروفایل بوده",
            _ => reason
        };
    }

    private void RenderRecommendationGraph(IReadOnlyList<RecommendationResult> results)
    {
        RecommendationCanvas.Children.Clear();
        GraphEmptyHint.Visibility = results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var rows = results.OrderByDescending(x => x.Score).Take(24).ToList();
        if (rows.Count == 0) return;
        var sources = rows.Select(x => x.SourceMovieId).Distinct().Take(4).ToList();
        var targets = rows.GroupBy(x => x.TargetMovieId).Select(x => x.First()).Take(18).ToList();
        var sourcePositions = new Dictionary<int, Point>();
        for (var i = 0; i < sources.Count; i++)
        {
            var point = new Point(130, 65 + i * 95); sourcePositions[sources[i]] = point;
        }
        var targetPositions = new Dictionary<int, Point>();
        for (var i = 0; i < targets.Count; i++)
        {
            var point = new Point(640, 28 + i * 21); targetPositions[targets[i].TargetMovieId] = point;
        }
        // Draw edges first and nodes afterwards so labels remain legible.
        foreach (var edge in rows)
        {
            if (!sourcePositions.TryGetValue(edge.SourceMovieId, out var from) || !targetPositions.TryGetValue(edge.TargetMovieId, out var to)) continue;
            RecommendationCanvas.Children.Add(new Line { X1 = from.X + 82, Y1 = from.Y, X2 = to.X - 8, Y2 = to.Y, Stroke = new SolidColorBrush(Color.FromRgb(93, 111, 143)), StrokeThickness = Math.Max(1, edge.Score * 3), Opacity = .55 });
        }
        foreach (var source in sources) AddGraphNode(sourcePositions[source], $"{Ui("Source", "مبدأ")} #{source}", true);
        foreach (var target in targets) AddGraphNode(targetPositions[target.TargetMovieId], target.TargetTitle, false);
    }

    private void AddGraphNode(Point point, string label, bool source)
    {
        var ellipse = new Ellipse { Width = source ? 18 : 12, Height = source ? 18 : 12,
            Fill = new SolidColorBrush(source ? Color.FromRgb(105, 145, 220) : Color.FromRgb(76, 180, 150)) };
        Canvas.SetLeft(ellipse, point.X); Canvas.SetTop(ellipse, point.Y - ellipse.Height / 2); RecommendationCanvas.Children.Add(ellipse);
        var text = new TextBlock { Text = label, Foreground = Brushes.White, FontSize = 12, MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis };
        Canvas.SetLeft(text, point.X + 22); Canvas.SetTop(text, point.Y - 9); RecommendationCanvas.Children.Add(text);
    }

    private async void SaveValuation_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!decimal.TryParse(ValuationAmountBox.Text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var amount))
                throw new InvalidOperationException(Ui("Enter the estimated value using decimal format, e.g. 125.50.", "ارزش تخمینی را به‌صورت عدد وارد کنید؛ مثلاً 125.50."));
            int? collectionId = int.TryParse(ValuationCollectionIdBox.Text, out var parsed) ? parsed : null;
            decimal? cost = decimal.TryParse(PurchaseCostBox.Text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var parsedCost) ? parsedCost : null;
            var condition = (ConditionBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Unknown";
            await _service.SaveValuationAsync(new CollectionMarketValuation { ProfileId = ProfileId, CollectionId = collectionId, EstimatedValue = amount, PurchaseCost = cost, CurrencyCode = CurrencyBox.Text, ConditionGrade = condition, ValuationMethod = "ManualEstimate", SourceName = "User" });
            await LoadValuationsAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Valuation saved as a dated estimate, not a guaranteed market price.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task LoadValuationsAsync()
    {
        try
        {
            var rows = await _service.GetValuationsAsync(ProfileId);
            ValuationsGrid.ItemsSource = rows.Select(x => new
            {
                x.Id, x.CollectionId, x.CatalogType, x.CatalogItemId, x.EstimatedValue, x.PurchaseCost,
                x.CurrencyCode, ConditionGrade = LocalizeCondition(x.ConditionGrade),
                ValuationMethod = x.ValuationMethod == "ManualEstimate" ? Ui("Manual estimate", "برآورد دستی") : x.ValuationMethod, x.SourceName, x.SourceUrl, x.ValuedUtc
            }).ToList();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ExportMarketplace_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!int.TryParse(MarketplaceCollectionIdBox.Text, out var id)) throw new InvalidOperationException(Ui("Enter a collection ID.", "شناسه مجموعه را وارد کنید."));
            var json = await _service.ExportCollectionPackageAsync(id, ProfileId);
            var dialog = new SaveFileDialog { FileName = "MovieManager-Collection-Package.json", Filter = Ui("Collection package", "بسته مجموعه") + "|*.json" };
            if (dialog.ShowDialog(this) == true) await File.WriteAllTextAsync(dialog.FileName, json);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Collection package prepared. No media files or private data were included.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ImportMarketplace_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog { Filter = Ui("Collection package", "بسته مجموعه") + "|*.json" };
            if (dialog.ShowDialog(this) != true) return;
            var json = await File.ReadAllTextAsync(dialog.FileName);
            var id = await _service.ImportCollectionPackageAsync(json, ProfileId);
            StatusText.Text = Ui($"Imported collection #{id}. Only catalog items already in your library were linked.", $"مجموعه شماره {id} وارد شد؛ فقط فیلم‌های موجود در کتابخانه پیوند داده شدند.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ExportSync_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var json = await _service.ExportSyncPackageAsync(SyncDeviceIdBox.Text.Trim());
            var dialog = new SaveFileDialog { FileName = "MovieManager-Sync-Package.json", Filter = Ui("Sync package", "بسته همگام‌سازی") + "|*.json" };
            if (dialog.ShowDialog(this) == true) await File.WriteAllTextAsync(dialog.FileName, json);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Pending changes exported. They remain pending until acknowledged by a future sync workflow.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ImportSync_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog { Filter = Ui("Sync package", "بسته همگام‌سازی") + "|*.json" };
            if (dialog.ShowDialog(this) != true) return;
            var result = await _service.ImportSyncPackageAsync(await File.ReadAllTextAsync(dialog.FileName), SyncDeviceIdBox.Text.Trim());
            await RefreshCommandCenterAsync();
            StatusText.Text = Ui($"Staged {result.Imported} changes; {result.Conflicts} conflicts require manual review.", $"{result.Imported} تغییر در صف بررسی قرار گرفت؛ {result.Conflicts} تعارض به بررسی دستی نیاز دارد.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void SaveMetadataPolicy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var provider = (MetadataProviderBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "TMDB";
            await _service.SaveMetadataFieldPreferenceAsync(new MetadataFieldPreference
            {
                CatalogType = "Movie", FieldKey = MetadataFieldBox.Text.Trim(), PreferredProvider = provider,
                AllowOllamaFallback = OllamaFallbackCheck.IsChecked == true,
                RequirePreviewApproval = true
            });
            await RefreshMetadataPolicyAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Field-level metadata source policy saved.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void RefreshMetadataPolicy_Click(object sender, RoutedEventArgs e) => await RefreshMetadataPolicyAsync();
    private async Task RefreshMetadataPolicyAsync()
    {
        try
        {
            var rows = await _service.GetMetadataFieldPreferencesAsync();
            MetadataPolicyGrid.ItemsSource = rows.Select(x => new
            {
                x.Id, x.CatalogType, x.FieldKey, x.PreferredProvider, x.AllowOllamaFallback,
                x.RequirePreviewApproval, x.UpdatedUtc
            }).ToList();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void OpenCinemaAi_Click(object sender, RoutedEventArgs e)
    {
        var window = new CinemaIntelligenceWindow { Owner = this };
        window.ShowDialog();
    }

    private async void InstallPlugin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog { Filter = Ui("MovieManager plugin package", "بسته افزونه MovieManager") + "|*.zip", Title = Ui("Install plugin package", "نصب بسته افزونه") };
            if (dialog.ShowDialog(this) != true) return;
            var result = await _plugins.InstallPackageAsync(dialog.FileName);
            PluginsGrid.ItemsSource = await _plugins.DiscoverAsync();
            StatusText.Text = Ui($"Installed {result.DisplayName} ({result.Version}). Plugin remains disabled and untrusted.",
                $"افزونه {result.DisplayName} نسخه {result.Version} نصب شد، اما همچنان غیرفعال و فاقد اعتماد است. اثر انگشت ناشر: {result.PublisherFingerprint}. دسترسی‌ها: {string.Join("، ", result.Permissions)}");
            MovieManager.Localization.LocalizedMessageBox.Show(this,
                Ui("The package was installed and validated. It has NOT been trusted or executed. Review its publisher, source and requested permissions before granting trust.", "بسته نصب و اعتبارسنجی شد، اما هنوز به آن اعتماد نشده و هیچ کدی از آن اجرا نشده است. قبل از اعتماد، ناشر، منبع و دسترسی‌های درخواستی را بررسی کنید."),
                Ui("Plugin installed safely", "نصب ایمن افزونه"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void UninstallPlugin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PluginsGrid.SelectedItem is not PluginCatalogItem plugin) throw new InvalidOperationException(Ui("Select a plugin first.", "ابتدا یک افزونه را از جدول انتخاب کنید."));
            if (MovieManager.Localization.LocalizedMessageBox.Show(this,
                Ui($"Remove plugin {plugin.Name} ({plugin.Id}) and its installed files? This cannot be undone.", $"افزونه {plugin.Name} ({plugin.Id}) و فایل‌های نصب‌شده آن حذف شوند؟ این عمل برگشت‌پذیر نیست."),
                Ui("Uninstall plugin", "حذف افزونه"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            await _plugins.UninstallAsync(plugin.Id);
            PluginsGrid.ItemsSource = await _plugins.DiscoverAsync();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Plugin uninstalled. Plugin code was never executed.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void DiscoverPlugins_Click(object sender, RoutedEventArgs e)
    {
        try { PluginsGrid.ItemsSource = await _plugins.DiscoverAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Plugins discovered. All newly discovered plugins remain disabled and untrusted."); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ReviewPluginSignature_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PluginsGrid.SelectedItem is not PluginCatalogItem plugin) throw new InvalidOperationException(Ui("Select a plugin first.", "ابتدا یک افزونه را از جدول انتخاب کنید."));
            var info = await _plugins.GetSignatureInfoAsync(plugin.Id);
            MovieManager.Localization.LocalizedMessageBox.Show(this,
                Ui($"Publisher: {info.Publisher}\nAlgorithm: {info.Algorithm}\nFingerprint: {info.Fingerprint}\nSignature valid: {info.SignatureValid}\nPublisher trusted on this device: {info.PublisherTrusted}\n\nA valid signature proves package integrity under this key, not that the publisher is inherently safe.",
                   $"ناشر: {info.Publisher}\nالگوریتم: {info.Algorithm}\nاثر انگشت: {info.Fingerprint}\nاعتبار امضا: {info.SignatureValid}\nاعتماد به ناشر در دستگاه: {info.PublisherTrusted}\n\nامضای معتبر فقط تمامیت بسته را تأیید می‌کند و به معنی امن‌بودن ناشر نیست."),
                Ui("Plugin publisher signature", "امضای دیجیتال ناشر"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void TrustPluginPublisher_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PluginsGrid.SelectedItem is not PluginCatalogItem plugin) throw new InvalidOperationException(Ui("Select a plugin first.", "ابتدا یک افزونه را از جدول انتخاب کنید."));
            var info = await _plugins.GetSignatureInfoAsync(plugin.Id);
            if (MovieManager.Localization.LocalizedMessageBox.Show(this,
                Ui($"Trust publisher {info.Publisher}?\n\nFingerprint:\n{info.Fingerprint}\n\nOnly trust this key if you verified the fingerprint through an independent trusted channel. This does not enable the plugin.",
                   $"به ناشر {info.Publisher} اعتماد شود؟\n\nاثر انگشت:\n{info.Fingerprint}\n\nفقط در صورت تأیید اثر انگشت از مسیری مستقل و معتبر، اعتماد کنید. این کار افزونه را فعال نمی‌کند."),
                Ui("Trust plugin publisher", "اعتماد به ناشر افزونه"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            await _plugins.TrustPublisherAsync(plugin.Id);
            StatusText.Text = Ui("Publisher key trusted. Plugin remains disabled until separately approved.", "به کلید ناشر اعتماد شد. افزونه تا تأیید جداگانه غیرفعال می‌ماند.");
            PluginsGrid.ItemsSource = await _plugins.DiscoverAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void RevokePluginPublisher_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PluginsGrid.SelectedItem is not PluginCatalogItem plugin) throw new InvalidOperationException(Ui("Select a plugin first.", "ابتدا یک افزونه را از جدول انتخاب کنید."));
            var info = await _plugins.GetSignatureInfoAsync(plugin.Id);
            if (MovieManager.Localization.LocalizedMessageBox.Show(this,
                Ui($"Revoke publisher {info.Publisher} ({info.Fingerprint})? All plugins signed by this key will be disabled and untrusted.",
                   $"اعتماد به ناشر {info.Publisher} ({info.Fingerprint}) لغو شود؟ همه افزونه‌های دارای امضای این کلید غیرفعال و نامعتبر خواهند شد."),
                Ui("Revoke publisher", "لغو اعتماد به ناشر"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            await _plugins.RevokePublisherAsync(info.Fingerprint);
            PluginsGrid.ItemsSource = await _plugins.DiscoverAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void TrustPlugin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PluginsGrid.SelectedItem is not PluginCatalogItem plugin) throw new InvalidOperationException(Ui("Select a plugin first.", "ابتدا یک افزونه را از جدول انتخاب کنید."));
            var manifest = await _plugins.GetManifestAsync(plugin.Id);
            var permissions = string.Join("\n", manifest.Permissions ?? []);
            if (MovieManager.Localization.LocalizedMessageBox.Show(this,
                Ui($"Trust this plugin manifest and current binary hash?\n\n{plugin.Name}\n{plugin.Sha256}\n\nRequested permissions:\n{(string.IsNullOrWhiteSpace(permissions) ? "None declared" : permissions)}\n\nThe plugin will remain disabled; code execution is not enabled in this release.",
                   $"به مانیفست افزونه و هش فعلی فایل‌ها اعتماد شود؟\n\n{plugin.Name}\n{plugin.Sha256}\n\nدسترسی‌های درخواستی:\n{(string.IsNullOrWhiteSpace(permissions) ? "هیچ دسترسی اعلام نشده" : permissions)}\n\nافزونه غیرفعال می‌ماند و اجرای کد در این نسخه فعال نیست."),
                Ui("Trust plugin", "اعتماد به افزونه"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            await _plugins.SetTrustAsync(plugin.Id, true); await DiscoverPlugins_ClickAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void RevokePluginTrust_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PluginsGrid.SelectedItem is not PluginCatalogItem plugin) throw new InvalidOperationException(Ui("Select a plugin first.", "ابتدا یک افزونه را از جدول انتخاب کنید."));
            await _plugins.SetTrustAsync(plugin.Id, false); await DiscoverPlugins_ClickAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task DiscoverPlugins_ClickAsync() => PluginsGrid.ItemsSource = await _plugins.DiscoverAsync();

    private async void CreateApiToken_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var token = await _api.CreateReadOnlyTokenAsync("MovieManager desktop client", ProfileId);
            MovieManager.Localization.LocalizedMessageBox.Show(this,
                Ui("Copy this token now. It is shown only once and only its SHA-256 hash is stored:\n\n", "این توکن را همین حالا کپی و در محل امن نگهداری کنید؛ فقط همین یک‌بار نمایش داده می‌شود و در دیتابیس تنها هش SHA-256 آن ذخیره شده است:\n\n") + token,
                Ui("Read-only API token", "توکن API فقط‌خواندنی"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void StartApi_Click(object sender, RoutedEventArgs e)
    {
        try { await _api.StartAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Read-only local API listening at http://127.0.0.1:18765/. It is not exposed to the LAN or internet."); await RefreshCommandCenterAsync(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void StopApi_Click(object sender, RoutedEventArgs e)
    {
        try { await _api.StopAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Local API stopped."); await RefreshCommandCenterAsync(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ShowError(Exception ex) { StatusText.Text = ex.Message; MovieManager.Localization.LocalizedMessageBox.Show(this, ex.Message, "MovieManager", MessageBoxButton.OK, MessageBoxImage.Warning); }
}
