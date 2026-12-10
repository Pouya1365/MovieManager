using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class SubtitleIntelligenceWindow : Window
{
    private readonly SubtitleIntelligenceService _service = new();
    private IReadOnlyList<SubtitleIntelligenceRow> _rows = [];
    private bool _analyzing;

    public SubtitleIntelligenceWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await AnalyzeAsync();
    }

    private async Task AnalyzeAsync()
    {
        if (_analyzing) return;
        _analyzing = true;
        try
        {
            IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Starting subtitle analysis...");
            var progress = new Progress<string>(message => StatusText.Text = message);
            var report = await _service.AnalyzeAsync(progress);
            _rows = report.Rows;
            SummaryText.Text =
                $"Subtitles: {report.TotalCount:N0} · Analyzed: {report.AnalyzedCount:N0} · " +
                $"Persian: {report.PersianCount:N0} · English: {report.EnglishCount:N0} · " +
                $"Embedded: {report.EmbeddedCount:N0} · Nearby unlinked: {report.DiscoveredCount:N0} · " +
                $"Forced: {report.ForcedCount:N0} · SDH: {report.HearingImpairedCount:N0} · " +
                $"Duplicates: {report.DuplicateCount:N0} · Timing warnings: {report.TimingWarningCount:N0} · " +
                $"Invalid: {report.InvalidCount:N0} · Missing: {report.MissingCount:N0}";
            ApplyFilter();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Analysis complete. Subtitle files and database records were not modified.");
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Subtitle analysis failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Subtitle Intelligence", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; _analyzing = false; }
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e) => await AnalyzeAsync();

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) ApplyFilter();
    }

    private void ApplyFilter()
    {
        var status = (StatusFilterBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        var language = (LanguageFilterBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        SubtitleGrid.ItemsSource = _rows.Where(row =>
            (string.IsNullOrWhiteSpace(status) || status == "All findings" || row.Status == status) &&
            (string.IsNullOrWhiteSpace(language) || language == "All languages" ||
             row.LanguageDetected == language))
            .ToList();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Run an analysis before exporting.", "Subtitle Intelligence",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export subtitle intelligence report",
            Filter = "CSV files|*.csv",
            FileName = $"movie-manager-subtitles-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            AddExtension = true,
            DefaultExt = ".csv"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var builder = new StringBuilder();
            builder.AppendLine("Status,MediaKind,Owner,StoredLanguage,DetectedLanguage,FilePath,Format,Encoding,CueCount,TextLineCount,IsDefault,IsForced,IsHearingImpaired,IsEmbedded,IsEmbeddedVerified,IsRegistered,RegistrationStatus,StreamIndex,TimingStatus,SHA256,Recommendation,Details");
            foreach (var row in _rows)
                builder.AppendLine(string.Join(",",
                    Csv(row.Status), Csv(row.MediaKind), Csv(row.Owner), Csv(row.LanguageStored),
                    Csv(row.LanguageDetected), Csv(row.FilePath), Csv(row.Format), Csv(row.EncodingName),
                    Csv(row.CueCount.ToString()), Csv(row.TextLineCount.ToString()),
                    Csv(row.IsDefault.ToString()), Csv(row.IsForced.ToString()),
                    Csv(row.IsHearingImpaired.ToString()), Csv(row.IsEmbedded.ToString()),
                    Csv(row.IsEmbeddedVerified.ToString()), Csv(row.IsRegistered.ToString()), Csv(row.RegistrationStatus),
                    Csv(row.StreamIndex?.ToString() ?? ""), Csv(row.TimingStatus), Csv(row.Sha256),
                    Csv(row.Recommendation), Csv(row.Details)));

            File.WriteAllText(dialog.FileName, builder.ToString(), new UTF8Encoding(true));
            StatusText.Text = $"Report exported to {dialog.FileName}";
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Export report", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string Csv(string value) =>
        "\"" + value.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"";
}
