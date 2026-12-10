using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class MediaQualityComparisonWindow : Window
{
    public MediaQualityComparisonWindow(MediaQualityRow first, MediaQualityRow second)
    {
        InitializeComponent();
        FirstTitleText.Text = $"{first.Title} · {first.QualityScore}/100 · {first.QualityLabel}";
        SecondTitleText.Text = $"{second.Title} · {second.QualityScore}/100 · {second.QualityLabel}";
        FirstPathText.Text = first.FilePath;
        SecondPathText.Text = second.FilePath;
        ComparisonGrid.ItemsSource = BuildRows(first, second);
    }

    private static IReadOnlyList<MediaQualityComparisonItem> BuildRows(MediaQualityRow a, MediaQualityRow b)
    {
        var rows = new List<MediaQualityComparisonItem>();
        Add("Estimated quality score", $"{a.QualityScore}/100 ({a.QualityLabel})", $"{b.QualityScore}/100 ({b.QualityLabel})",
            a.QualityScore == b.QualityScore ? "Same heuristic score" : a.QualityScore > b.QualityScore ? "A scores higher" : "B scores higher");
        Add("Resolution", a.Resolution, b.Resolution, CompareResolution(a.Resolution, b.Resolution));
        Add("Dynamic range", a.DynamicRange, b.DynamicRange, "Check display and playback compatibility");
        Add("Bit depth / pixel format", Join(BitDepthLabel(a.BitDepth), a.PixelFormat), Join(BitDepthLabel(b.BitDepth), b.PixelFormat), "Higher bit depth is not by itself proof of better source quality");
        Add("Video codec / profile", Join(a.VideoCodec, a.VideoProfile), Join(b.VideoCodec, b.VideoProfile), "Codec efficiency depends on encoder settings and source");
        Add("Frame rate", a.FrameRate, b.FrameRate, "Different frame rates may be intentional editions");
        Add("Video bitrate", a.VideoBitrateDisplay, b.VideoBitrateDisplay, "Higher bitrate is not always higher visual quality");
        Add("Container bitrate", a.BitrateDisplay, b.BitrateDisplay, "Includes container streams and overhead");
        Add("Audio codec", a.AudioCodec, b.AudioCodec, "Compare the individual audio tracks below");
        Add("Audio channels", Join(a.AudioChannels?.ToString(), a.AudioLayout), Join(b.AudioChannels?.ToString(), b.AudioLayout), "Channel count does not establish mastering quality");
        Add("Audio sample rate / bitrate", Join(a.AudioSampleRate, a.AudioBitrate), Join(b.AudioSampleRate, b.AudioBitrate), "Higher values do not guarantee a better mix");
        Add("Audio tracks", a.AudioTrackDetails, b.AudioTrackDetails, "Check language, codec, default and channel layout");
        Add("Subtitle tracks", a.SubtitleTrackDetails, b.SubtitleTrackDetails, "Check language, forced and default flags");
        Add("Container", a.Container, b.Container, "Container choice is mainly a compatibility consideration");
        Add("Duration", FormatDuration(a.DurationSeconds), FormatDuration(b.DurationSeconds), "Different cuts may have different runtimes");
        Add("File size", a.SizeDisplay, b.SizeDisplay, CompareSize(a.FileSizeBytes, b.FileSizeBytes));
        Add("Quality per GB", a.QualityPerGbDisplay, b.QualityPerGbDisplay, "Storage-efficiency indicator based on the heuristic score");
        Add("Recommendation", a.RecommendationLabel, b.RecommendationLabel, "Advisory only; review edition and language preferences");
        Add("Integrity check", a.DeepCheckStatus, b.DeepCheckStatus, "Run a deep decode check before archiving a preferred copy");
        Add("Analysis notes", a.Notes, b.Notes, "Review warnings before choosing");
        return rows;

        void Add(string attribute, string? first, string? second, string note) => rows.Add(new MediaQualityComparisonItem
        { Attribute = attribute, FirstValue = Empty(first), SecondValue = Empty(second), Note = note });
    }

    private static string Empty(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
    private static string Join(params string?[] values) => string.Join(" · ", values.Where(x => !string.IsNullOrWhiteSpace(x)));
    private static string FormatDuration(int? seconds) => seconds is null ? "—" : TimeSpan.FromSeconds(seconds.Value).ToString(seconds.Value >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
    private static string? BitDepthLabel(int? bitDepth) => bitDepth.HasValue ? $"{bitDepth.Value}-bit" : null;
    private static string CompareSize(long a, long b) => a == b ? "Same size" : a < b ? "A uses less storage" : "B uses less storage";

    private static string CompareResolution(string a, string b)
    {
        static long Pixels(string value)
        {
            var parts = value.Split('×', 'x', 'X');
            return parts.Length == 2 && long.TryParse(parts[0], out var w) && long.TryParse(parts[1], out var h) ? w * h : 0;
        }
        var pa = Pixels(a); var pb = Pixels(b);
        return pa == 0 || pb == 0 ? "Resolution metadata unavailable" : pa == pb ? "Same pixel count" : pa > pb ? "A has more pixels" : "B has more pixels";
    }
}
