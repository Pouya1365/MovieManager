using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using MovieManager.Modules.Movies.Services;

namespace MovieManager.Modules.Movies.Views;

/// <summary>Searchable native WPF multiple/single choice picker. Returns invariant codes for storage.</summary>
internal static class MovieMetadataChoicePicker
{
    private sealed record Option(string Code, string Name);

    public static string[] PickGenres(Window owner, IEnumerable<string> current) =>
        Pick(owner, "انتخاب ژانرهای فیلم", MovieMetadataLabels.AvailableGenres
            .Select(x => new Option(x, MovieMetadataLabels.Genre(x))), current.Select(MovieMetadataLabels.CanonicalGenre), false);

    public static string[] PickCountries(Window owner, IEnumerable<string> current) =>
        Pick(owner, "انتخاب کشورهای سازنده", CultureInfo.GetCultures(CultureTypes.SpecificCultures)
            .Select(c => { try { return new RegionInfo(c.Name); } catch { return null; } })
            .Where(x => x is not null && x.TwoLetterISORegionName.Length == 2)
            .Select(x => x!.TwoLetterISORegionName.ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(x => new Option(x, MovieMetadataLabels.Country(x)))
            .OrderBy(x => x.Name, StringComparer.CurrentCulture),
            current.Select(x => x.ToUpperInvariant()), false);

    public static string[] PickLanguages(Window owner, IEnumerable<string> current, bool oneOnly = false) =>
        Pick(owner, oneOnly ? "انتخاب زبان اصلی" : "انتخاب زبان‌های گفتاری", CultureInfo.GetCultures(CultureTypes.NeutralCultures)
            .Where(x => x.TwoLetterISOLanguageName.Length == 2 && x.TwoLetterISOLanguageName.All(char.IsLetter))
            .Select(x => x.TwoLetterISOLanguageName.ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(x => new Option(x, MovieMetadataLabels.LanguageName(x)))
            .OrderBy(x => x.Name, StringComparer.CurrentCulture), current.Select(x => x.ToLowerInvariant()), oneOnly);

    public static string[] PickAgeRating(Window owner, string? current) =>
        Pick(owner, "انتخاب یک رده‌بندی سنی", new[]
        {
            "G", "PG", "PG-13", "R", "NC-17", "TV-Y", "TV-Y7", "TV-G", "TV-PG", "TV-14", "TV-MA", "U", "12", "12A", "15", "16", "18", "NR", "Unrated", "Not Rated"
        }.Select(x => new Option(x, x)), string.IsNullOrWhiteSpace(current) ? Array.Empty<string>() : new[] { current! }, true);

    private static string[] Pick(Window owner, string title, IEnumerable<Option> source,
        IEnumerable<string> selected, bool single)
    {
        var old = new HashSet<string>(selected.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()), StringComparer.OrdinalIgnoreCase);
        var choices = source.DistinctBy(x => x.Code, StringComparer.OrdinalIgnoreCase).ToList();
        // Keep imported values that are not part of the standard choice list; never silently delete them.
        foreach (var existing in old)
            if (!choices.Any(x => x.Code.Equals(existing, StringComparison.OrdinalIgnoreCase)))
                choices.Insert(0, new Option(existing, existing + " (ثبت‌شده)"));
        var dialog = new Window
        {
            Title = title, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 570, Height = 660, MinWidth = 440, MinHeight = 440, ResizeMode = ResizeMode.CanResize,
            FlowDirection = FlowDirection.RightToLeft,
            Background = new SolidColorBrush(Color.FromRgb(27, 24, 35)), Foreground = Brushes.White,
            ShowInTaskbar = false
        };
        var root = new DockPanel { Margin = new Thickness(16) };
        dialog.Content = root;
        var heading = new TextBlock { Text = title + (single ? " (فقط یک مورد)" : " (چند انتخاب مجاز است)"),
            FontWeight = FontWeights.SemiBold, FontSize = 17, Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
        var search = new TextBox { Height = 36, Padding = new Thickness(9, 5, 9, 5),
            Background = new SolidColorBrush(Color.FromRgb(45, 39, 53)), Foreground = Brushes.White,
            CaretBrush = Brushes.White, Margin = new Thickness(0, 0, 0, 12),
            ToolTip = "جستجو بر اساس نام یا کد انگلیسی" };
        DockPanel.SetDock(search, Dock.Top); root.Children.Add(search);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        var selectedControls = new List<(Option Option, ToggleButton Button)>();
        var panel = new StackPanel();
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel };
        root.Children.Add(scroll);
        foreach (var choice in choices)
        {
            ToggleButton toggle = single ? new RadioButton { GroupName = "MetadataPicker", IsChecked = old.Contains(choice.Code) } :
                new CheckBox { IsChecked = old.Contains(choice.Code) };
            toggle.Content = new TextBlock { Text = choice.Name + "   (" + choice.Code + ")", TextWrapping = TextWrapping.Wrap };
            toggle.Foreground = Brushes.White;
            toggle.Padding = new Thickness(7, 6, 7, 6);
            toggle.Margin = new Thickness(0, 1, 0, 1);
            toggle.MinHeight = 32;
            toggle.Tag = choice.Code;
            selectedControls.Add((choice, toggle));
            panel.Children.Add(toggle);
        }
        search.TextChanged += (_, _) =>
        {
            var term = search.Text.Trim();
            foreach (var (option, toggle) in selectedControls)
                toggle.Visibility = term.Length == 0 || option.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)
                    || option.Code.Contains(term, StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
        };
        string[] result = old.ToArray();
        var accept = new Button { Content = "تأیید انتخاب‌ها", MinWidth = 145, Padding = new Thickness(13, 8, 13, 8),
            Margin = new Thickness(0, 0, 9, 0) };
        accept.Click += (_, _) =>
        {
            result = selectedControls.Where(x => x.Button.IsChecked == true).Select(x => x.Option.Code).ToArray();
            dialog.DialogResult = true;
        };
        var clear = new Button { Content = "پاک‌کردن انتخاب‌ها", Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 9, 0) };
        clear.Click += (_, _) => { foreach (var entry in selectedControls) entry.Button.IsChecked = false; };
        var cancel = new Button { Content = "انصراف", Padding = new Thickness(12, 8, 12, 8), IsCancel = true };
        cancel.Click += (_, _) => dialog.DialogResult = false;
        footer.Children.Add(accept); footer.Children.Add(clear); footer.Children.Add(cancel);
        return dialog.ShowDialog() == true ? result : old.ToArray();
    }
}
