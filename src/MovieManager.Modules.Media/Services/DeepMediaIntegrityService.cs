using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Performs a full decode pass of video and audio streams. It never writes to the source file.
/// </summary>
public sealed class DeepMediaIntegrityService
{
    public async Task<DeepMediaIntegrityResult> CheckAsync(
        string filePath, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("A media file path is required.", nameof(filePath));
        if (!File.Exists(filePath))
            return new DeepMediaIntegrityResult(false, "Missing", "The media file does not exist.");

        Process? process = null;
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = ResolveFfmpegPath(),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            foreach (var arg in new[]
            {
                "-hide_banner", "-v", "error", "-xerror", "-err_detect", "explode",
                "-i", filePath, "-map", "0:v?", "-map", "0:a?", "-f", "null", "-"
            })
                start.ArgumentList.Add(arg);

            process = new Process { StartInfo = start };
            if (!process.Start())
                return new DeepMediaIntegrityResult(false, "Unavailable", "Could not start ffmpeg.");

            var outputTask = process.StandardOutput.ReadToEndAsync(ct);
            var errorTask = process.StandardError.ReadToEndAsync(ct);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout ?? TimeSpan.FromMinutes(10));

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
                return new DeepMediaIntegrityResult(false, "Timed out",
                    "Full decode exceeded the configured time limit. This is inconclusive, not proof of corruption.");
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
                throw;
            }

            var output = await outputTask;
            var error = await errorTask;
            if (process.ExitCode == 0)
                return new DeepMediaIntegrityResult(true, "Passed",
                    "FFmpeg decoded all mapped video/audio streams without reporting a fatal decode error.");

            var detail = string.IsNullOrWhiteSpace(error) ? output : error;
            if (detail.Length > 5000) detail = detail[..5000] + Environment.NewLine + "… diagnostic truncated …";
            return new DeepMediaIntegrityResult(false, "Failed",
                string.IsNullOrWhiteSpace(detail)
                    ? $"FFmpeg exited with code {process.ExitCode}."
                    : $"FFmpeg exited with code {process.ExitCode}: {detail.Trim()}");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new DeepMediaIntegrityResult(false, "Unavailable",
                "ffmpeg was not found. Install FFmpeg and add its bin folder to PATH.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new DeepMediaIntegrityResult(false, "Error", ex.Message);
        }
        finally { process?.Dispose(); }
    }

    private static string ResolveFfmpegPath()
    {
        var configured = Environment.GetEnvironmentVariable("MOVIEMANAGER_FFMPEG_PATH");
        return string.IsNullOrWhiteSpace(configured) ? "ffmpeg" : configured.Trim().Trim('"');
    }
}

public sealed record DeepMediaIntegrityResult(bool Succeeded, string Status, string Details);
