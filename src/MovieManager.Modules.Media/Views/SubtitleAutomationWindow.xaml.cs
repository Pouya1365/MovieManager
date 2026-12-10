using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using MovieManager.Modules.Media.Services;

namespace MovieManager.Modules.Media.Views;

public partial class SubtitleAutomationWindow : Window
{
    private readonly SubtitleAutomationService _automation = new();

    public SubtitleAutomationWindow()
    {
        InitializeComponent();
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        var languages = new List<string>();
        if (PersianCheck.IsChecked == true) languages.Add("fa");
        if (EnglishCheck.IsChecked == true) languages.Add("en");
        if (ArabicCheck.IsChecked == true) languages.Add("ar");
        if (languages.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select at least one preferred language.", "Subtitle audit",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            ScanButton.IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Starting full subtitle audit…");
            var progress = new Progress<string>(message => StatusText.Text = message);
            var report = await _automation.RunAuditAsync(languages, progress);
            AuditGrid.ItemsSource = report.Rows;
            MediaCountText.Text = report.ScannedMediaFiles.ToString("N0");
            MissingCountText.Text = report.MissingSubtitleSlots.ToString("N0");
            HealthyCountText.Text = report.HealthySubtitleFiles.ToString("N0");
            InvalidCountText.Text = (report.MissingSubtitleFiles + report.InvalidSubtitleFiles).ToString("N0");
            DuplicateCountText.Text = report.DuplicateSubtitleFiles.ToString("N0");
            StatusText.Text = $"Audit completed in {(report.CompletedUtc - report.StartedUtc).TotalSeconds:N1}s. " +
                $"JSON: {report.ReportPath} | CSV: {report.CsvReportPath}";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Subtitle audit failed: ") + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Subtitle audit", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            ScanButton.IsEnabled = true;
        }
    }

    private void OpenManager_Click(object sender, RoutedEventArgs e)
    {
        var window = new SubtitleManagerWindow { Owner = this };
        window.ShowDialog();
    }
}
