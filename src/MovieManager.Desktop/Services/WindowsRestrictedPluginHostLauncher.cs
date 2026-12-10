using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MovieManager.Desktop.Services;

/// <summary>
/// Starts only the inert PluginHost self-test inside an AppContainer, suspended until it has
/// been assigned to a restrictive Job Object. This is a sandbox plumbing smoke test, not a
/// plugin execution API. No plugin assembly path or arbitrary command is accepted.
/// </summary>
public sealed class WindowsRestrictedPluginHostLauncher
{
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint CreateSuspended = 0x00000004;
    private const uint CreateNoWindow = 0x08000000;
    private const nuint ProcThreadAttributeSecurityCapabilities = 0x00020009;

    public WindowsRestrictedHostLaunchResult LaunchInertSelfTest(
        string applicationBaseDirectory,
        WindowsAppContainerProfileResult profile,
        WindowsPluginJobPolicyResult jobPolicy)
    {
        if (!OperatingSystem.IsWindows())
            return WindowsRestrictedHostLaunchResult.Failed("Restricted PluginHost launch is available only on Windows.");

        if (profile is null || !profile.Success || string.IsNullOrWhiteSpace(profile.Sid))
            return WindowsRestrictedHostLaunchResult.Failed("A valid AppContainer profile is required.");

        if (jobPolicy is null || !jobPolicy.Success || jobPolicy.JobHandle is null || jobPolicy.JobHandle.IsInvalid)
            return WindowsRestrictedHostLaunchResult.Failed("A configured Job Object is required.");

        var hostDirectory = Path.GetFullPath(Path.Combine(applicationBaseDirectory, "PluginHost"));
        var hostPath = Path.GetFullPath(Path.Combine(hostDirectory, "MovieManager.PluginHost.exe"));
        if (!hostPath.StartsWith(hostDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(hostPath))
            return WindowsRestrictedHostLaunchResult.Failed("The dedicated PluginHost executable was not found in the expected folder.");

        IntPtr appContainerSid = IntPtr.Zero;
        IntPtr attributeList = IntPtr.Zero;
        IntPtr securityCapabilitiesBuffer = IntPtr.Zero;
        SafeWaitHandle? processHandle = null;
        SafeWaitHandle? threadHandle = null;
        var processInfo = new ProcessInformation();

        try
        {
            if (!NativeMethods.ConvertStringSidToSid(profile.Sid, out appContainerSid))
                return WindowsRestrictedHostLaunchResult.Failed(
                    $"The AppContainer SID is invalid (Win32 error {Marshal.GetLastWin32Error()}).");

            var securityCapabilities = new SecurityCapabilities
            {
                AppContainerSid = appContainerSid,
                Capabilities = IntPtr.Zero,
                CapabilityCount = 0,
                Reserved = 0
            };

            nuint attributeBytes = 0;
            _ = NativeMethods.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attributeBytes);
            if (attributeBytes == 0)
                return WindowsRestrictedHostLaunchResult.Failed(
                    $"Windows could not size the process attribute list (Win32 error {Marshal.GetLastWin32Error()}).");

            attributeList = Marshal.AllocHGlobal(checked((int)attributeBytes));
            if (!NativeMethods.InitializeProcThreadAttributeList(attributeList, 1, 0, ref attributeBytes))
                return WindowsRestrictedHostLaunchResult.Failed(
                    $"Windows could not initialize the process attribute list (Win32 error {Marshal.GetLastWin32Error()}).");

            securityCapabilitiesBuffer = Marshal.AllocHGlobal(Marshal.SizeOf<SecurityCapabilities>());
            Marshal.StructureToPtr(securityCapabilities, securityCapabilitiesBuffer, false);
            if (!NativeMethods.UpdateProcThreadAttribute(
                attributeList, 0, ProcThreadAttributeSecurityCapabilities,
                securityCapabilitiesBuffer, (nuint)Marshal.SizeOf<SecurityCapabilities>(),
                IntPtr.Zero, IntPtr.Zero))
                return WindowsRestrictedHostLaunchResult.Failed(
                    $"Windows could not apply AppContainer security capabilities (Win32 error {Marshal.GetLastWin32Error()}).");

            var startup = new StartupInfoEx
            {
                StartupInfo = new StartupInfo
                {
                    Cb = Marshal.SizeOf<StartupInfoEx>()
                },
                AttributeList = attributeList
            };

            var commandLine = new StringBuilder($"\"{hostPath}\" --self-test");
            if (!NativeMethods.CreateProcess(
                hostPath, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                ExtendedStartupInfoPresent | CreateSuspended | CreateNoWindow,
                IntPtr.Zero, hostDirectory, ref startup, out processInfo))
                return WindowsRestrictedHostLaunchResult.Failed(
                    $"Windows could not create the restricted PluginHost process (Win32 error {Marshal.GetLastWin32Error()}).");

            processHandle = new SafeWaitHandle(processInfo.Process, true);
            threadHandle = new SafeWaitHandle(processInfo.Thread, true);
            processInfo.Process = IntPtr.Zero;
            processInfo.Thread = IntPtr.Zero;

            // Critical ordering: the process remains suspended until Job Object assignment succeeds.
            if (!NativeMethods.AssignProcessToJobObject(jobPolicy.JobHandle, processHandle))
            {
                var error = Marshal.GetLastWin32Error();
                NativeMethods.TerminateProcess(processHandle, 0xE001);
                return WindowsRestrictedHostLaunchResult.Failed(
                    $"The suspended PluginHost could not be assigned to its Job Object (Win32 error {error}).");
            }

            if (NativeMethods.ResumeThread(threadHandle) == uint.MaxValue)
            {
                var error = Marshal.GetLastWin32Error();
                NativeMethods.TerminateProcess(processHandle, 0xE002);
                return WindowsRestrictedHostLaunchResult.Failed(
                    $"The restricted PluginHost thread could not be resumed (Win32 error {error}).");
            }

            var result = new WindowsRestrictedHostLaunchResult(
                true, processInfo.ProcessId, processHandle, jobPolicy, null,
                "Only the inert --self-test host was started. No plugin code was loaded.");
            processHandle = null;
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            if (processHandle is not null && !processHandle.IsInvalid)
                NativeMethods.TerminateProcess(processHandle, 0xE003);
            return WindowsRestrictedHostLaunchResult.Failed("Restricted host launch failed: " + ex.Message);
        }
        finally
        {
            threadHandle?.Dispose();
            processHandle?.Dispose();
            if (processInfo.Process != IntPtr.Zero) NativeMethods.CloseHandle(processInfo.Process);
            if (processInfo.Thread != IntPtr.Zero) NativeMethods.CloseHandle(processInfo.Thread);
            if (attributeList != IntPtr.Zero)
            {
                NativeMethods.DeleteProcThreadAttributeList(attributeList);
                Marshal.FreeHGlobal(attributeList);
            }
            if (securityCapabilitiesBuffer != IntPtr.Zero) Marshal.FreeHGlobal(securityCapabilitiesBuffer);
            if (appContainerSid != IntPtr.Zero) NativeMethods.LocalFree(appContainerSid);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityCapabilities
    {
        public IntPtr AppContainerSid;
        public IntPtr Capabilities;
        public uint CapabilityCount;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Cb;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public ushort ShowWindow, Reserved2;
        public IntPtr Reserved2Pointer;
        public IntPtr StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public IntPtr AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process;
        public IntPtr Thread;
        public uint ProcessId;
        public uint ThreadId;
    }

    private static class NativeMethods
    {
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ConvertStringSidToSid(string stringSid, out IntPtr sid);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool InitializeProcThreadAttributeList(
            IntPtr attributeList, int attributeCount, uint flags, ref nuint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool UpdateProcThreadAttribute(
            IntPtr attributeList, uint flags, nuint attribute, IntPtr value,
            nuint size, IntPtr previousValue, IntPtr returnSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern void DeleteProcThreadAttributeList(IntPtr attributeList);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateProcessW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CreateProcess(
            string applicationName, StringBuilder commandLine,
            IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles,
            uint creationFlags, IntPtr environment, string currentDirectory,
            ref StartupInfoEx startupInfo, out ProcessInformation processInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool AssignProcessToJobObject(SafeWaitHandle job, SafeWaitHandle process);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern uint ResumeThread(SafeWaitHandle thread);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool TerminateProcess(SafeWaitHandle process, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        internal static extern IntPtr LocalFree(IntPtr memory);
    }
}

public sealed class WindowsRestrictedHostLaunchResult : IDisposable
{
    internal WindowsRestrictedHostLaunchResult(
        bool success, uint processId, SafeWaitHandle? processHandle,
        WindowsPluginJobPolicyResult? jobPolicy, string? error, string message)
    {
        Success = success;
        ProcessId = processId;
        ProcessHandle = processHandle;
        JobPolicy = jobPolicy;
        Error = error;
        Message = message;
    }

    public bool Success { get; }
    public uint ProcessId { get; }
    public SafeWaitHandle? ProcessHandle { get; }
    public string? Error { get; }
    public string Message { get; }
    private WindowsPluginJobPolicyResult? JobPolicy { get; }

    public static WindowsRestrictedHostLaunchResult Failed(string error) =>
        new(false, 0, null, null, error, error);

    public void Dispose()
    {
        if (ProcessHandle is { IsInvalid: false, IsClosed: false })
        {
            // Closing the Job Object kills the contained process due to KILL_ON_JOB_CLOSE.
            JobPolicy?.Dispose();
        }
        ProcessHandle?.Dispose();
    }
}
