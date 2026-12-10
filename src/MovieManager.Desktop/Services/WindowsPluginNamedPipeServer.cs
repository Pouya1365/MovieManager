using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MovieManager.Desktop.Services;

/// <summary>
/// Local-only, AppContainer-SID ACL'd named-pipe transport. The caller must supply a fresh
/// per-launch 256-bit key through a separate protected bootstrap channel. This class rejects
/// remote clients and processes one bounded authenticated frame per connection.
/// </summary>
public sealed class WindowsPluginNamedPipeServer : IDisposable
{
    private const uint PipeAccessDuplex = 0x00000003;
    private const uint FileFlagFirstPipeInstance = 0x00080000;
    private const uint PipeTypeByte = 0x00000000;
    private const uint PipeReadModeByte = 0x00000000;
    private const uint PipeWait = 0x00000000;
    private const uint PipeRejectRemoteClients = 0x00000008;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint SecurityDescriptorRevision = 1;
    private const uint SddlRevision1 = 1;
    private const uint DaclSecurityInformation = 0x00000004;

    private readonly string _pipeName;
    private readonly byte[] _sessionKey;
    private readonly string _appContainerSid;
    private readonly PluginIpcReplayGuard _replayGuard;
    private bool _disposed;

    public WindowsPluginNamedPipeServer(string pipeName, string appContainerSid, string sessionId, ReadOnlySpan<byte> sessionKey)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Plugin IPC is supported only on Windows.");
        if (string.IsNullOrWhiteSpace(pipeName) || pipeName.Length > 80 ||
            pipeName.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
            throw new ArgumentException("Pipe name must contain only ASCII letters, digits and hyphens.", nameof(pipeName));
        if (!System.Text.RegularExpressions.Regex.IsMatch(appContainerSid ?? string.Empty, @"^S-1-(?:[0-9]+-)*[0-9]+$"))
            throw new ArgumentException("AppContainer SID is invalid.", nameof(appContainerSid));
        if (sessionKey.Length < 32)
            throw new ArgumentException("A 256-bit session key is required.", nameof(sessionKey));

        _pipeName = pipeName;
        _appContainerSid = appContainerSid;
        _replayGuard = new PluginIpcReplayGuard(sessionId);
        _sessionKey = sessionKey.ToArray();
    }

    public async Task<PluginIpcEnvelope?> ReceiveOneAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(2))
            throw new ArgumentOutOfRangeException(nameof(timeout));

        using var pipe = CreateServerPipe();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await Task.Run(() => Connect(pipe), timeoutCts.Token).ConfigureAwait(false);
            var header = new byte[4];
            await ReadExactAsync(pipe, header, timeoutCts.Token).ConfigureAwait(false);
            var length = BitConverter.ToInt32(header, 0);
            if (length is < 1 or > 96 * 1024)
                throw new InvalidDataException("IPC frame length is invalid.");
            var body = new byte[length];
            await ReadExactAsync(pipe, body, timeoutCts.Token).ConfigureAwait(false);
            var envelope = System.Text.Json.JsonSerializer.Deserialize<PluginIpcEnvelope>(body);
            if (!PluginIpcProtocol.TryVerify(envelope, _sessionKey, out _))
                throw new CryptographicException("IPC authentication failed.");
            if (!_replayGuard.TryAccept(envelope!))
                throw new CryptographicException("IPC replay or session mismatch detected.");
            return envelope;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private SafeFileHandle CreateServerPipe()
    {
        var sddl = $"D:P(A;;GA;;;SY)(A;;GA;;;OW)(A;;GRGW;;;{_appContainerSid})";
        if (!NativeMethods.ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, SddlRevision1, out var descriptor, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create named-pipe security descriptor.");
        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = descriptor,
                InheritHandle = false
            };
            var handle = NativeMethods.CreateNamedPipe(
                @"\\.\pipe\" + _pipeName,
                PipeAccessDuplex | FileFlagFirstPipeInstance,
                PipeTypeByte | PipeReadModeByte | PipeWait | PipeRejectRemoteClients,
                1, 96 * 1024, 96 * 1024, 0, ref attributes);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error, "Could not create the local plugin IPC pipe.");
            }
            return handle;
        }
        finally { NativeMethods.LocalFree(descriptor); }
    }

    private static void Connect(SafeFileHandle pipe)
    {
        if (!NativeMethods.ConnectNamedPipe(pipe, IntPtr.Zero))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != 535) // ERROR_PIPE_CONNECTED
                throw new Win32Exception(error, "Named-pipe client connection failed.");
        }
    }

    private static async Task ReadExactAsync(SafeFileHandle handle, byte[] buffer, CancellationToken token)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await Task.Run(() =>
            {
                if (!NativeMethods.ReadFile(handle, buffer, buffer.Length, out var count, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Named-pipe read failed.");
                return (int)count;
            }, token).ConfigureAwait(false);
            if (read <= 0) throw new EndOfStreamException("IPC client closed the pipe.");
            offset += read;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CryptographicOperations.ZeroMemory(_sessionKey);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool InheritHandle;
    }

    private static class NativeMethods
    {
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(
            string sddl, uint revision, out IntPtr descriptor, out uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateNamedPipeW")]
        internal static extern SafeFileHandle CreateNamedPipe(
            string name, uint openMode, uint pipeMode, uint maxInstances,
            uint outBufferSize, uint inBufferSize, uint defaultTimeout, ref SecurityAttributes securityAttributes);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ConnectNamedPipe(SafeFileHandle pipe, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ReadFile(
            SafeFileHandle file, [Out] byte[] buffer, int bytesToRead, out uint bytesRead, IntPtr overlapped);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        internal static extern IntPtr LocalFree(IntPtr memory);
    }
}
