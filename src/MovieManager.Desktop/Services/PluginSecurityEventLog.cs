using System.IO;
using System.Text.Json;

namespace MovieManager.Desktop.Services;

/// <summary>
/// Append-only, bounded local audit log for plugin security events. The caller must place the
/// directory under the user's protected application data and apply restrictive ACLs.
/// </summary>
public sealed class PluginSecurityEventLog
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private const long MaxLogBytes = 2 * 1024 * 1024;

    public PluginSecurityEventLog(string protectedApplicationDataDirectory)
    {
        var root = Path.GetFullPath(protectedApplicationDataDirectory);
        Directory.CreateDirectory(root);
        _path = Path.Combine(root, "plugin-security-events.jsonl");
    }

    public async Task AppendAsync(string eventCode, string pluginId, string outcome,
        string? detail = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(eventCode) || eventCode.Length > 64 ||
            string.IsNullOrWhiteSpace(pluginId) || pluginId.Length > 256 ||
            string.IsNullOrWhiteSpace(outcome) || outcome.Length > 32)
            throw new ArgumentException("Security event fields are invalid.");

        var entry = new PluginSecurityEvent(
            DateTimeOffset.UtcNow, eventCode, pluginId, outcome,
            detail is null ? null : detail[..Math.Min(detail.Length, 512)]);
        var line = JsonSerializer.Serialize(entry) + Environment.NewLine;
        var bytes = System.Text.Encoding.UTF8.GetByteCount(line);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = File.Exists(_path) ? new FileInfo(_path).Length : 0;
            if (current + bytes > MaxLogBytes)
                throw new IOException("Plugin security event log reached its 2 MiB limit; rotate or archive it before writing.");
            await File.AppendAllTextAsync(_path, line, System.Text.Encoding.UTF8, cancellationToken)
                .ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}

public sealed record PluginSecurityEvent(
    DateTimeOffset TimestampUtc, string EventCode, string PluginId, string Outcome, string? Detail);
