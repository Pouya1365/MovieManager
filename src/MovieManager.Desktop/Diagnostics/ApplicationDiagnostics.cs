using System.IO;
using System.Text;

namespace MovieManager.Desktop.Diagnostics;

/// <summary>
/// Small dependency-free rolling application log for startup and fatal-error diagnostics.
/// </summary>
public static class ApplicationDiagnostics
{
    private static readonly object Gate = new();
    private const long MaxLogBytes = 2 * 1024 * 1024;
    private static string LogDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MovieManager", "Logs");

    public static string CurrentLogPath =>
        Path.Combine(LogDirectory, $"movie-manager-{DateTime.Now:yyyyMMdd}.log");

    public static void Information(string message) => Write("INFO", message);
    public static void Warning(string message) => Write("WARN", message);
    public static void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception is null ? message : message + Environment.NewLine + exception);

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(LogDirectory);
                var path = CurrentLogPath;
                if (File.Exists(path) && new FileInfo(path).Length > MaxLogBytes)
                {
                    var previous = path + ".1";
                    if (File.Exists(previous)) File.Delete(previous);
                    File.Move(path, previous);
                }

                var line = $"{DateTimeOffset.Now:O} [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(path, line, new UTF8Encoding(false));
            }
        }
        catch
        {
            // Logging must never crash or prevent the application from starting.
        }
    }
}
