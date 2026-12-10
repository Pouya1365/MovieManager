using System.Windows;
using System.Windows.Controls;
using MovieManager.Modules.Metadata.Services;

namespace MovieManager.Modules.Metadata.Views;

public partial class MetadataQualityWindow : Window
{
    private readonly MetadataQualityService _service = new();
    private IReadOnlyList<MetadataQualityFinding> _findings = [];
    private bool _loading;

    public MetadataQualityWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RunAuditAsync();
    }

    private async void OpenRepair_Click(object sender, RoutedEventArgs e)
    {
        var window = new MetadataRepairWindow { Owner = this };
        window.ShowDialog();
        await RunAuditAsync();
    }

    private async void RunAudit_Click(object sender, RoutedEventArgs e) => await RunAuditAsync();

    private async Task RunAuditAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scanning movies, series, people, artwork, media and subtitles...");
            FindingsGrid.ItemsSource = null;
            var report = await _service.RunAuditAsync();
            _findings = report.Findings;
            ScoreText.Text = $"{report.QualityScore}%";
            MoviesText.Text = report.MovieCount.ToString();
            SeriesText.Text = report.SeriesCount.ToString();
            PeopleText.Text = report.PeopleCount.ToString();
            IssuesText.Text = report.Findings.Count.ToString();
            ApplyFilters();
            StatusText.Text =
                $"Completed {report.GeneratedUtc.ToLocalTime():g} · " +
                $"{report.ErrorCount} error(s), {report.WarningCount} warning(s), {report.InfoCount} info item(s). " +
                "This audit is read-only; no library data was changed.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Audit failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Metadata Quality Center",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _loading = false; }
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilters();
    private void Filter_Changed(object sender, SelectionChangedEventArgs e) => ApplyFilters();

    private void ApplyFilters()
    {
        if (!IsLoaded) return;
        var severity = (SeverityBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "All severities";
        var category = (CategoryBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "All categories";
        var query = SearchBox.Text?.Trim();

        FindingsGrid.ItemsSource = _findings.Where(x =>
            (severity == "All severities" || x.Severity == severity) &&
            (category == "All categories" || x.Category == category) &&
            (string.IsNullOrWhiteSpace(query) ||
             x.EntityName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             x.Issue.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             x.Recommendation.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             x.EntityType.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }
}
