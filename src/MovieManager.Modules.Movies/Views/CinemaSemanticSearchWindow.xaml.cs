using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MovieManager.Modules.Movies.Models;
using MovieManager.Modules.Movies.Services;

using MovieManager.Modules.Settings.Services;
namespace MovieManager.Modules.Movies.Views;

public partial class CinemaSemanticSearchWindow : Window
{
    private readonly CinemaSemanticSearchService _service = new();
    private CancellationTokenSource? _searchCts;

    public CinemaSemanticSearchWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await ApplyDesignPresentationAsync();
        Closed += (_, _) => _searchCts?.Cancel();
    }

    private async Task ApplyDesignPresentationAsync()
    {
        try
        {
            var settings = await new SettingsService().LoadAsync();
            var style = settings.DesignStyle ?? "CinemaPremium";
            var compact = style is "ProfessionalStudio" or "MonochromePro";
            ResultsGrid.RowHeight = compact ? 29 : style == "AppleMinimal" ? 46 : 36;
            ResultsGrid.FontSize = compact ? 11 : 12;
            ResultsGrid.GridLinesVisibility = compact ? DataGridGridLinesVisibility.Horizontal : DataGridGridLinesVisibility.None;
            var root = Content as FrameworkElement;
            if (root is not null) root.Margin = compact ? new Thickness(14) : style == "AppleMinimal" ? new Thickness(30) : new Thickness(22);
        }
        catch { }
    }

    private async void Search_Click(object sender, RoutedEventArgs e) => await RunSearchAsync();

    private async Task RunSearchAsync()
    {
        var query = QueryBox.Text.Trim();
        if (query.Length < 3)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("لطفاً توصیف دقیق‌تری وارد کن.", "Cinema DNA Search", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        SearchButton.IsEnabled = false;
        StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("در حال تحلیل درخواست و جستجو در آرشیو محلی…");
        ResultsGrid.ItemsSource = null;
        try
        {
            var result = await _service.SearchAsync(query, _searchCts.Token);
            ResultsGrid.ItemsSource = result.Results;
            InterpretationText.Text = result.Explanation;
            StatusText.Text = $"{result.Results.Count:N0} نتیجه پیدا شد. برای باز کردن جزئیات، روی نتیجه دوبار کلیک کن.";
            EngineText.Text = result.UsedAi
                ? "Ollama برای استخراج مفاهیم استفاده شد؛ رتبه‌بندی روی اطلاعات محلی انجام شد. امتیاز تطبیق، احتمال یا ارزیابی قطعی کیفیت فیلم نیست."
                : "جستجوی جایگزین متنی اجرا شد؛ برای درک بهتر درخواست فارسی، Ollama را در Settings فعال کن.";
        }
        catch (OperationCanceledException) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("جستجو لغو شد."); }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("جستجو انجام نشد.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Cinema DNA Search", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { SearchButton.IsEnabled = true; }
    }

    private void Results_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not CinemaSemanticResult selected) return;
        var details = new MovieDetailsWindow(selected.MovieId) { Owner = this };
        details.ShowDialog();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
