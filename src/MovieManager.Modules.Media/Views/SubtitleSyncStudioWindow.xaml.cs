using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class SubtitleSyncStudioWindow : Window
{
    private readonly Func<Task<double?>> _getCurrentPosition;
    private readonly double? _mediaDuration;
    private readonly SubtitleSyncEngine _engine = new();
    private readonly AudioSubtitleAlignmentService _audioAlignmentService = new();
    private readonly string _mediaPath;
    private readonly string? _externalSubtitlePath;
    private readonly int? _embeddedSubtitleStreamIndex;
    private CancellationTokenSource? _audioCancellation;
    private IReadOnlyList<SubtitleSyncAnchor>? _audioAnchors;
    private bool _populatingAnchors;

    public SubtitleSyncAnalysis? Analysis { get; private set; }
    public IReadOnlyList<SubtitleSyncAnchor> Anchors { get; private set; } = [];
    public bool ResetRequested { get; private set; }

    public SubtitleSyncStudioWindow(
        Func<Task<double?>> getCurrentPosition,
        double? mediaDuration,
        string mediaPath,
        string? externalSubtitlePath,
        int? embeddedSubtitleStreamIndex)
    {
        InitializeComponent();
        _getCurrentPosition = getCurrentPosition;
        _mediaDuration = mediaDuration;
        _mediaPath = mediaPath;
        _externalSubtitlePath = externalSubtitlePath;
        _embeddedSubtitleStreamIndex = embeddedSubtitleStreamIndex;
        AudioSourceText.Text = !string.IsNullOrWhiteSpace(externalSubtitlePath)
            ? $"Media: {Path.GetFileName(mediaPath)} · Subtitle: {Path.GetFileName(externalSubtitlePath)} · Audio and text remain on this computer."
            : $"Media: {Path.GetFileName(mediaPath)} · Subtitle: embedded stream {embeddedSubtitleStreamIndex?.ToString(CultureInfo.InvariantCulture) ?? "unknown"} · FFmpeg will extract this track locally.";
        Closed += (_, _) => _audioCancellation?.Cancel();
    }

    private async void Capture1_Click(object sender, RoutedEventArgs e) => await CaptureAsync(MediaTime1);
    private async void Capture2_Click(object sender, RoutedEventArgs e) => await CaptureAsync(MediaTime2);
    private async void Capture3_Click(object sender, RoutedEventArgs e) => await CaptureAsync(MediaTime3);

    private async Task CaptureAsync(System.Windows.Controls.TextBox target)
    {
        try
        {
            var position = await _getCurrentPosition();
            if (!position.HasValue || !double.IsFinite(position.Value))
                throw new InvalidOperationException("MPV could not provide the current playback position.");
            target.Text = FormatTimestamp(position.Value);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(this, ex.Message, "Capture video position",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Anchor_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_populatingAnchors) return;
        _audioAnchors = null;
        Analysis = null;
        if (ApplyButton is not null) ApplyButton.IsEnabled = false;
    }

    private static string? BrowseExecutable(Window owner, string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "Executable files (*.exe)|*.exe|All files (*.*)|*.*",
            CheckFileExists = true
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    private void BrowseFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        var path = BrowseExecutable(this, "Select FFmpeg executable");
        if (path is not null) FfmpegPathBox.Text = path;
    }

    private void BrowseWhisper_Click(object sender, RoutedEventArgs e)
    {
        var path = BrowseExecutable(this, "Select whisper.cpp CLI executable");
        if (path is not null) WhisperPathBox.Text = path;
    }

    private void BrowseModel_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select a local Whisper GGML model",
            Filter = "Whisper model files (*.bin)|*.bin|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
            WhisperModelPathBox.Text = dialog.FileName;
    }

    private async void RunAudioAlignment_Click(object sender, RoutedEventArgs e)
    {
        if (_audioCancellation is not null) return;
        _audioAnchors = null;
        Analysis = null;
        ApplyButton.IsEnabled = false;
        _audioCancellation = new CancellationTokenSource();
        RunAudioAlignmentButton.IsEnabled = false;
        CancelAudioButton.IsEnabled = true;
        AudioProgressText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Preparing local audio alignment…");
        try
        {
            var progress = new Progress<string>(message => AudioProgressText.Text = message);
            var result = await _audioAlignmentService.AnalyzeAsync(
                _mediaPath, _externalSubtitlePath, _embeddedSubtitleStreamIndex,
                FfmpegPathBox.Text.Trim(), WhisperPathBox.Text.Trim(),
                WhisperModelPathBox.Text.Trim(), _mediaDuration, progress, _audioCancellation.Token);

            _audioAnchors = result.Anchors;
            _populatingAnchors = true;
            try
            {
                var anchors = result.Anchors;
                SetAnchor(1, anchors[0]);
                if (anchors.Count >= 3)
                    SetAnchor(2, anchors[anchors.Count / 2]);
                else
                    SetAnchor(2, null);
                SetAnchor(3, anchors[^1]);
            }
            finally { _populatingAnchors = false; }

            ShowAnalysis(result.Analysis);
            ResultText.Text = result.Summary;
            DetailsText.Text =
                $"Matched {result.MatchedCueCount} of {result.TotalCueCount} subtitle cues against {result.SpeechSegmentCount} speech segments. " +
                $"Average text confidence: {result.AverageConfidence:P1}. " +
                $"Fit uses all {result.Anchors.Count} matches; three displayed anchors are representative only. " +
                "Review the result before applying.";
            AudioProgressText.Text = result.Analysis.IsValid
                ? "Speech matching finished. Review the fit, then choose Apply & Save."
                : "Speech matching finished, but the calculated fit is not safe to apply. Review anchors or use manual calibration.";
        }
        catch (OperationCanceledException)
        {
            AudioProgressText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Local speech recognition was cancelled.");
        }
        catch (Exception ex)
        {
            AudioProgressText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Audio alignment failed: ") + ex.Message;
            ResultText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("No automatic correction was applied.");
        }
        finally
        {
            _audioCancellation?.Dispose();
            _audioCancellation = null;
            RunAudioAlignmentButton.IsEnabled = true;
            CancelAudioButton.IsEnabled = false;
        }
    }

    private void CancelAudio_Click(object sender, RoutedEventArgs e) =>
        _audioCancellation?.Cancel();

    private void SetAnchor(int index, SubtitleSyncAnchor? anchor)
    {
        var subtitleBox = index switch { 1 => SubtitleTime1, 2 => SubtitleTime2, _ => SubtitleTime3 };
        var mediaBox = index switch { 1 => MediaTime1, 2 => MediaTime2, _ => MediaTime3 };
        subtitleBox.Text = anchor is null ? "" : FormatTimestamp(anchor.SubtitleSeconds);
        mediaBox.Text = anchor is null ? "" : FormatTimestamp(anchor.MediaSeconds);
    }

    private void Analyze_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _audioAnchors = null;
            var anchors = ReadAnchors();
            var analysis = _engine.Analyze(anchors, _mediaDuration);
            ShowAnalysis(analysis);
        }
        catch (Exception ex)
        {
            Analysis = null;
            ApplyButton.IsEnabled = false;
            ResultText.Text = ex.Message;
        }
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var anchors = _audioAnchors ?? ReadAnchors();
            var analysis = _engine.Analyze(anchors, _mediaDuration);
            ShowAnalysis(analysis);
            if (!analysis.IsValid) return;
            Anchors = anchors;
            Analysis = analysis;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            Analysis = null;
            ApplyButton.IsEnabled = false;
            ResultText.Text = ex.Message;
        }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        var answer = MovieManager.Localization.LocalizedMessageBox.Show(this,
            "Delete the saved calibration for this exact subtitle and restore normal subtitle speed and delay?",
            "Reset subtitle sync profile", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        ResetRequested = true;
        DialogResult = true;
    }

    private IReadOnlyList<SubtitleSyncAnchor> ReadAnchors()
    {
        var rows = new[]
        {
            (SubtitleTime1.Text, MediaTime1.Text, "Beginning"),
            (SubtitleTime2.Text, MediaTime2.Text, "Middle"),
            (SubtitleTime3.Text, MediaTime3.Text, "End")
        };
        var result = new List<SubtitleSyncAnchor>();
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.Item1) && string.IsNullOrWhiteSpace(row.Item2))
                continue;
            if (!TryParseTimestamp(row.Item1, out var subtitle) ||
                !TryParseTimestamp(row.Item2, out var media))
                throw new FormatException($"Enter valid subtitle and video timestamps for the {row.Item3.ToLowerInvariant()} anchor.");
            result.Add(new SubtitleSyncAnchor(subtitle, media, row.Item3));
        }
        if (result.Count < 2)
            throw new InvalidOperationException("At least two complete anchor rows are required.");
        return result;
    }

    private void ShowAnalysis(SubtitleSyncAnalysis analysis)
    {
        Analysis = analysis.IsValid ? analysis : null;
        ApplyButton.IsEnabled = analysis.IsValid;
        ResultText.Text = analysis.Summary;
        DetailsText.Text = analysis.IsValid
            ? $"{analysis.Details}  Mean error: {analysis.MeanAbsoluteErrorSeconds:0.000}s; max error: {analysis.MaximumErrorSeconds:0.000}s. This is a manual-anchor estimate, not automatic speech/audio recognition."
            : analysis.Details;
    }

    private static bool TryParseTimestamp(string? value, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        value = value.Trim();
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds))
            return double.IsFinite(seconds) && seconds >= 0;

        var normalized = value.Replace(',', '.');
        var parts = normalized.Split(':');
        if (parts.Length is not (2 or 3)) return false;
        var hour = parts.Length == 3 ? parts[0] : "0";
        var minute = parts.Length == 3 ? parts[1] : parts[0];
        var second = parts.Length == 3 ? parts[2] : parts[1];
        if (!int.TryParse(hour, NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) ||
            !int.TryParse(minute, NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ||
            !double.TryParse(second, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ||
            h < 0 || m is < 0 or > 59 || s is < 0 or >= 60)
            return false;
        seconds = h * 3600d + m * 60d + s;
        return true;
    }

    private static string FormatTimestamp(double seconds)
    {
        var value = TimeSpan.FromSeconds(seconds);
        return $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}.{value.Milliseconds:000}";
    }
}
