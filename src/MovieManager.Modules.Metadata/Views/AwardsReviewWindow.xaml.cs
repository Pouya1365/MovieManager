using System.Windows;
using MovieManager.Modules.Metadata.Models;
using MovieManager.Modules.Metadata.Services;

namespace MovieManager.Modules.Metadata.Views;

public partial class AwardsReviewWindow : Window
{
    private readonly int _movieId;
    private readonly string _imdbId;
    private readonly MovieAwardsPreviewService _previewService = new();
    private readonly MovieAwardsStore _store = new();
    private MovieAwardsPreview? _preview;
    private List<AwardRow> _rows = [];

    public AwardsReviewWindow(int movieId, string imdbId)
    {
        InitializeComponent();
        _movieId = movieId;
        _imdbId = imdbId;
        TitleText.Text = $"جوایز و نامزدی‌ها — {_imdbId}";
        SourceText.Text = string.IsNullOrWhiteSpace(_imdbId) ? "شناسه IMDb ثبت نشده است." : "منبع: صفحه عمومی جوایز IMDb";
        Loaded += async (_, _) => await LoadSavedAsync();
    }

    private async Task LoadSavedAsync()
    {
        try
        {
            var saved = await _store.GetForMovieAsync(_movieId);
            _rows = saved.Select(x => new AwardRow
            {
                AwardText = x.AwardText, AwardOrganization = x.AwardOrganization,
                Category = x.Category, Year = x.Year, Recipient = x.Recipient, NominationDetail = x.NominationDetail,
                Outcome = x.Rank > 1 ? $"مقام {x.Rank}" : x.IsWinner == true ? "برنده" : x.IsWinner == false ? "نامزد" : "نامشخص",
                IsSelected = false
            }).ToList();
            AwardsGrid.ItemsSource = _rows;
            SummaryText.Text = saved.Count == 0 ? "هنوز جایزه‌ای ذخیره نشده است. برای بررسی، روی دریافت جوایز IMDb بزنید." : $"{saved.Count} جایزه یا نامزدی در کتابخانه ذخیره شده است.";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Fetch_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_imdbId)) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Add an IMDb title ID to the movie first."); return; }
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Fetching public IMDb awards data...");
            _preview = await _previewService.FetchAsync(_imdbId);
            _rows = _preview.Items.Select(x => new AwardRow
            {
                AwardText = x.AwardText, AwardOrganization = x.AwardOrganization,
                Category = x.Category, Year = x.Year, Recipient = x.Recipient, NominationDetail = x.NominationDetail,
                Outcome = x.Rank > 1 ? $"مقام {x.Rank}" : x.IsWinner == true ? "برنده" : x.IsWinner == false ? "نامزد" : "نامشخص",
                IsSelected = x.IsSelected,
                Source = x
            }).ToList();
            AwardsGrid.ItemsSource = _rows;
            SummaryText.Text = $"برنده: {_preview.Wins?.ToString() ?? "نامشخص"} • نامزدی: {_preview.Nominations?.ToString() ?? "نامشخص"} • رکوردهای قابل انتخاب: {_rows.Count}";
            SourceText.Text = _preview.SourceUrl;
            StatusText.Text = string.Join(" ", _preview.Warnings);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_preview is null) { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Fetch and review awards before saving."); return; }
        try
        {
            var selected = _rows.Where(row => row.Source is not null)
                .Select(row => row.Source! with { IsSelected = row.IsSelected }).ToList();
            var selectedPreview = new MovieAwardsPreview
            {
                ImdbId = _preview.ImdbId, Items = selected, Wins = _preview.Wins,
                Nominations = _preview.Nominations, OscarWins = _preview.OscarWins, OscarNominations = _preview.OscarNominations, Provider = _preview.Provider,
                SourceUrl = _preview.SourceUrl, RetrievedUtc = _preview.RetrievedUtc,
                Warnings = _preview.Warnings
            };
            var inserted = await _store.SaveSelectedAsync(_movieId, selectedPreview);
            StatusText.Text = $"{inserted} رکورد جدید ذخیره شد؛ رکوردهای شناخته‌شده به‌روزرسانی شدند.";
            await LoadSavedAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ShowError(Exception ex)
    {
        StatusText.Text = ex.Message;
        MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Awards & Nominations", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private sealed class AwardRow
    {
        public string AwardText { get; init; } = "";
        public string? AwardOrganization { get; init; }
        public string? Category { get; init; }
        public string? Year { get; init; }
        public string? Recipient { get; init; }
        public string? NominationDetail { get; init; }
        public string Outcome { get; init; } = "Unknown";
        public bool IsSelected { get; set; }
        public MovieAwardItemPreview? Source { get; init; }
    }
}
