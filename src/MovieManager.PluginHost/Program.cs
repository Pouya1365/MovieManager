using System.Security.Cryptography;
using System.Text.Json;

namespace MovieManager.PluginHost;

/// <summary>
/// Deliberately inert bootstrap for the future OS-isolated plugin process.
/// It does not load assemblies, deserialize executable plugin types, or expose host capabilities.
/// </summary>
internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitDenied = 20;
    private const int ExitInvalidArguments = 21;

    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            WriteStatus("platform_unsupported", "PluginHost is supported only on Windows.");
            return ExitDenied;
        }

        if (args.Length == 1 && string.Equals(args[0], "--self-test", StringComparison.Ordinal))
        {
            WriteStatus("inert_host_ready", "Host bootstrap is available; plugin execution is intentionally disabled.");
            return ExitOk;
        }

        // Fail closed: no plugin path, assembly name, reflection or arbitrary command is accepted.
        WriteStatus("execution_denied", "No authenticated AppContainer launch context was supplied. Plugin execution is disabled.");
        return args.Length == 0 ? ExitDenied : ExitInvalidArguments;
    }

    private static void WriteStatus(string code, string message)
    {
        var payload = JsonSerializer.Serialize(new HostStatus(
            ProtocolVersion: 1,
            Code: code,
            Message: message,
            ProcessId: Environment.ProcessId,
            TimestampUtc: DateTimeOffset.UtcNow));
        Console.WriteLine(payload);
    }

    private sealed record HostStatus(
        int ProtocolVersion,
        string Code,
        string Message,
        int ProcessId,
        DateTimeOffset TimestampUtc);
}
