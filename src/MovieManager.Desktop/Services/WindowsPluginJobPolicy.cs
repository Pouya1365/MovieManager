using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MovieManager.Desktop.Services;

/// <summary>
/// Builds a restrictive Windows Job Object policy for a future suspended PluginHost process.
/// This class deliberately does not start or attach a process. The launcher must create the
/// host suspended, assign it to the job, apply AppContainer security capabilities, and only
/// then resume it. Until that complete path is implemented and tested, plugin execution stays
/// disabled by PluginRuntimeGuard.
/// </summary>
public sealed class WindowsPluginJobPolicy
{
    public WindowsPluginJobPolicyResult Create(uint memoryLimitMegabytes = 256)
    {
        if (!OperatingSystem.IsWindows())
            return WindowsPluginJobPolicyResult.Failed("Windows Job Objects are available only on Windows.");

        if (memoryLimitMegabytes is < 32 or > 4096)
            return WindowsPluginJobPolicyResult.Failed("Plugin memory limit must be between 32 and 4096 MB.");

        var job = NativeMethods.CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            job.Dispose();
            return WindowsPluginJobPolicyResult.Failed(
                $"Windows could not create the plugin Job Object (Win32 error {error}).");
        }

        try
        {
            var info = new JobObjectExtendedLimitInformation
            {
                BasicLimitInformation = new JobObjectBasicLimitInformation
                {
                    LimitFlags = JobObjectLimitKillOnJobClose |
                                 JobObjectLimitProcessMemory |
                                 JobObjectLimitActiveProcess,
                    ActiveProcessLimit = 1
                },
                ProcessMemoryLimit = (UIntPtr)((ulong)memoryLimitMegabytes * 1024UL * 1024UL)
            };

            var size = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, buffer, false);
                if (!NativeMethods.SetInformationJobObject(
                    job, JobObjectExtendedLimitInformationClass, buffer, (uint)size))
                {
                    var error = Marshal.GetLastWin32Error();
                    job.Dispose();
                    return WindowsPluginJobPolicyResult.Failed(
                        $"Windows could not apply plugin resource limits (Win32 error {error}).");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            return new WindowsPluginJobPolicyResult(
                true, memoryLimitMegabytes, 1, job,
                "Restrictive Job Object policy created. It is not attached to a process; plugin execution remains disabled.");
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    private const uint JobObjectExtendedLimitInformationClass = 9;
    private const uint JobObjectLimitActiveProcess = 0x00000008;
    private const uint JobObjectLimitProcessMemory = 0x00000100;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern SafeWaitHandle CreateJobObject(IntPtr jobAttributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetInformationJobObject(
            SafeWaitHandle job, uint informationClass, IntPtr information, uint informationLength);
    }
}

public sealed class WindowsPluginJobPolicyResult : IDisposable
{
    internal WindowsPluginJobPolicyResult(
        bool success, uint memoryLimitMegabytes, uint maxProcesses,
        SafeWaitHandle? jobHandle, string message)
    {
        Success = success;
        MemoryLimitMegabytes = memoryLimitMegabytes;
        MaxProcesses = maxProcesses;
        JobHandle = jobHandle;
        Message = message;
    }

    public bool Success { get; }
    public uint MemoryLimitMegabytes { get; }
    public uint MaxProcesses { get; }
    public SafeWaitHandle? JobHandle { get; }
    public string Message { get; }

    public static WindowsPluginJobPolicyResult Failed(string message) =>
        new(false, 0, 0, null, message);

    public void Dispose() => JobHandle?.Dispose();
}
