using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MovieManager.Modules.Media.Services;

public sealed record SceneImageMatch(string ThumbnailPath, double PositionSeconds, double SimilarityPercent);

/// <summary>Indexes periodic video frames with a perceptual difference hash and ranks them against a reference image.</summary>
public sealed class SceneImageSearchService
{
    public async Task<IReadOnlyList<SceneImageMatch>> SearchAsync(
        string videoPath, string referenceImagePath, string ffmpegPath, int intervalSeconds = 15,
        int maxResults = 30, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(videoPath)) throw new FileNotFoundException("The selected video file does not exist.", videoPath);
        if (!File.Exists(referenceImagePath)) throw new FileNotFoundException("The reference image does not exist.", referenceImagePath);
        if (intervalSeconds is < 3 or > 600) throw new ArgumentOutOfRangeException(nameof(intervalSeconds));
        if (string.IsNullOrWhiteSpace(ffmpegPath)) ffmpegPath = "ffmpeg";

        var referenceHash = await Task.Run(() => ComputeDifferenceHash(referenceImagePath), cancellationToken);
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MovieManager", "SceneSearch", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var pattern = Path.Combine(folder, "frame-%06d.jpg");
        var start = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-i", videoPath,
                     "-vf", $"fps=1/{intervalSeconds},scale=256:144:force_original_aspect_ratio=decrease,pad=256:144:(ow-iw)/2:(oh-ih)/2",
                     "-q:v", "4", "-y", pattern }) start.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        try
        {
            if (!process.Start()) throw new InvalidOperationException("FFmpeg could not be started.");
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            var error = await stderrTask;
            _ = await stdoutTask;
            if (process.ExitCode != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "FFmpeg failed to extract video frames." : error.Trim());
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            throw;
        }

        var matches = new List<SceneImageMatch>();
        var files = Directory.EnumerateFiles(folder, "frame-*.jpg").OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        for (var i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hash = await Task.Run(() => ComputeDifferenceHash(files[i]), cancellationToken);
            var distance = System.Numerics.BitOperations.PopCount(hash ^ referenceHash);
            var similarity = (64 - distance) / 64d * 100d;
            matches.Add(new SceneImageMatch(files[i], i * (double)intervalSeconds, Math.Round(similarity, 1)));
        }

        return matches.OrderByDescending(x => x.SimilarityPercent)
            .ThenBy(x => x.PositionSeconds).Take(Math.Clamp(maxResults, 1, 200)).ToList();
    }

    private static ulong ComputeDifferenceHash(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var source = decoder.Frames[0];
        var scaled = new TransformedBitmap(source, new ScaleTransform(9d / source.PixelWidth, 8d / source.PixelHeight));
        var gray = new FormatConvertedBitmap(scaled, PixelFormats.Gray8, null, 0);
        var pixels = new byte[9 * 8];
        gray.CopyPixels(pixels, 9, 0);
        ulong hash = 0;
        var bit = 0;
        for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++, bit++)
                if (pixels[y * 9 + x] > pixels[y * 9 + x + 1]) hash |= 1UL << bit;
        return hash;
    }
}
