using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using MovieManager.Infrastructure.Data;
using MovieManager.Infrastructure.Media;
using MovieManager.Infrastructure.Repositories;
using MovieManager.Modules.People.Views;
using MovieManager.Modules.Settings.Services;
using MovieManager.Modules.Movies.Services;

namespace MovieManager.Modules.Movies.Views;

/// <summary>
/// A staged editor for movie-specific links. Shared Person/Company/Keyword records are
/// never modified when changing the role or membership of a single movie.
/// </summary>
public sealed class MovieRelationsEditorWindow : Window
{
    private readonly int _movieId;
    private readonly ObservableCollection<MovieCreditEditRow> _credits = [];
    private readonly ObservableCollection<MovieCompanyEditRow> _companies = [];
    private readonly ObservableCollection<MovieKeywordEditRow> _keywords = [];
    private readonly DataGrid _creditsGrid;
    private readonly DataGrid _companiesGrid;
    private readonly DataGrid _keywordsGrid;
    private readonly TextBlock _logoStatus = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gainsboro, Margin = new Thickness(0, 8, 0, 0) };
    private Button? _reloadLogoButton;
    public MovieRelationsEditDraft? Result { get; private set; }

    public MovieRelationsEditorWindow(int movieId)
    {
        _movieId = movieId;
        Title = "ویرایش بازیگران، عوامل، شرکت‌ها و کلیدواژه‌ها";
        Width = 1220;
        Height = 790;
        MinWidth = 940;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = FlowDirection.RightToLeft;
        Background = new SolidColorBrush(Color.FromRgb(25, 23, 31));
        Foreground = Brushes.White;

        var root = new DockPanel { Margin = new Thickness(14) };
        var help = new TextBlock
        {
            Text = "تغییر نقش‌ها و عضویت‌ها پس از ذخیره نهایی فقط برای همین فیلم اعمال می‌شود. اطلاعات خود شخص/شرکت/کلیدواژه مشترک هستند و از طریق دکمه ویرایش همان لحظه برای همه فیلم‌ها ذخیره می‌شوند.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
            Foreground = Brushes.LightGray
        };
        DockPanel.SetDock(help, Dock.Top);
        root.Children.Add(help);

        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var save = Button("تأیید تغییرات", async (_, _) => await FinishAsync());
        var cancel = Button("انصراف", (_, _) => DialogResult = false);
        save.MinWidth = 135;
        cancel.MinWidth = 90;
        cancel.IsCancel = true;
        bottom.Children.Add(save);
        bottom.Children.Add(cancel);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        var tabs = new TabControl();

        _creditsGrid = CreateGrid(_credits, rowHeight: 82);
        _creditsGrid.Columns.Add(CreateCreditCardColumn());
        _creditsGrid.Columns.Add(TextColumn("نوع", nameof(MovieCreditEditRow.CreditType), false, 108));
        _creditsGrid.Columns.Add(TextColumn("نقش فارسی", nameof(MovieCreditEditRow.CharacterNamePersian), false, 145));
        _creditsGrid.Columns.Add(TextColumn("نقش انگلیسی", nameof(MovieCreditEditRow.CharacterName), false, 145));
        _creditsGrid.Columns.Add(TextColumn("شغل", nameof(MovieCreditEditRow.Job), false, 120));
        _creditsGrid.Columns.Add(TextColumn("دپارتمان", nameof(MovieCreditEditRow.Department), false, 110));
        _creditsGrid.Columns.Add(TextColumn("ترتیب", nameof(MovieCreditEditRow.SortOrder), false, 70));
        _creditsGrid.Columns.Add(new DataGridCheckBoxColumn
        {
            Header = "نقش اصلی",
            Binding = new Binding(nameof(MovieCreditEditRow.IsTopStar)) { Mode = BindingMode.TwoWay },
            Width = 86
        });
        tabs.Items.Add(CreateTab("افراد", _creditsGrid,
            Button("افزودن شخص موجود", async (_, _) => await AddPersonAsync()),
            Button("افزودن شخص جدید", async (_, _) => await AddNewPersonAsync()),
            Button("ویرایش مشخصات شخص", async (_, _) => await EditPersonAsync()),
            Button("ثبت / اصلاح نام فارسی", async (_, _) => await EditPersianPersonNameAsync()),
            Button("حذف از این فیلم", (_, _) => RemoveSelected(_creditsGrid, _credits))));

        _companiesGrid = CreateGrid(_companies, rowHeight: 78);
        _companiesGrid.Columns.Add(CreateCompanyCardColumn());
        _companiesGrid.Columns.Add(TextColumn("IMDb ID", nameof(MovieCompanyEditRow.ImdbId), true, 150));
        _companiesGrid.Columns.Add(TextColumn("TMDB ID", nameof(MovieCompanyEditRow.TmdbId), true, 120));
        _companiesGrid.Columns.Add(TextColumn("کشور", nameof(MovieCompanyEditRow.CountryCode), true, 90));
        _companiesGrid.Columns.Add(TextColumn("ترتیب", nameof(MovieCompanyEditRow.SortOrder), false, 80));
        _reloadLogoButton = Button("دریافت و بازخوانی لوگوها از TMDB", async (_, _) => await RefreshCompanyLogosAsync(fetchMissing: true));
        var companyTab = CreateTab("شرکت‌ها", _companiesGrid,
            Button("افزودن شرکت موجود", async (_, _) => await AddCompanyAsync()),
            Button("شرکت جدید", async (_, _) => await AddNewCompanyAsync()),
            Button("ویرایش مشخصات شرکت", async (_, _) => await EditCompanyAsync()),
            Button("حذف از این فیلم", (_, _) => RemoveSelected(_companiesGrid, _companies)),
            _reloadLogoButton);
        // A status bar under the action buttons reports unavailable source logos separately.
        if (companyTab.Content is DockPanel companyPanel)
        {
            var status = _logoStatus;
            DockPanel.SetDock(status, Dock.Top);
            companyPanel.Children.Insert(1, status);
        }
        tabs.Items.Add(companyTab);

        _keywordsGrid = CreateGrid(_keywords, rowHeight: 40);
        _keywordsGrid.Columns.Add(TextColumn("کلیدواژه", nameof(MovieKeywordEditRow.Name), true, 390));
        _keywordsGrid.Columns.Add(TextColumn("IMDb ID", nameof(MovieKeywordEditRow.ImdbId), true, 165));
        _keywordsGrid.Columns.Add(TextColumn("TMDB ID", nameof(MovieKeywordEditRow.TmdbId), true, 125));
        _keywordsGrid.Columns.Add(TextColumn("منبع", nameof(MovieKeywordEditRow.SourceDisplay), true, 130));
        tabs.Items.Add(CreateTab("کلیدواژه‌ها", _keywordsGrid,
            Button("افزودن موجود", async (_, _) => await AddKeywordAsync()),
            Button("کلیدواژه جدید", async (_, _) => await AddNewKeywordAsync()),
            Button("ویرایش مشخصات کلیدواژه", async (_, _) => await EditKeywordAsync()),
            Button("حذف از این فیلم", (_, _) => RemoveSelected(_keywordsGrid, _keywords))));

        root.Children.Add(tabs);
        Content = root;
        Loaded += async (_, _) => await LoadAsync();
    }

    private static Button Button(string text, RoutedEventHandler handler)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 8, 0),
            MinWidth = 108
        };
        button.Click += handler;
        return button;
    }

    private static DataGrid CreateGrid(System.Collections.IEnumerable items, double rowHeight) => new()
    {
        ItemsSource = items,
        AutoGenerateColumns = false,
        CanUserAddRows = false,
        CanUserDeleteRows = false,
        SelectionMode = DataGridSelectionMode.Single,
        SelectionUnit = DataGridSelectionUnit.FullRow,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        Margin = new Thickness(0, 10, 0, 0),
        RowHeight = rowHeight,
        RowHeaderWidth = 0,
        GridLinesVisibility = DataGridGridLinesVisibility.None,
        BorderThickness = new Thickness(1),
        BorderBrush = new SolidColorBrush(Color.FromRgb(70, 62, 86)),
        Background = new SolidColorBrush(Color.FromRgb(32, 29, 40)),
        AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(38, 34, 47))
    };

    private static DataGridTextColumn TextColumn(string title, string name, bool readOnly, double width) => new()
    {
        Header = title,
        IsReadOnly = readOnly,
        Width = width,
        Binding = new Binding(name)
        {
            Mode = readOnly ? BindingMode.OneWay : BindingMode.TwoWay,
            UpdateSourceTrigger = UpdateSourceTrigger.LostFocus
        }
    };

    private static DataGridTemplateColumn CreateCreditCardColumn()
    {
        var root = new FrameworkElementFactory(typeof(Border));
        root.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        root.SetValue(Border.PaddingProperty, new Thickness(8, 6, 8, 6));
        root.SetValue(Border.MarginProperty, new Thickness(2));
        root.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(45, 40, 56)));
        root.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(84, 75, 104)));
        root.SetValue(Border.BorderThicknessProperty, new Thickness(1));

        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        root.AppendChild(row);

        var imageHost = new FrameworkElementFactory(typeof(Border));
        imageHost.SetValue(Border.WidthProperty, 50d);
        imageHost.SetValue(Border.HeightProperty, 66d);
        imageHost.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        imageHost.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(24, 23, 30)));
        imageHost.SetValue(Border.MarginProperty, new Thickness(0, 0, 10, 0));
        imageHost.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        imageHost.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(97, 85, 124)));
        row.AppendChild(imageHost);

        var imageGrid = new FrameworkElementFactory(typeof(Grid));
        imageHost.AppendChild(imageGrid);

        var imageFallback = new FrameworkElementFactory(typeof(TextBlock));
        imageFallback.SetValue(TextBlock.TextProperty, "👤");
        imageFallback.SetValue(TextBlock.FontSizeProperty, 22d);
        imageFallback.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        imageFallback.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        imageFallback.SetValue(TextBlock.ForegroundProperty, Brushes.Gainsboro);
        imageGrid.AppendChild(imageFallback);

        var image = new FrameworkElementFactory(typeof(Image));
        image.SetBinding(Image.SourceProperty, new Binding(nameof(MovieCreditEditRow.ProfilePath)));
        image.SetValue(Image.StretchProperty, Stretch.UniformToFill);
        imageGrid.AppendChild(image);

        var content = new FrameworkElementFactory(typeof(StackPanel));
        content.SetValue(FrameworkElement.WidthProperty, 255d);
        row.AppendChild(content);

        var top = new FrameworkElementFactory(typeof(StackPanel));
        top.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        content.AppendChild(top);

        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(MovieCreditEditRow.Name)));
        name.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        name.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        name.SetValue(TextBlock.ForegroundProperty, Brushes.White);
        top.AppendChild(name);

        var badge = new FrameworkElementFactory(typeof(Border));
        badge.SetValue(Border.MarginProperty, new Thickness(8, 0, 0, 0));
        badge.SetValue(Border.PaddingProperty, new Thickness(6, 1, 6, 1));
        badge.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        badge.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(193, 140, 52)));
        top.AppendChild(badge);

        var badgeText = new FrameworkElementFactory(typeof(TextBlock));
        badgeText.SetBinding(TextBlock.TextProperty, new Binding(nameof(MovieCreditEditRow.TopStarLabel)));
        badgeText.SetValue(TextBlock.FontSizeProperty, 10d);
        badgeText.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
        badgeText.SetValue(TextBlock.ForegroundProperty, Brushes.White);
        badge.AppendChild(badgeText);

        var type = new FrameworkElementFactory(typeof(TextBlock));
        type.SetBinding(TextBlock.TextProperty, new Binding(nameof(MovieCreditEditRow.CreditTypeDisplay)));
        type.SetValue(TextBlock.FontSizeProperty, 11d);
        type.SetValue(TextBlock.MarginProperty, new Thickness(0, 4, 0, 0));
        type.SetValue(TextBlock.ForegroundProperty, Brushes.Plum);
        content.AppendChild(type);

        var role = new FrameworkElementFactory(typeof(TextBlock));
        role.SetBinding(TextBlock.TextProperty, new Binding(nameof(MovieCreditEditRow.DisplayRole)));
        role.SetValue(TextBlock.FontSizeProperty, 11d);
        role.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        role.SetValue(TextBlock.MarginProperty, new Thickness(0, 4, 0, 0));
        role.SetValue(TextBlock.ForegroundProperty, Brushes.WhiteSmoke);
        content.AppendChild(role);

        var summary = new FrameworkElementFactory(typeof(TextBlock));
        summary.SetBinding(TextBlock.TextProperty, new Binding(nameof(MovieCreditEditRow.DisplayJobDepartment)));
        summary.SetValue(TextBlock.FontSizeProperty, 10d);
        summary.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        summary.SetValue(TextBlock.MarginProperty, new Thickness(0, 4, 0, 0));
        summary.SetValue(TextBlock.ForegroundProperty, Brushes.LightGray);
        content.AppendChild(summary);

        var template = new DataTemplate { VisualTree = root };
        return new DataGridTemplateColumn
        {
            Header = "فرد / نقش",
            Width = 330,
            SortMemberPath = nameof(MovieCreditEditRow.Name),
            CellTemplate = template,
            IsReadOnly = true
        };
    }

    private static DataGridTemplateColumn CreateCompanyCardColumn()
    {
        var root = new FrameworkElementFactory(typeof(Border));
        root.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        root.SetValue(Border.PaddingProperty, new Thickness(8, 6, 8, 6));
        root.SetValue(Border.MarginProperty, new Thickness(2));
        root.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(45, 40, 56)));
        root.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(84, 75, 104)));
        root.SetValue(Border.BorderThicknessProperty, new Thickness(1));

        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        root.AppendChild(row);

        var logoHost = new FrameworkElementFactory(typeof(Border));
        logoHost.SetValue(Border.WidthProperty, 56d);
        logoHost.SetValue(Border.HeightProperty, 56d);
        logoHost.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        logoHost.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(210, 212, 218)));
        logoHost.SetValue(Border.MarginProperty, new Thickness(0, 0, 10, 0));
        logoHost.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        logoHost.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(97, 85, 124)));
        row.AppendChild(logoHost);

        var logoGrid = new FrameworkElementFactory(typeof(Grid));
        logoHost.AppendChild(logoGrid);

        var logoFallback = new FrameworkElementFactory(typeof(TextBlock));
        logoFallback.SetValue(TextBlock.TextProperty, "🏢");
        logoFallback.SetValue(TextBlock.FontSizeProperty, 22d);
        logoFallback.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        logoFallback.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        logoFallback.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(70, 65, 88)));
        logoFallback.SetBinding(TextBlock.VisibilityProperty, new Binding(nameof(MovieCompanyEditRow.LogoFallbackVisibility)));
        logoGrid.AppendChild(logoFallback);

        var logo = new FrameworkElementFactory(typeof(Image));
        logo.SetBinding(Image.SourceProperty, new Binding(nameof(MovieCompanyEditRow.LogoPreviewPath)));
        logo.SetValue(Image.StretchProperty, Stretch.Uniform);
        logoGrid.AppendChild(logo);

        var info = new FrameworkElementFactory(typeof(StackPanel));
        info.SetValue(FrameworkElement.WidthProperty, 260d);
        row.AppendChild(info);

        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(MovieCompanyEditRow.Name)));
        name.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        name.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        name.SetValue(TextBlock.ForegroundProperty, Brushes.White);
        info.AppendChild(name);

        var meta = new FrameworkElementFactory(typeof(TextBlock));
        meta.SetBinding(TextBlock.TextProperty, new Binding(nameof(MovieCompanyEditRow.CompanyMeta)));
        meta.SetValue(TextBlock.FontSizeProperty, 11d);
        meta.SetValue(TextBlock.MarginProperty, new Thickness(0, 5, 0, 0));
        meta.SetValue(TextBlock.ForegroundProperty, Brushes.LightGray);
        meta.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        info.AppendChild(meta);

        var template = new DataTemplate { VisualTree = root };
        return new DataGridTemplateColumn
        {
            Header = "شرکت / لوگو",
            Width = 340,
            SortMemberPath = nameof(MovieCompanyEditRow.Name),
            CellTemplate = template,
            IsReadOnly = true
        };
    }

    private static TabItem CreateTab(string title, DataGrid grid, params Button[] buttons)
    {
        var panel = new DockPanel { Margin = new Thickness(8) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var button in buttons) actions.Children.Add(button);
        DockPanel.SetDock(actions, Dock.Top);
        panel.Children.Add(actions);
        panel.Children.Add(grid);
        return new TabItem { Header = title, Content = panel };
    }

    private static void RemoveSelected<T>(DataGrid grid, ObservableCollection<T> items)
    {
        grid.CommitEdit(DataGridEditingUnit.Row, true);
        if (grid.SelectedItem is T row) items.Remove(row);
    }

    private async Task LoadAsync()
    {
        try
        {
            await using var db = DatabaseBootstrapper.CreateContext();
            var credits = await db.MovieCredits.AsNoTracking()
                .Where(x => x.MovieId == _movieId)
                .Select(x => new
                {
                    x.Id,
                    x.PersonId,
                    NameEnglish = x.Person!.Name,
                    NameLocalized = x.Person.NameLocalized,
                    x.Person!.ProfilePath,
                    x.CreditType,
                    x.CharacterName,
                    x.CharacterNamePersian,
                    x.Job,
                    x.Department,
                    x.SortOrder,
                    x.IsTopStar
                })
                .OrderBy(x => x.SortOrder)
                .ToListAsync();
            foreach (var c in credits)
            {
                _credits.Add(new MovieCreditEditRow
                {
                    CreditId = c.Id,
                    PersonId = c.PersonId,
                    Name = MovieMetadataLabels.IsPersian ? c.NameLocalized ?? c.NameEnglish : c.NameEnglish,
                    ProfilePath = c.ProfilePath,
                    CreditType = c.CreditType,
                    CharacterName = c.CharacterName,
                    CharacterNamePersian = c.CharacterNamePersian,
                    Job = c.Job,
                    Department = c.Department,
                    SortOrder = c.SortOrder,
                    IsTopStar = c.IsTopStar
                });
            }

            var companies = await db.MovieProductionCompanies.AsNoTracking()
                .Where(x => x.MovieId == _movieId)
                .Select(x => new
                {
                    x.ProductionCompanyId,
                    Name = x.ProductionCompany!.NamePersian ?? x.ProductionCompany.NameEnglish,
                    x.ProductionCompany.ImdbId,
                    x.ProductionCompany.TmdbId,
                    x.ProductionCompany.LogoPath,
                    x.ProductionCompany.CountryCode,
                    x.SortOrder
                })
                .OrderBy(x => x.SortOrder)
                .ToListAsync();
            foreach (var c in companies)
            {
                _companies.Add(new MovieCompanyEditRow
                {
                    CompanyId = c.ProductionCompanyId,
                    Name = c.Name,
                    ImdbId = c.ImdbId,
                    TmdbId = c.TmdbId?.ToString(CultureInfo.InvariantCulture) ?? "",
                    LogoPath = c.LogoPath,
                    CountryCode = c.CountryCode,
                    SortOrder = c.SortOrder
                });
            }

            var keywords = await db.MovieKeywordLinks.AsNoTracking()
                .Where(x => x.MovieId == _movieId)
                .Select(x => new
                {
                    x.MetadataKeywordId,
                    Name = x.Keyword!.NamePersian ?? x.Keyword.NameEnglish,
                    x.Keyword.TmdbId
                })
                .OrderBy(x => x.Name)
                .ToListAsync();
            // IMDb keyword IDs are stored separately in KeywordExternalIdentities, not MetadataKeyword.
            // Do not manufacture a 'kw...' ID from the display name when the provider has not supplied one.
            var keywordIds = keywords.Select(x => x.MetadataKeywordId).ToList();
            var keywordIdentities = await db.KeywordExternalIdentities.AsNoTracking()
                .Where(x => keywordIds.Contains(x.MetadataKeywordId) &&
                            (x.Provider == "IMDb" || x.Provider == "TMDB"))
                .Select(x => new { x.MetadataKeywordId, x.Provider, x.ExternalId })
                .ToListAsync();
            var identityLookup = keywordIdentities
                .GroupBy(x => new { x.MetadataKeywordId, x.Provider })
                .ToDictionary(x => (x.Key.MetadataKeywordId, x.Key.Provider),
                    x => x.Select(i => i.ExternalId).FirstOrDefault() ?? "");
            foreach (var k in keywords)
            {
                identityLookup.TryGetValue((k.MetadataKeywordId, "IMDb"), out var imdbKeywordId);
                identityLookup.TryGetValue((k.MetadataKeywordId, "TMDB"), out var tmdbKeywordId);
                _keywords.Add(new MovieKeywordEditRow
                {
                    KeywordId = k.MetadataKeywordId,
                    Name = k.Name,
                    ImdbId = imdbKeywordId ?? "",
                    TmdbId = k.TmdbId?.ToString(CultureInfo.InvariantCulture) ?? tmdbKeywordId ?? ""
                });
            }
            // Stored TMDB paths are often relative (/xxx.png); the WPF Image control cannot resolve them.
            // Download these once to a local cache so the row shows the real logo reliably.
            await RefreshCompanyLogosAsync(fetchMissing: false);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "بارگذاری عوامل و شرکت‌ها ناموفق بود: " + ex.Message,
                "فراداده", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    private async Task AddPersonAsync()
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var selected = await SelectExistingAsync("انتخاب فرد", async search =>
        {
            var people = await db.People.AsNoTracking()
                .Where(x => x.Name.Contains(search) || (x.NameLocalized ?? "").Contains(search))
                .OrderBy(x => x.Name)
                .Take(150)
                .Select(x => new { x.Id, x.Name, x.NameLocalized, x.ImdbId, x.TmdbId })
                .ToListAsync();
            return people.Select(x => new SelectionItem(
                x.Id,
                x.NameLocalized ?? x.Name,
                x.ImdbId ?? (x.TmdbId.HasValue ? "TMDB:" + x.TmdbId.Value.ToString(CultureInfo.InvariantCulture) : "")))
                .ToList();
        });
        if (selected is null) return;
        _credits.Add(new MovieCreditEditRow
        {
            PersonId = selected.Id,
            Name = selected.Name,
            CreditType = "Cast",
            SortOrder = _credits.Count
        });
    }

    private async Task EditPersianPersonNameAsync()
    {
        if (_creditsGrid.SelectedItem is not MovieCreditEditRow selected || selected.PersonId <= 0)
        {
            MessageBox.Show(this, "برای ثبت نام فارسی ابتدا یک بازیگر یا عامل را انتخاب کنید.", "نام فارسی");
            return;
        }
        try
        {
            var repo = new PeopleRepository();
            var person = await repo.GetAsync(selected.PersonId);
            if (person is null) throw new InvalidOperationException("شخص انتخاب‌شده پیدا نشد.");
            var dialog = new Window
            {
                Title = "ثبت نام فارسی بازیگر / عامل", Owner = this, Width = 510, Height = 245,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
                FlowDirection = FlowDirection.RightToLeft,
                Background = new SolidColorBrush(Color.FromRgb(30, 26, 38)), Foreground = Brushes.White
            };
            var panel = new StackPanel { Margin = new Thickness(18) };
            panel.Children.Add(new TextBlock { Text = $"نام انگلیسی: {person.Name}", Margin = new Thickness(0, 0, 0, 10) });
            panel.Children.Add(new TextBlock { Text = "نام فارسی (برای همه فیلم‌های این شخص ذخیره می‌شود)", Margin = new Thickness(0, 0, 0, 5) });
            var entry = new TextBox { Text = person.NameLocalized ?? "", FontSize = 15, Height = 36, Padding = new Thickness(8, 5, 8, 5),
                Background = new SolidColorBrush(Color.FromRgb(50, 43, 58)), Foreground = Brushes.White, CaretBrush = Brushes.White };
            panel.Children.Add(entry);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 18, 0, 0) };
            var save = Button("ذخیره نام فارسی", (_, _) => dialog.DialogResult = true);
            var cancel = Button("انصراف", (_, _) => dialog.DialogResult = false);
            cancel.IsCancel = true;
            buttons.Children.Add(save); buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            dialog.Content = panel;
            dialog.Loaded += (_, _) => { entry.Focus(); entry.SelectAll(); };
            if (dialog.ShowDialog() != true) return;
            person.NameLocalized = string.IsNullOrWhiteSpace(entry.Text) ? null : entry.Text.Trim();
            await repo.SaveAsync(person);
            foreach (var row in _credits.Where(x => x.PersonId == selected.PersonId))
                row.Name = MovieMetadataLabels.IsPersian ? person.NameLocalized ?? person.Name : person.Name;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "ثبت نام فارسی", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task EditPersonAsync()
    {
        if (_creditsGrid.SelectedItem is not MovieCreditEditRow selected || selected.PersonId <= 0)
        {
            MessageBox.Show(this,
                "برای ویرایش اطلاعات شخص، یک فرد موجود را انتخاب کنید. مشخصات شخص جدید پس از ذخیره ارتباط فیلم قابل ویرایش است.",
                "مشخصات شخص");
            return;
        }

        var confirmation = MessageBox.Show(this,
            "نام، بیوگرافی، تصویر و شناسه‌های این شخص بین همه فیلم‌ها مشترک‌اند. تغییر آن‌ها در تمام فیلم‌ها دیده خواهد شد. ادامه می‌دهید؟",
            "ویرایش مشخصات مشترک", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes) return;

        try
        {
            var repo = new PeopleRepository();
            var person = await repo.GetAsync(selected.PersonId);
            if (person is null) throw new InvalidOperationException("شخص انتخاب‌شده پیدا نشد.");
            var dialog = new PersonEditorWindow(person) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.Person is null) return;
            await repo.SaveAsync(dialog.Person);
            var display = string.IsNullOrWhiteSpace(dialog.Person.NameLocalized)
                ? dialog.Person.Name
                : dialog.Person.NameLocalized;
            foreach (var row in _credits.Where(x => x.PersonId == selected.PersonId))
            {
                row.Name = display;
                row.ProfilePath = dialog.Person.ProfilePath;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "ویرایش شخص", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task AddCompanyAsync()
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var selected = await SelectExistingAsync("انتخاب شرکت", async search =>
            await db.ProductionCompanies.AsNoTracking()
                .Where(x => x.NameEnglish.Contains(search) || (x.NamePersian ?? "").Contains(search))
                .OrderBy(x => x.NameEnglish)
                .Take(150)
                .Select(x => new SelectionItem(x.Id, x.NamePersian ?? x.NameEnglish, x.ImdbId ?? ""))
                .ToListAsync());
        if (selected is null || _companies.Any(x => x.CompanyId == selected.Id)) return;
        _companies.Add(new MovieCompanyEditRow
        {
            CompanyId = selected.Id,
            Name = selected.Name,
            ImdbId = selected.Extra,
            SortOrder = _companies.Count
        });
    }

    private async Task AddKeywordAsync()
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var selected = await SelectExistingAsync("انتخاب کلیدواژه", async search =>
            await db.MetadataKeywords.AsNoTracking()
                .Where(x => x.NameEnglish.Contains(search) || (x.NamePersian ?? "").Contains(search))
                .OrderBy(x => x.NameEnglish)
                .Take(150)
                .Select(x => new SelectionItem(x.Id, x.NamePersian ?? x.NameEnglish, x.TmdbId.HasValue ? x.TmdbId.ToString()! : ""))
                .ToListAsync());
        if (selected is null || _keywords.Any(x => x.KeywordId == selected.Id)) return;
        var identities = await db.KeywordExternalIdentities.AsNoTracking()
            .Where(x => x.MetadataKeywordId == selected.Id &&
                        (x.Provider == "IMDb" || x.Provider == "TMDB"))
            .Select(x => new { x.Provider, x.ExternalId }).ToListAsync();
        _keywords.Add(new MovieKeywordEditRow
        {
            KeywordId = selected.Id,
            Name = selected.Name,
            ImdbId = identities.FirstOrDefault(x => x.Provider == "IMDb")?.ExternalId ?? "",
            TmdbId = !string.IsNullOrWhiteSpace(selected.Extra) ? selected.Extra :
                identities.FirstOrDefault(x => x.Provider == "TMDB")?.ExternalId ?? ""
        });
    }

    private async Task EditCompanyAsync()
    {
        if (_companiesGrid.SelectedItem is not MovieCompanyEditRow row || row.CompanyId <= 0)
        {
            MessageBox.Show(this, "یک شرکت موجود را انتخاب کنید. شرکت جدید پس از ذخیره قابل ویرایش است.", "شرکت");
            return;
        }
        if (MessageBox.Show(this, "این مشخصات بین تمام فیلم‌های دارای این شرکت مشترک است. ادامه می‌دهید؟",
            "ویرایش شرکت مشترک", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            await using var db = DatabaseBootstrapper.CreateContext();
            var company = await db.ProductionCompanies.FirstOrDefaultAsync(x => x.Id == row.CompanyId);
            if (company is null) throw new InvalidOperationException("شرکت پیدا نشد.");
            var data = CompanyFields(company);
            var values = EditDetailsDialog("ویرایش مشخصات شرکت", data);
            if (values is null) return;
            var en = values["نام انگلیسی"].Trim();
            if (en.Length == 0) throw new InvalidOperationException("نام انگلیسی شرکت الزامی است.");
            var imdb = string.IsNullOrWhiteSpace(values["IMDb ID"]) ? null : values["IMDb ID"].Trim().ToLowerInvariant();
            if (imdb is not null && !Regex.IsMatch(imdb, @"^co\d+$"))
                throw new InvalidOperationException("شناسه IMDb شرکت باید مانند co0000001 باشد.");
            int? tmdb = null;
            if (!string.IsNullOrWhiteSpace(values["TMDB ID"]))
            {
                if (!int.TryParse(values["TMDB ID"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
                    throw new InvalidOperationException("شناسه TMDB شرکت معتبر نیست.");
                tmdb = parsed;
            }
            if ((tmdb.HasValue && await db.ProductionCompanies.AnyAsync(x => x.Id != company.Id && x.TmdbId == tmdb)) ||
                (imdb is not null && await db.ProductionCompanies.AnyAsync(x => x.Id != company.Id && x.ImdbId == imdb)))
                throw new InvalidOperationException("این شناسه شرکت قبلاً به شرکت دیگری تخصیص داده شده است.");
            company.NameEnglish = en;
            company.NamePersian = NullIfBlank(values["نام فارسی"]);
            company.ImdbId = imdb;
            company.TmdbId = tmdb;
            company.CountryCode = NullIfBlank(values["کشور (ISO)"]);
            company.Homepage = NullIfBlank(values["وب‌سایت"]);
            company.LogoPath = NullIfBlank(values["آدرس لوگو"]);
            company.UpdatedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
            await TryStoreCompanyLogoAsync(db, company);
            row.Name = company.NamePersian ?? company.NameEnglish;
            row.ImdbId = company.ImdbId;
            row.TmdbId = company.TmdbId?.ToString(CultureInfo.InvariantCulture);
            row.LogoPath = company.LogoPath;
            row.CountryCode = company.CountryCode;
            await RefreshCompanyLogosAsync(fetchMissing: false);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "ویرایش شرکت", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Materialize each logo on disk. Missing logos can be recovered from TMDB
    /// without re-importing the whole movie, and the local path is saved to SQLite.
    /// </summary>
    private async Task RefreshCompanyLogosAsync(bool fetchMissing)
    {
        if (_reloadLogoButton is not null) _reloadLogoButton.IsEnabled = false;
        var ready = 0;
        var missing = 0;
        var failed = 0;
        var repaired = 0;
        string? apiKey = null;
        try
        {
            if (fetchMissing)
            {
                var settings = await new SettingsService().LoadAsync();
                apiKey = settings.TmdbApiKey?.Trim();
                if (string.IsNullOrWhiteSpace(apiKey))
                    apiKey = Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY")?.Trim();
            }

            _logoStatus.Text = "در حال دریافت و بررسی فایل واقعی لوگوها…";
            foreach (var company in _companies)
            {
                company.LogoPreviewPath = null;
                var source = company.LogoPath;
                try
                {
                    if (!string.IsNullOrWhiteSpace(source) && File.Exists(source))
                    {
                        company.LogoPreviewPath = Path.GetFullPath(source);
                        ready++;
                    }
                    else
                    {
                        // First try the source path recorded during the original metadata import.
                        // If that local file has disappeared, use the TMDB company ID to recover it.
                        string? local = null;
                        if (!string.IsNullOrWhiteSpace(source) && company.CompanyId > 0)
                        {
                            try
                            {
                                local = await CompanyLogoStorageService.SaveAsync(company.CompanyId, source);
                            }
                            catch (Exception ex) when (fetchMissing &&
                                                       (ex is HttpRequestException or IOException or TaskCanceledException))
                            {
                                // Source image may have moved. On an explicit refresh, fall back to
                                // the current company logo_path from TMDB instead of abandoning the row.
                                System.Diagnostics.Trace.TraceWarning($"Stale company logo for {company.CompanyId}: {ex.Message}");
                            }
                        }
                        if (string.IsNullOrWhiteSpace(local) && fetchMissing &&
                            int.TryParse(company.TmdbId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tmdbId) &&
                            tmdbId > 0 && !string.IsNullOrWhiteSpace(apiKey))
                        {
                            var remotePath = await CompanyLogoStorageService.GetTmdbLogoPathAsync(tmdbId, apiKey);
                            if (!string.IsNullOrWhiteSpace(remotePath) && company.CompanyId > 0)
                                local = await CompanyLogoStorageService.SaveAsync(company.CompanyId, remotePath);
                        }
                        if (!string.IsNullOrWhiteSpace(local) && File.Exists(local))
                        {
                            company.LogoPreviewPath = local;
                            company.LogoPath = local;
                            if (company.CompanyId > 0)
                            {
                                await using var db = DatabaseBootstrapper.CreateContext();
                                var entity = await db.ProductionCompanies.FirstOrDefaultAsync(x => x.Id == company.CompanyId);
                                if (entity is not null && !string.Equals(entity.LogoPath, local, StringComparison.OrdinalIgnoreCase))
                                {
                                    entity.LogoPath = local;
                                    entity.UpdatedUtc = DateTime.UtcNow;
                                    await db.SaveChangesAsync();
                                }
                            }
                            ready++;
                            repaired++;
                        }
                        else
                            missing++;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or
                                           UnauthorizedAccessException or TaskCanceledException)
                {
                    System.Diagnostics.Trace.TraceWarning($"Company {company.CompanyId}: {ex.Message}");
                    failed++;
                }
            }
            _logoStatus.Text = $"لوگوهای موجود روی هارد: {ready} | تازه ذخیره‌شده: {repaired} | بدون لوگو: {missing} | خطا: {failed}" +
                (fetchMissing && string.IsNullOrWhiteSpace(apiKey)
                    ? " | کلید TMDB برای دریافت لوگوهای فاقد آدرس تنظیم نشده است."
                    : "");
        }
        catch (Exception ex)
        {
            _logoStatus.Text = "بررسی لوگوها ناموفق بود: " + ex.Message;
        }
        finally
        {
            if (_reloadLogoButton is not null) _reloadLogoButton.IsEnabled = true;
        }
    }

    private async Task EditKeywordAsync()
    {
        if (_keywordsGrid.SelectedItem is not MovieKeywordEditRow row || row.KeywordId <= 0)
        {
            MessageBox.Show(this, "یک کلیدواژه موجود را انتخاب کنید.", "کلیدواژه");
            return;
        }
        if (MessageBox.Show(this, "تغییر نام کلیدواژه روی همه فیلم‌هایی که از آن استفاده می‌کنند اثر دارد. ادامه می‌دهید؟",
            "ویرایش کلیدواژه", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            await using var db = DatabaseBootstrapper.CreateContext();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var keyword = await db.MetadataKeywords.FirstOrDefaultAsync(x => x.Id == row.KeywordId);
            if (keyword is null) throw new InvalidOperationException("کلیدواژه موجود نیست.");
            var values = EditDetailsDialog("ویرایش کلیدواژه", new Dictionary<string, string?>
            {
                ["نام انگلیسی"] = keyword.NameEnglish,
                ["نام فارسی"] = keyword.NamePersian,
                ["IMDb ID"] = row.ImdbId,
                ["TMDB ID"] = keyword.TmdbId?.ToString(CultureInfo.InvariantCulture)
            });
            if (values is null) return;
            var name = values["نام انگلیسی"].Trim();
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("نام انگلیسی الزامی است.");
            var imdbId = ParseKeywordImdbId(values["IMDb ID"]);
            var tmdb = ParsePositiveId(values["TMDB ID"]);
            await ValidateKeywordIdsAsync(db, keyword.Id, imdbId, tmdb);
            keyword.NameEnglish = name;
            keyword.NamePersian = NullIfBlank(values["نام فارسی"]);
            keyword.TmdbId = tmdb;
            await UpdateKeywordIdentitiesAsync(db, keyword.Id, imdbId, tmdb);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            row.Name = keyword.NamePersian ?? keyword.NameEnglish;
            row.ImdbId = imdbId;
            row.TmdbId = tmdb?.ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "ویرایش کلیدواژه", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private Dictionary<string, string>? EditDetailsDialog(string title, IReadOnlyDictionary<string, string?> fields)
    {
        var dialog = new Window
        {
            Title = title,
            Owner = this,
            Width = 720,
            Height = Math.Min(680, 170 + fields.Count * 53),
            MinWidth = 550,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FlowDirection = FlowDirection.RightToLeft,
            Background = new SolidColorBrush(Color.FromRgb(25, 23, 31)),
            Foreground = Brushes.White
        };
        var root = new DockPanel { Margin = new Thickness(12) };
        var footer = new StackPanel { Orientation = Orientation.Horizontal };
        footer.Children.Add(Button("ثبت مشخصات", (_, _) => dialog.DialogResult = true));
        footer.Children.Add(Button("انصراف", (_, _) => dialog.DialogResult = false));
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var stack = new StackPanel();
        var boxes = new Dictionary<string, TextBox>();
        foreach (var pair in fields)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var label = new TextBlock { Text = pair.Key, Width = 128, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(label, Dock.Right);
            row.Children.Add(label);
            var box = new TextBox { Text = pair.Value ?? "", MinHeight = 30 };
            row.Children.Add(box);
            boxes[pair.Key] = box;
            stack.Children.Add(row);
        }
        if (boxes.TryGetValue("آدرس لوگو", out var logoBox))
        {
            var border = new Border
            {
                Background = Brushes.White,
                Width = 180,
                Height = 95,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 8, 0, 8),
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(10)
            };
            var logo = new System.Windows.Controls.Image { Stretch = Stretch.Uniform };
            border.Child = logo;
            stack.Children.Add(border);
            void PreviewLogo()
            {
                logo.Source = ArtworkSource(logoBox.Text);
            }
            logoBox.LostFocus += (_, _) => PreviewLogo();
            var actions = new WrapPanel { Margin = new Thickness(0, 4, 0, 10) };
            actions.Children.Add(Button("انتخاب فایل لوگو", (_, _) =>
            {
                var picker = new OpenFileDialog { Title = "لوگوی شرکت", Filter = "Images|*.png;*.jpg;*.jpeg;*.webp|All files|*.*" };
                if (picker.ShowDialog(dialog) == true) { logoBox.Text = picker.FileName; PreviewLogo(); }
            }));
            actions.Children.Add(Button("دریافت از TMDB", async (_, _) =>
            {
                try
                {
                    if (!boxes.TryGetValue("TMDB ID", out var tmdbBox) ||
                        !int.TryParse(tmdbBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id <= 0)
                        throw new InvalidOperationException("ابتدا شناسه TMDB شرکت را وارد کنید.");
                    var settings = await new SettingsService().LoadAsync();
                    var key = !string.IsNullOrWhiteSpace(settings.TmdbApiKey) ? settings.TmdbApiKey.Trim() :
                        Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY");
                    if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("کلید TMDB در تنظیمات ثبت نشده است.");
                    var remote = await CompanyLogoStorageService.GetTmdbLogoPathAsync(id, key);
                    if (string.IsNullOrWhiteSpace(remote)) throw new InvalidOperationException("TMDB برای این شرکت لوگویی ندارد.");
                    logoBox.Text = remote;
                    PreviewLogo();
                }
                catch (Exception ex) { MessageBox.Show(dialog, ex.Message, "لوگوی TMDB", MessageBoxButton.OK, MessageBoxImage.Warning); }
            }));
            stack.Children.Add(actions);
            PreviewLogo();
            dialog.Height = Math.Min(740, dialog.Height + 170);
        }
        root.Children.Add(new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.Content = root;
        return dialog.ShowDialog() == true ? boxes.ToDictionary(x => x.Key, x => x.Value.Text) : null;
    }

    private static System.Windows.Media.ImageSource? ArtworkSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        try
        {
            var value = source.Trim();
            if (value.StartsWith("/", StringComparison.Ordinal) && !value.StartsWith("//", StringComparison.Ordinal))
                value = "https://image.tmdb.org/t/p/w300" + value;
            Uri uri;
            if (Uri.TryCreate(value, UriKind.Absolute, out var remote) &&
                (remote.Scheme == Uri.UriSchemeHttps || remote.Scheme == Uri.UriSchemeHttp)) uri = remote;
            else if (File.Exists(value)) uri = new Uri(Path.GetFullPath(value), UriKind.Absolute);
            else return null;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.DecodePixelWidth = 280;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = uri;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch { return null; }
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // Shared reference entities are created immediately. Movie membership is staged until the
    // parent editor is saved, matching the behavior of existing shared-person/company editing.
    private async Task AddNewPersonAsync()
    {
        try
        {
            var dialog = new PersonEditorWindow { Owner = this };
            if (dialog.ShowDialog() != true || dialog.Person is null) return;
            var person = dialog.Person;
            var repo = new PeopleRepository();
            await repo.SaveAsync(person);
            _credits.Add(new MovieCreditEditRow
            {
                PersonId = person.Id,
                Name = person.NameLocalized ?? person.Name,
                ProfilePath = person.ProfilePath,
                CreditType = "Cast",
                SortOrder = _credits.Count
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "افزودن شخص", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task AddNewCompanyAsync()
    {
        var values = EditDetailsDialog("شرکت جدید — مشخصات کامل", CompanyFields(null));
        if (values is null) return;
        try
        {
            var name = values["نام انگلیسی"].Trim();
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("نام انگلیسی شرکت الزامی است.");
            var imdb = ParseCompanyImdbId(values["IMDb ID"]);
            var tmdb = ParsePositiveId(values["TMDB ID"]);
            await using var db = DatabaseBootstrapper.CreateContext();
            if (await db.ProductionCompanies.AnyAsync(x =>
                (imdb != null && x.ImdbId == imdb) || (tmdb != null && x.TmdbId == tmdb)))
                throw new InvalidOperationException("شناسه IMDb یا TMDB قبلاً برای شرکت دیگری ثبت شده است. شرکت موجود را انتخاب کنید.");
            var company = new ProductionCompany
            {
                NameEnglish = name,
                NamePersian = NullIfBlank(values["نام فارسی"]),
                ImdbId = imdb,
                TmdbId = tmdb,
                CountryCode = NullIfBlank(values["کشور (ISO)"]),
                Homepage = NullIfBlank(values["وب‌سایت"]),
                LogoPath = NullIfBlank(values["آدرس لوگو"]),
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            };
            db.ProductionCompanies.Add(company);
            await db.SaveChangesAsync();
            await TryStoreCompanyLogoAsync(db, company);
            _companies.Add(new MovieCompanyEditRow
            {
                CompanyId = company.Id, Name = company.NamePersian ?? company.NameEnglish,
                ImdbId = company.ImdbId, TmdbId = company.TmdbId?.ToString(CultureInfo.InvariantCulture),
                CountryCode = company.CountryCode, LogoPath = company.LogoPath,
                LogoPreviewPath = File.Exists(company.LogoPath) ? company.LogoPath : null,
                SortOrder = _companies.Count
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "افزودن شرکت", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task AddNewKeywordAsync()
    {
        var values = EditDetailsDialog("کلیدواژه جدید — مشخصات کامل", KeywordFields(null));
        if (values is null) return;
        try
        {
            var name = values["نام انگلیسی"].Trim();
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("نام انگلیسی کلیدواژه الزامی است.");
            var imdbId = ParseKeywordImdbId(values["IMDb ID"]);
            var tmdbId = ParsePositiveId(values["TMDB ID"]);
            await using var db = DatabaseBootstrapper.CreateContext();
            await using var transaction = await db.Database.BeginTransactionAsync();
            await ValidateKeywordIdsAsync(db, 0, imdbId, tmdbId);
            var matches = await db.MetadataKeywords
                .Where(x => x.NameEnglish == name || x.NamePersian == name).Take(2).ToListAsync();
            if (matches.Count > 0)
                throw new InvalidOperationException("کلیدواژه‌ای با همین نام وجود دارد. از «افزودن موجود» استفاده کنید.");
            var keyword = new MetadataKeyword
            {
                NameEnglish = name,
                NamePersian = NullIfBlank(values["نام فارسی"]),
                TmdbId = tmdbId
            };
            db.MetadataKeywords.Add(keyword);
            await db.SaveChangesAsync();
            await UpdateKeywordIdentitiesAsync(db, keyword.Id, imdbId, tmdbId);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            _keywords.Add(new MovieKeywordEditRow
            {
                KeywordId = keyword.Id,
                Name = keyword.NamePersian ?? keyword.NameEnglish,
                ImdbId = imdbId,
                TmdbId = tmdbId?.ToString(CultureInfo.InvariantCulture)
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "افزودن کلیدواژه", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static Dictionary<string, string?> CompanyFields(ProductionCompany? company) => new()
    {
        ["نام انگلیسی"] = company?.NameEnglish,
        ["نام فارسی"] = company?.NamePersian,
        ["IMDb ID"] = company?.ImdbId,
        ["TMDB ID"] = company?.TmdbId?.ToString(CultureInfo.InvariantCulture),
        ["کشور (ISO)"] = company?.CountryCode,
        ["وب‌سایت"] = company?.Homepage,
        ["آدرس لوگو"] = company?.LogoPath
    };

    private static Dictionary<string, string?> KeywordFields(MetadataKeyword? keyword) => new()
    {
        ["نام انگلیسی"] = keyword?.NameEnglish,
        ["نام فارسی"] = keyword?.NamePersian,
        ["IMDb ID"] = null,
        ["TMDB ID"] = keyword?.TmdbId?.ToString(CultureInfo.InvariantCulture)
    };

    private static int? ParsePositiveId(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id <= 0)
            throw new InvalidOperationException("شناسه TMDB باید یک عدد مثبت باشد.");
        return id;
    }

    private static string? ParseCompanyImdbId(string? text)
    {
        var id = NullIfBlank(text)?.ToLowerInvariant();
        if (id is not null && !Regex.IsMatch(id, @"^co\d+$"))
            throw new InvalidOperationException("شناسه IMDb شرکت باید مثل co0000001 باشد.");
        return id;
    }

    private static string? ParseKeywordImdbId(string? text)
    {
        var id = NullIfBlank(text)?.ToLowerInvariant();
        if (id is not null && !Regex.IsMatch(id, @"^kw\d+$"))
            throw new InvalidOperationException("شناسه IMDb کلیدواژه باید مثل kw0000001 باشد.");
        return id;
    }

    private static async Task ValidateKeywordIdsAsync(MovieManagerDbContext db, int keywordId,
        string? imdbId, int? tmdbId)
    {
        if (tmdbId.HasValue && await db.MetadataKeywords.AnyAsync(x => x.Id != keywordId && x.TmdbId == tmdbId))
            throw new InvalidOperationException("شناسه TMDB برای کلیدواژه دیگری ثبت شده است.");
        if (imdbId is not null && await db.KeywordExternalIdentities.AnyAsync(x =>
            x.Provider == "IMDb" && x.ExternalId == imdbId && x.MetadataKeywordId != keywordId))
            throw new InvalidOperationException("شناسه IMDb برای کلیدواژه دیگری ثبت شده است.");
    }

    private static async Task UpdateKeywordIdentitiesAsync(MovieManagerDbContext db, int keywordId,
        string? imdbId, int? tmdbId)
    {
        var identities = await db.KeywordExternalIdentities
            .Where(x => x.MetadataKeywordId == keywordId && (x.Provider == "IMDb" || x.Provider == "TMDB"))
            .ToListAsync();
        var requested = new Dictionary<string, string?>
        {
            ["IMDb"] = imdbId,
            ["TMDB"] = tmdbId?.ToString(CultureInfo.InvariantCulture)
        };
        foreach (var record in identities)
            if (!string.Equals(record.ExternalId, requested[record.Provider], StringComparison.OrdinalIgnoreCase))
                db.KeywordExternalIdentities.Remove(record);
        // Delete previous keys before reusing a provider + external ID composite primary key.
        await db.SaveChangesAsync();
        foreach (var pair in requested)
        {
            if (string.IsNullOrWhiteSpace(pair.Value)) continue;
            if (identities.Any(x => x.Provider == pair.Key &&
                string.Equals(x.ExternalId, pair.Value, StringComparison.OrdinalIgnoreCase))) continue;
            if (await db.KeywordExternalIdentities.AnyAsync(x => x.Provider == pair.Key && x.ExternalId == pair.Value && x.MetadataKeywordId != keywordId))
                throw new InvalidOperationException($"شناسه {pair.Key} از قبل برای کلیدواژه دیگری ثبت شده است.");
            db.KeywordExternalIdentities.Add(new KeywordExternalIdentity
            {
                MetadataKeywordId = keywordId, Provider = pair.Key, ExternalId = pair.Value!
            });
        }
    }

    private static async Task TryStoreCompanyLogoAsync(MovieManagerDbContext db, ProductionCompany company)
    {
        if (string.IsNullOrWhiteSpace(company.LogoPath) && company.TmdbId is > 0)
        {
            try
            {
                var settings = await new SettingsService().LoadAsync();
                var apiKey = !string.IsNullOrWhiteSpace(settings.TmdbApiKey) ? settings.TmdbApiKey.Trim() :
                    Environment.GetEnvironmentVariable("MOVIEMANAGER_TMDB_API_KEY");
                if (!string.IsNullOrWhiteSpace(apiKey))
                    company.LogoPath = await CompanyLogoStorageService.GetTmdbLogoPathAsync(company.TmdbId.Value, apiKey);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
            {
                System.Diagnostics.Trace.TraceWarning("TMDB company logo lookup: " + ex.Message);
            }
        }
        if (string.IsNullOrWhiteSpace(company.LogoPath)) return;
        try
        {
            var path = await CompanyLogoStorageService.SaveAsync(company.Id, company.LogoPath);
            if (!string.IsNullOrWhiteSpace(path)) company.LogoPath = path;
            company.UpdatedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or TaskCanceledException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Company logo not downloaded: " + ex.Message);
        }
    }

    private string? PromptName(string title)
    {
        var dlg = new Window
        {
            Title = title,
            Width = 530,
            Height = 175,
            MinWidth = 430,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FlowDirection = FlowDirection.RightToLeft
        };
        var stack = new StackPanel { Margin = new Thickness(15) };
        var input = new TextBox { MinHeight = 32, Margin = new Thickness(0, 8, 0, 12) };
        stack.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(input);
        var add = Button("افزودن", (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(input.Text)) dlg.DialogResult = true;
        });
        add.IsDefault = true;
        stack.Children.Add(add);
        dlg.Content = stack;
        return dlg.ShowDialog() == true ? input.Text.Trim() : null;
    }

    private async Task<SelectionItem?> SelectExistingAsync(string title, Func<string, Task<List<SelectionItem>>> query)
    {
        var dlg = new Window
        {
            Title = title,
            Width = 720,
            Height = 560,
            MinWidth = 550,
            MinHeight = 390,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FlowDirection = FlowDirection.RightToLeft
        };
        var root = new DockPanel { Margin = new Thickness(12) };
        var searchPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var search = new TextBox { Width = 360, MinHeight = 33 };
        var grid = new DataGrid
        {
            IsReadOnly = true,
            AutoGenerateColumns = false,
            SelectionMode = DataGridSelectionMode.Single,
            CanUserAddRows = false
        };
        var find = Button("جست‌وجو", async (_, _) => await SearchAsync());
        searchPanel.Children.Add(search);
        searchPanel.Children.Add(find);
        DockPanel.SetDock(searchPanel, Dock.Top);
        root.Children.Add(searchPanel);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var select = Button("انتخاب", (_, _) => { if (grid.SelectedItem is SelectionItem) dlg.DialogResult = true; });
        footer.Children.Add(select);
        footer.Children.Add(Button("انصراف", (_, _) => dlg.DialogResult = false));
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        grid.Columns.Add(TextColumn("شناسه داخلی", nameof(SelectionItem.Id), true, 110));
        grid.Columns.Add(TextColumn("نام", nameof(SelectionItem.Name), true, 360));
        grid.Columns.Add(TextColumn("شناسه خارجی", nameof(SelectionItem.Extra), true, 160));
        grid.MouseDoubleClick += (_, _) => { if (grid.SelectedItem is SelectionItem) dlg.DialogResult = true; };
        root.Children.Add(grid);
        dlg.Content = root;

        async Task SearchAsync()
        {
            try
            {
                grid.ItemsSource = await query(search.Text.Trim());
            }
            catch (Exception ex)
            {
                MessageBox.Show(dlg, ex.Message, "جست‌وجو", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        dlg.Loaded += async (_, _) => await SearchAsync();
        return dlg.ShowDialog() == true ? grid.SelectedItem as SelectionItem : null;
    }

    private Task FinishAsync()
    {
        foreach (var grid in new[] { _creditsGrid, _companiesGrid, _keywordsGrid })
        {
            grid.CommitEdit(DataGridEditingUnit.Cell, true);
            grid.CommitEdit(DataGridEditingUnit.Row, true);
        }

        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Cast", "Director", "Writer", "Producer", "Cinematographer", "Composer", "Editor", "Crew", "Other"
        };
        if (_credits.Any(x => string.IsNullOrWhiteSpace(x.Name) || !allowed.Contains(x.CreditType?.Trim() ?? "") || x.SortOrder < 0))
        {
            MessageBox.Show(this,
                "نوع نقش باید Cast، Director، Writer، Producer، Cinematographer، Composer، Editor، Crew یا Other باشد و ترتیب منفی نباشد.",
                "اعتبارسنجی");
            return Task.CompletedTask;
        }
        if (_companies.Any(x => string.IsNullOrWhiteSpace(x.Name) || x.SortOrder < 0) ||
            _keywords.Any(x => string.IsNullOrWhiteSpace(x.Name)))
        {
            MessageBox.Show(this, "نام شرکت/کلیدواژه نباید خالی باشد و ترتیب شرکت باید نامنفی باشد.", "اعتبارسنجی");
            return Task.CompletedTask;
        }
        if (_companies.Where(x => x.CompanyId > 0).GroupBy(x => x.CompanyId).Any(x => x.Count() > 1) ||
            _keywords.Where(x => x.KeywordId > 0).GroupBy(x => x.KeywordId).Any(x => x.Count() > 1) ||
            _credits.Where(x => x.CreditId > 0).GroupBy(x => x.CreditId).Any(x => x.Count() > 1))
        {
            MessageBox.Show(this, "ورودی تکراری در لیست وجود دارد.", "اعتبارسنجی");
            return Task.CompletedTask;
        }

        Result = new MovieRelationsEditDraft(
            _credits.Select(x => x.Copy()).ToArray(),
            _companies.Select(x => x.Copy()).ToArray(),
            _keywords.Select(x => x.Copy()).ToArray());
        DialogResult = true;
        return Task.CompletedTask;
    }

    private sealed record SelectionItem(int Id, string Name, string Extra);
}

public abstract class MovieRelationEditRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged(string? propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    protected T CopyWithoutSubscribers<T>() where T : MovieRelationEditRow
    {
        var copy = (MovieRelationEditRow)MemberwiseClone();
        copy.PropertyChanged = null;
        return (T)copy;
    }
}

public sealed class MovieCreditEditRow : MovieRelationEditRow
{
    private string _name = "";
    private string? _profilePath;
    private string _creditType = "Cast";
    private string? _characterName;
    private string? _characterNamePersian;
    private string? _job;
    private string? _department;
    private bool _isTopStar;

    public int CreditId { get; set; }
    public int PersonId { get; set; }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string? ProfilePath
    {
        get => _profilePath;
        set => SetProperty(ref _profilePath, value);
    }

    public string CreditType
    {
        get => _creditType;
        set
        {
            if (!SetProperty(ref _creditType, value)) return;
            OnPropertyChanged(nameof(CreditTypeDisplay));
        }
    }

    public string? CharacterName
    {
        get => _characterName;
        set
        {
            if (!SetProperty(ref _characterName, value)) return;
            OnPropertyChanged(nameof(DisplayRole));
        }
    }

    public string? CharacterNamePersian
    {
        get => _characterNamePersian;
        set
        {
            if (!SetProperty(ref _characterNamePersian, value)) return;
            OnPropertyChanged(nameof(DisplayRole));
        }
    }

    public string? Job
    {
        get => _job;
        set
        {
            if (!SetProperty(ref _job, value)) return;
            OnPropertyChanged(nameof(DisplayRole));
            OnPropertyChanged(nameof(DisplayJobDepartment));
        }
    }

    public string? Department
    {
        get => _department;
        set
        {
            if (!SetProperty(ref _department, value)) return;
            OnPropertyChanged(nameof(DisplayRole));
            OnPropertyChanged(nameof(DisplayJobDepartment));
        }
    }

    public int SortOrder { get; set; }

    public bool IsTopStar
    {
        get => _isTopStar;
        set
        {
            if (!SetProperty(ref _isTopStar, value)) return;
            OnPropertyChanged(nameof(TopStarLabel));
        }
    }

    public string CreditTypeDisplay => string.IsNullOrWhiteSpace(CreditType) ? "—" : CreditType.Trim();
    public string TopStarLabel => IsTopStar ? "★ نقش اصلی" : "عضو";
    public string DisplayRole =>
        !string.IsNullOrWhiteSpace(CharacterNamePersian) ? CharacterNamePersian! :
        !string.IsNullOrWhiteSpace(CharacterName) ? CharacterName! :
        !string.IsNullOrWhiteSpace(Job) ? Job! :
        !string.IsNullOrWhiteSpace(Department) ? Department! :
        "بدون نقش مشخص";
    public string DisplayJobDepartment =>
        !string.IsNullOrWhiteSpace(Job) && !string.IsNullOrWhiteSpace(Department) ? $"{Job} • {Department}" :
        !string.IsNullOrWhiteSpace(Job) ? Job! :
        !string.IsNullOrWhiteSpace(Department) ? Department! :
        "";

    public MovieCreditEditRow Copy() => CopyWithoutSubscribers<MovieCreditEditRow>();
}

public sealed class MovieCompanyEditRow : MovieRelationEditRow
{
    private string _name = "";
    private string? _imdbId;
    private string? _tmdbId;
    private string? _logoPreviewPath;
    private string? _countryCode;

    public int CompanyId { get; set; }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string? ImdbId
    {
        get => _imdbId;
        set
        {
            if (!SetProperty(ref _imdbId, value)) return;
            OnPropertyChanged(nameof(CompanyMeta));
        }
    }

    public string? TmdbId
    {
        get => _tmdbId;
        set
        {
            if (!SetProperty(ref _tmdbId, value)) return;
            OnPropertyChanged(nameof(CompanyMeta));
        }
    }

    public string? LogoPath { get; set; }

    public string? LogoPreviewPath
    {
        get => _logoPreviewPath;
        set
        {
            if (!SetProperty(ref _logoPreviewPath, value)) return;
            OnPropertyChanged(nameof(LogoFallbackVisibility));
        }
    }

    public Visibility LogoFallbackVisibility => string.IsNullOrWhiteSpace(LogoPreviewPath)
        ? Visibility.Visible : Visibility.Collapsed;

    public string? CountryCode
    {
        get => _countryCode;
        set
        {
            if (!SetProperty(ref _countryCode, value)) return;
            OnPropertyChanged(nameof(CompanyMeta));
        }
    }

    public int SortOrder { get; set; }
    public string CompanyMeta => string.Join("  •  ", new[]
    {
        string.IsNullOrWhiteSpace(CountryCode) ? null : CountryCode,
        string.IsNullOrWhiteSpace(ImdbId) ? null : "IMDb: " + ImdbId,
        string.IsNullOrWhiteSpace(TmdbId) ? null : "TMDB: " + TmdbId
    }.Where(x => !string.IsNullOrWhiteSpace(x)));
    public MovieCompanyEditRow Copy() => CopyWithoutSubscribers<MovieCompanyEditRow>();
}

public sealed class MovieKeywordEditRow : MovieRelationEditRow
{
    private string _name = "";
    private string? _imdbId;
    private string? _tmdbId;

    public int KeywordId { get; set; }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    // Display-only provider identities. Stored in KeywordExternalIdentities.

    public string? ImdbId
    {
        get => _imdbId;
        set
        {
            if (!SetProperty(ref _imdbId, value)) return;
            OnPropertyChanged(nameof(SourceDisplay));
        }
    }

    public string? TmdbId
    {
        get => _tmdbId;
        set
        {
            if (!SetProperty(ref _tmdbId, value)) return;
            OnPropertyChanged(nameof(SourceDisplay));
        }
    }

    public string SourceDisplay =>
        !string.IsNullOrWhiteSpace(ImdbId) && !string.IsNullOrWhiteSpace(TmdbId) ? "IMDb + TMDB" :
        !string.IsNullOrWhiteSpace(ImdbId) ? "IMDb" :
        !string.IsNullOrWhiteSpace(TmdbId) ? "TMDB" : "دستی / نامشخص";
    public MovieKeywordEditRow Copy() => CopyWithoutSubscribers<MovieKeywordEditRow>();
}

public sealed record MovieRelationsEditDraft(
    IReadOnlyList<MovieCreditEditRow> Credits,
    IReadOnlyList<MovieCompanyEditRow> Companies,
    IReadOnlyList<MovieKeywordEditRow> Keywords);
