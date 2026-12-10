using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using MovieManager.Modules.Metadata.Services;

namespace MovieManager.Modules.Metadata.Views;

/// <summary>Selects a previously saved preview without re-running the provider search.</summary>
public sealed class MetadataDraftPickerWindow : Window
{
    private readonly DataGrid _grid;
    public MetadataImportDraftInfo? SelectedDraft { get; private set; }

    public MetadataDraftPickerWindow()
    {
        Title = "پیش‌نویس‌های ذخیره‌شده فراداده";
        Width = 990;
        Height = 510;
        MinWidth = 660;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = FlowDirection.RightToLeft;
        Background = (Brush)Application.Current.TryFindResource("AppBackground") ?? Brushes.Black;
        Foreground = (Brush)Application.Current.TryFindResource("TextPrimary") ?? Brushes.White;

        var root = new DockPanel { Margin = new Thickness(18) };
        Content = root;
        var heading = new TextBlock
        {
            Text = "انتخاب پیش‌نویس برای ادامه و ذخیره نهایی",
            FontSize = 20, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 12)
        };
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);

        var description = new TextBlock
        {
            Text = "پیش‌نویس‌ها در پوشه محلی ویندوز ذخیره می‌شوند؛ بازکردن آن‌ها هنوز دیتابیس را تغییر نمی‌دهد. پیش‌نویس‌های قدیمی‌تر از ۲۴ ساعت برای ذخیره نهایی به دریافت مجدد اطلاعات نیاز دارند.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12),
            Foreground = (Brush)Application.Current.TryFindResource("TextSecondary") ?? Brushes.LightGray
        };
        DockPanel.SetDock(description, Dock.Top);
        root.Children.Add(description);

        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        var open = new Button { Content = "بازکردن پیش‌نویس", Padding = new Thickness(15, 8, 15, 8), Margin = new Thickness(5, 0, 0, 0) };
        open.Click += (_, _) => OpenSelected();
        bottom.Children.Add(open);
        var remove = new Button { Content = "حذف پیش‌نویس", Padding = new Thickness(15, 8, 15, 8), Margin = new Thickness(5, 0, 0, 0) };
        remove.Click += (_, _) => DeleteSelected();
        bottom.Children.Add(remove);
        var close = new Button { Content = "بستن", Padding = new Thickness(15, 8, 15, 8) };
        close.Click += (_, _) => Close();
        bottom.Children.Add(close);

        _grid = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true,
            CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            Background = (Brush)Application.Current.TryFindResource("Surface") ?? Brushes.Black,
            Foreground = (Brush)Application.Current.TryFindResource("TextPrimary") ?? Brushes.White
        };
        _grid.Columns.Add(new DataGridTextColumn { Header = "فیلم", Binding = new Binding(nameof(MetadataImportDraftInfo.MovieTitle)), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "IMDb", Binding = new Binding(nameof(MetadataImportDraftInfo.ImdbId)), Width = new DataGridLength(115) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "TMDB", Binding = new Binding(nameof(MetadataImportDraftInfo.TmdbId)), Width = new DataGridLength(85) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "آخرین ذخیره", Binding = new Binding(nameof(MetadataImportDraftInfo.SavedAtText)), Width = new DataGridLength(150) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "وضعیت", Binding = new Binding(nameof(MetadataImportDraftInfo.Status)), Width = new DataGridLength(170) });
        _grid.MouseDoubleClick += (_, _) => OpenSelected();
        root.Children.Add(_grid);
        Refresh();
    }

    private void Refresh()
    {
        var items = MetadataImportDraftStore.List();
        _grid.ItemsSource = items;
        if (items.Count > 0) _grid.SelectedIndex = 0;
    }

    private void OpenSelected()
    {
        if (_grid.SelectedItem is not MetadataImportDraftInfo item) return;
        if (!item.IsReadable)
        {
            MessageBox.Show(this, "فایل انتخاب‌شده ناقص یا آسیب‌دیده است. می‌توانی آن را حذف کنی یا نسخه پشتیبان فایل را جایگزین کنی.",
                "پیش‌نویس نامعتبر", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (item.IsExpired && MessageBox.Show(this,
                "این پیش‌نویس بیش از ۲۴ ساعت قدمت دارد. برای جلوگیری از ثبت فراداده قدیمی، سیستم اجازه ذخیره نهایی آن را نمی‌دهد. می‌خواهی فقط برای مشاهده و بررسی آن را باز کنی؟",
                "مهلت پیش‌نویس به پایان رسیده", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        SelectedDraft = item;
        DialogResult = true;
    }

    private void DeleteSelected()
    {
        if (_grid.SelectedItem is not MetadataImportDraftInfo item) return;
        if (MessageBox.Show(this, $"پیش‌نویس «{item.MovieTitle}» از رایانه حذف شود؟ این کار فیلم‌های ذخیره‌شده در دیتابیس را حذف نمی‌کند.",
                "تأیید حذف پیش‌نویس", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        try
        {
            MetadataImportDraftStore.Delete(item);
            Refresh();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "حذف پیش‌نویس ناموفق بود: " + ex.Message, "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
