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

public partial class MediaQualityWindow : Window
{
    private readonly MediaQualityService _service = new();
    private readonly DeepMediaIntegrityService _deepIntegrity = new();
    private IReadOnlyList<MediaQualityRow> _rows = [];
    private bool _analyzing;

    public MediaQualityWindow()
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
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Starting FFprobe analysis...");
            var progress = new Progress<string>(message => StatusText.Text = message);
            var report = await _service.AnalyzeAsync(progress);
            _rows = report.Rows;
            SummaryText.Text =
                $"Files: {report.TotalCount:N0} · Analyzed: {report.AnalyzedCount:N0} · " +
                $"Compared titles: {report.ComparedGroupCount:N0} · Balanced picks: {report.BalancedRecommendationCount:N0} · " +
                $"Potential space if alternatives are removed: {report.PotentialSavingsDisplay} · " +
                $"Poor: {report.PoorCount:N0} · Invalid: {report.InvalidCount:N0} · Unavailable: {report.UnavailableCount:N0}";
            ApplyFilter();
            StatusText.Text = report.AnalyzedCount == 0
                ? "No files could be analyzed. Check that FFmpeg/ffprobe is installed and available on PATH."
                : "Analysis complete. No media files or database records were modified.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Analysis failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Media Quality", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; _analyzing = false; }
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e) => await AnalyzeAsync();

    private void Compare_Click(object sender, RoutedEventArgs e)
    {
        var selected = QualityGrid.SelectedItems.Cast<object>()
            .OfType<MediaQualityRow>()
            .Take(3)
            .ToList();
        if (selected.Count != 2)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select exactly two versions in the list. Use Ctrl-click to select the second file.",
                "Compare media versions", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!string.Equals(selected[0].GroupKey, selected[1].GroupKey, StringComparison.OrdinalIgnoreCase))
        {
            var answer = MovieManager.Localization.LocalizedMessageBox.Show(
                "These files are registered under different movies or episodes. Compare their technical properties anyway?",
                "Different catalog items", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
        }

        var window = new MediaQualityComparisonWindow(selected[0], selected[1]) { Owner = this };
        window.ShowDialog();
    }

    private async void Duplicates_Click(object sender, RoutedEventArgs e)
    {
        if (_analyzing) return;
        var answer = MessageBox.Show(
            MovieManager.Localization.LocalizationService.Current.TranslateText("Find exact duplicate files by computing SHA-256 for every registered media file?") + "\n\n" +
            MovieManager.Localization.LocalizationService.Current.TranslateText("This reads all accessible media files from start to end and may take a long time on large libraries or NAS storage. No files will be changed or deleted."),
            MovieManager.Localization.LocalizationService.Current.TranslateText("Confirm exact duplicate scan"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;
        try
        {
            _analyzing = true;
            IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Computing SHA-256 hashes. This reads every registered media file in full…");
            var progress = new Progress<string>(message => StatusText.Text = message);
            var groups = await _service.FindExactDuplicatesAsync(progress);
            foreach (var row in _rows)
            {
                row.ExactHash = "";
                row.DuplicateGroup = "";
                row.DuplicateCount = 0;
            }

            foreach (var group in groups)
            {
                foreach (var path in group.FilePaths)
                {
                    var row = _rows.FirstOrDefault(x =>
                        string.Equals(x.FilePath, path, StringComparison.OrdinalIgnoreCase));
                    if (row is null) continue;
                    row.ExactHash = group.Sha256;
                    row.DuplicateGroup = group.Sha256[..12];
                    row.DuplicateCount = group.Count;
                    row.Notes = string.IsNullOrWhiteSpace(row.Notes)
                        ? $"Exact duplicate content detected (SHA-256 group {row.DuplicateGroup})."
                        : row.Notes + $" Exact duplicate content detected (SHA-256 group {row.DuplicateGroup}).";
                }
            }

            QualityGrid.Items.Refresh();
            var duplicatedFiles = groups.Sum(x => x.Count);
            StatusText.Text = groups.Count == 0
                ? "No exact duplicate files found. Hashing is byte-for-byte; visually similar encodes are not duplicates."
                : $"Found {groups.Count} exact duplicate group(s), {duplicatedFiles} file entries. " +
                  "No files were deleted or changed.";
            if (groups.Count > 0)
            {
                var details = string.Join(Environment.NewLine + Environment.NewLine,
                    groups.Take(10).Select(x =>
                        $"{x.Count} copies · {x.SizeDisplay}" + Environment.NewLine +
                        string.Join(Environment.NewLine, x.FilePaths.Take(4))));
                MovieManager.Localization.LocalizedMessageBox.Show(details, "Exact duplicate files",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Exact duplicate scan",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsEnabled = true;
            _analyzing = false;
        }
    }


    private async void DeepCheck_Click(object sender, RoutedEventArgs e)
    {
        if (QualityGrid.SelectedItem is not MediaQualityRow row)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a media file row first.", "Deep integrity check",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var answer = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Run a full decode check on this file?\n\n{row.FilePath}\n\nThis reads the media from start to end and can take several minutes. It does not modify the file.",
            "Confirm deep integrity check", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            IsEnabled = false;
            row.DeepCheckStatus = "Running…";
            QualityGrid.Items.Refresh();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("FFmpeg is decoding video and audio streams. Large files may take several minutes…");

            var result = await _deepIntegrity.CheckAsync(row.FilePath, TimeSpan.FromMinutes(10));
            row.DeepCheckStatus = result.Status;
            row.Notes = string.IsNullOrWhiteSpace(row.Notes)
                ? result.Details : row.Notes + " Deep check: " + result.Details;
            QualityGrid.Items.Refresh();
            StatusText.Text = $"Deep integrity check: {result.Status}. {result.Details}";
        }
        catch (Exception ex)
        {
            row.DeepCheckStatus = "Error";
            row.Notes = row.Notes + " Deep check error: " + ex.Message;
            QualityGrid.Items.Refresh();
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Deep integrity check",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; }
    }


    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) ApplyFilter();
    }

    private void ApplyFilter()
    {
        var kind = (KindFilterBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        var quality = (QualityFilterBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        QualityGrid.ItemsSource = _rows.Where(row =>
            (string.IsNullOrWhiteSpace(kind) || kind == "All media" || row.MediaKind == kind) &&
            (string.IsNullOrWhiteSpace(quality) || quality == "All quality" || row.QualityLabel == quality))
            .ToList();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Run an analysis before exporting.", "Media Quality",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export media quality report",
            Filter = "CSV files|*.csv",
            FileName = $"movie-manager-media-quality-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            AddExtension = true,
            DefaultExt = ".csv"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var builder = new StringBuilder();
            builder.AppendLine("BestQuality,BalancedPick,Recommendation,RecommendationReason,QualityPerGB,PotentialSavingsBytes,Score,Quality,MediaKind,Title,FilePath,Container,Resolution,VideoCodec,AudioCodec,VideoStreams,AudioStreams,SubtitleStreams,AudioChannels,AudioLayout,AudioSampleRate,AudioBitrate,VideoBitrate,AudioTrackDetails,SubtitleTrackDetails,AudioStartOffset,SubtitleStartOffset,VideoProfile,PixelFormat,BitDepth,ColorPrimaries,ColorTransfer,DynamicRange,FrameRate,Bitrate,DurationSeconds,FileSizeBytes,SHA256,DuplicateGroup,DuplicateCount,AnalysisStatus,DeepCheckStatus,Notes");
            foreach (var row in _rows)
            {
                builder.AppendLine(string.Join(",",
                    Csv(row.IsRecommended.ToString()), Csv(row.IsBalancedRecommended.ToString()),
                    Csv(row.RecommendationLabel), Csv(row.RecommendationReason),
                    Csv(row.QualityPerGb.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    Csv(row.PotentialSavingsBytes.ToString()),
                    Csv(row.QualityScore.ToString()), Csv(row.QualityLabel),
                    Csv(row.MediaKind), Csv(row.Title), Csv(row.FilePath),
                    Csv(row.Container), Csv(row.Resolution), Csv(row.VideoCodec), Csv(row.AudioCodec),
                    Csv(row.VideoStreamCount.ToString()), Csv(row.AudioStreamCount.ToString()),
                    Csv(row.SubtitleStreamCount.ToString()), Csv(row.AudioChannels?.ToString() ?? ""),
                    Csv(row.AudioLayout), Csv(row.AudioSampleRate), Csv(row.AudioBitrate),
                    Csv(row.VideoBitrateDisplay), Csv(row.AudioTrackDetails), Csv(row.SubtitleTrackDetails),
                    Csv(row.AudioStartOffset), Csv(row.SubtitleStartOffset), Csv(row.VideoProfile), Csv(row.PixelFormat), Csv(row.BitDepth?.ToString() ?? ""),
                    Csv(row.ColorPrimaries), Csv(row.ColorTransfer), Csv(row.DynamicRange),
                    Csv(row.FrameRate), Csv(row.BitrateDisplay),
                    Csv(row.DurationSeconds?.ToString() ?? ""), Csv(row.FileSizeBytes.ToString()),
                    Csv(row.ExactHash), Csv(row.DuplicateGroup), Csv(row.DuplicateCount.ToString()),
                    Csv(row.AnalysisStatus), Csv(row.DeepCheckStatus), Csv(row.Notes)));
            }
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
