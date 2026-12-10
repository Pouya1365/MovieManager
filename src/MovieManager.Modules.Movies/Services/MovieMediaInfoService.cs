using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace MovieManager.Modules.Movies.Services;

/// <summary>Uses the optional MediaInfo CLI. No bundled binaries or network downloads.</summary>
public sealed class MovieMediaInfoService
{
    public sealed record TechnicalResult(
        string? VideoFormat, string? ContainerFormat, string? ColorRange,
        string? AudioProfile, string? AudioSampleRate, string? SubtitleLanguage,
        string? HdrFormat, string? DolbyVisionProfile, string? VideoProfile,
        string? BitDepth, string? ChromaSubsampling, string? ColorPrimaries,
        string? TransferCharacteristics, string? FrameRate, string? VideoBitrate,
        string? OverallBitrate, string? AudioFormat, string? AudioChannels,
        string? AudioBitrate, string? SubtitleFormat, string? ChapterCount,
        string? MaxCll, string? MaxFall, string? EncoderLibrary, string Json)
    {
        public string Summary => "HDR: " + (HdrFormat ?? "نامشخص") +
            " · عمق رنگ: " + (BitDepth ?? "نامشخص") + " بیت" +
            " · رنگ: " + (ColorPrimaries ?? "نامشخص") +
            " · صدا: " + (AudioFormat ?? "نامشخص") +
            " · کانال: " + (AudioChannels ?? "نامشخص");
    }

    public async Task<TechnicalResult> PreviewAsync(string path, string executable = "mediainfo",
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("فایل فیلم برای MediaInfo پیدا نشد.", path);
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        process.StartInfo.ArgumentList.Add("--Output=JSON");
        process.StartInfo.ArgumentList.Add(Path.GetFullPath(path));
        try { if (!process.Start()) throw new InvalidOperationException("اجرای MediaInfo ناموفق بود."); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new FileNotFoundException("MediaInfo CLI پیدا نشد. mediainfo.exe را نصب یا انتخاب کن.", executable, ex);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(55));
        try
        {
            // Read both pipes concurrently to avoid blocking if either buffer fills.
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            var json = await output;
            var stderr = await error;
            if (process.ExitCode != 0)
                throw new InvalidDataException("MediaInfo نتوانست فایل را بخواند: " + stderr.Trim());
            if (string.IsNullOrWhiteSpace(json) || json.Length > 4_000_000)
                throw new InvalidDataException("گزارش MediaInfo خالی یا بیش از حد بزرگ است.");
            return ParseReport(json);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("زمان بررسی فایل توسط MediaInfo تمام شد.");
        }
    }

    public static TechnicalResult ParseReport(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("media", out var media) ||
            !media.TryGetProperty("track", out var tracks) || tracks.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("گزارش MediaInfo فاقد فهرست ترک‌هاست.");
        JsonElement general = default, video = default, audio = default, subtitle = default;
        foreach (var item in tracks.EnumerateArray())
        {
            switch (Field(item, "@type")?.ToLowerInvariant())
            {
                case "general": if (general.ValueKind == JsonValueKind.Undefined) general = item; break;
                case "video": if (video.ValueKind == JsonValueKind.Undefined) video = item; break;
                case "audio": if (audio.ValueKind == JsonValueKind.Undefined) audio = item; break;
                case "text": if (subtitle.ValueKind == JsonValueKind.Undefined) subtitle = item; break;
            }
        }
        if (video.ValueKind == JsonValueKind.Undefined && audio.ValueKind == JsonValueKind.Undefined)
            throw new InvalidDataException("در گزارش MediaInfo ترک تصویری یا صوتی شناسایی نشد.");
        var hdr = Field(video, "HDR_Format_Commercial", "HDR_Format", "HDR_Format/String");
        string? hdrChoice = null;
        if (hdr is not null)
        {
            var dolby = hdr.Contains("Dolby Vision", StringComparison.OrdinalIgnoreCase);
            var hdr10Plus = hdr.Contains("HDR10+", StringComparison.OrdinalIgnoreCase) ||
                            hdr.Contains("2094-40", StringComparison.OrdinalIgnoreCase);
            var hdr10 = hdr.Contains("HDR10", StringComparison.OrdinalIgnoreCase) ||
                        hdr.Contains("SMPTE ST 2086", StringComparison.OrdinalIgnoreCase);
            var hlg = hdr.Contains("HLG", StringComparison.OrdinalIgnoreCase);
            hdrChoice = dolby && hdr10Plus ? "Dolby Vision + HDR10+" :
                        dolby && hdr10 ? "Dolby Vision + HDR10" :
                        dolby ? "Dolby Vision" : hdr10Plus ? "HDR10+" :
                        hdr10 ? "HDR10" : hlg ? "HLG" : hdr;
        }
        var format = Field(audio, "Format_Commercial", "Format");
        var channels = Field(audio, "ChannelLayout", "Channels");
        if (channels == "8") channels = "7.1";
        if (channels == "6") channels = "5.1";
        if (channels == "2") channels = "2.0";
        if (channels == "1") channels = "1.0";
        return new TechnicalResult(
            Field(video, "Format"), Field(general, "Format"),
            Field(video, "colour_range", "ColorRange"),
            Field(audio, "Format_Profile"), Field(audio, "SamplingRate"),
            Field(subtitle, "Language"),
            hdrChoice, Field(video, "HDR_Format_Profile"), Field(video, "Format_Profile"),
            Field(video, "BitDepth"), Field(video, "ChromaSubsampling"),
            Field(video, "colour_primaries", "ColorPrimaries"),
            Field(video, "transfer_characteristics", "TransferCharacteristics"),
            Field(video, "FrameRate"), Field(video, "BitRate"),
            Field(general, "OverallBitRate"), format, channels,
            Field(audio, "BitRate"), Field(subtitle, "Format"),
            Field(general, "ChaptersCount", "ChapterCount"),
            Field(video, "MaxCLL", "MaximumContentLightLevel"),
            Field(video, "MaxFALL", "MaximumFrameAverageLightLevel"),
            Field(video, "Encoded_Library_Name", "Encoded_Library", "WritingLibrary"), json);
    }

    private static string? Field(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var value)) continue;
            var s = value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
        }
        return null;
    }
}
