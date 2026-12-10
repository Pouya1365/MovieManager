using System.Windows;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>Desktop registers optional cross-module operations; never run before a successful save.</summary>
public static class MoviePostSaveActions
{
    public static Func<int, bool, Task>? AnalyzeMovieAsync { get; set; }
    public static Func<int, IReadOnlyList<string>, Task>? CaptureBaselinesAsync { get; set; }

    public static async Task RunAnalysisAsync(int movieId, bool onlyIfMissing = false)
    {
        try
        {
            if (AnalyzeMovieAsync is { } analyze) await analyze(movieId, onlyIfMissing);
        }
        catch (Exception ex)
        {
            MessageBox.Show("فیلم ذخیره شد، اما تحلیل خودکار Cinema DNA با Ollama انجام نشد:\n" + ex.Message,
                "Cinema DNA", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public static async Task RunBaselinesAsync(int movieId, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        try
        {
            if (CaptureBaselinesAsync is { } capture) await capture(movieId, paths);
        }
        catch (Exception ex)
        {
            MessageBox.Show("فیلم و مسیر فایل ذخیره شدند، اما ثبت خودکار Baseline کامل نشد:\n" + ex.Message,
                "Digital Preservation", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
