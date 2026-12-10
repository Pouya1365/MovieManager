using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace MovieManager.Modules.Media.Services;

public sealed class MpvIpcClient : IAsyncDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _requestId;
    private bool _disposed;

    private MpvIpcClient(string pipeName)
    {
        _pipe = new NamedPipeClientStream(
            serverName: ".",
            pipeName: pipeName,
            direction: PipeDirection.InOut,
            options: PipeOptions.Asynchronous);
    }

    public static async Task<MpvIpcClient> ConnectAsync(
        string pipeName,
        TimeSpan timeout,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
            throw new ArgumentException("An MPV IPC pipe name is required.", nameof(pipeName));
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout));

        var client = new MpvIpcClient(pipeName);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            await client._pipe.ConnectAsync(timeoutCts.Token).ConfigureAwait(false);

            if (!client._pipe.IsConnected)
                throw new IOException($"The MPV IPC pipe '{pipeName}' did not enter the connected state.");

            // Important: do not wrap an unconnected PipeStream. On Windows this can
            // surface as InvalidOperationException: "Pipe hasn't been connected yet."
            client._reader = new StreamReader(
                client._pipe, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false,
                bufferSize: 4096, leaveOpen: true);
            client._writer = new StreamWriter(
                client._pipe, new UTF8Encoding(false), bufferSize: 4096, leaveOpen: true)
            {
                AutoFlush = true
            };

            return client;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw new TimeoutException(
                $"Timed out after {timeout.TotalSeconds:0.#} seconds waiting for MPV to create IPC pipe '{pipeName}'.");
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<JsonElement?> CommandAsync(CancellationToken ct, params object[] command)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_pipe.IsConnected || _reader is null || _writer is null)
            throw new InvalidOperationException("MPV IPC is not connected. Start MPV and connect the named pipe before sending commands.");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var id = Interlocked.Increment(ref _requestId);
            var payload = JsonSerializer.Serialize(new { command, request_id = id });
            await _writer.WriteLineAsync(payload.AsMemory(), ct).ConfigureAwait(false);

            while (true)
            {
                var line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    throw new EndOfStreamException("MPV closed its IPC connection before replying.");

                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (!root.TryGetProperty("request_id", out var responseId) ||
                    responseId.ValueKind != JsonValueKind.Number ||
                    responseId.GetInt32() != id)
                {
                    // MPV also sends asynchronous event messages without request_id.
                    continue;
                }

                if (root.TryGetProperty("error", out var error) &&
                    !string.Equals(error.GetString(), "success", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"MPV command failed: {error.GetString()}");

                if (root.TryGetProperty("data", out var data))
                    return data.Clone();
                return null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<JsonElement?> GetPropertyAsync(string property, CancellationToken ct = default) =>
        CommandAsync(ct, "get_property", property);

    public Task SetPropertyAsync(string property, object value, CancellationToken ct = default) =>
        CommandAsync(ct, "set_property", property, value);

    public async Task<double?> GetNumberAsync(string property, CancellationToken ct = default)
    {
        var value = await CommandAsync(ct, "get_property", property);
        if (value is null || value.Value.ValueKind == JsonValueKind.Null) return null;
        return value.Value.ValueKind == JsonValueKind.Number && value.Value.TryGetDouble(out var number)
            ? number : null;
    }

    public async Task<bool?> GetBooleanAsync(string property, CancellationToken ct = default)
    {
        var value = await CommandAsync(ct, "get_property", property);
        return value?.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }

    public Task PauseAsync(CancellationToken ct = default) =>
        CommandAsync(ct, "cycle", "pause");

    public Task SeekAsync(double seconds, CancellationToken ct = default) =>
        CommandAsync(ct, "seek", seconds, "relative");

    public Task QuitAsync(CancellationToken ct = default) =>
        CommandAsync(ct, "quit");

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        try { _writer?.Dispose(); } catch { }
        try { _reader?.Dispose(); } catch { }
        await _pipe.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }
}
