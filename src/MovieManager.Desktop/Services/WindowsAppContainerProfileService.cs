using System.Runtime.InteropServices;

namespace MovieManager.Desktop.Services;

/// <summary>
/// Creates or derives a per-plugin AppContainer profile with no capabilities granted.
/// This provisions an identity only; it does not launch a process or claim that the
/// filesystem, IPC, resource, or network policies are ready.
/// </summary>
public sealed class WindowsAppContainerProfileService
{
    public WindowsAppContainerProfileResult EnsureProfile(string pluginId)
    {
        if (!OperatingSystem.IsWindows())
            return WindowsAppContainerProfileResult.Failed("AppContainer profiles are available only on Windows.");

        if (string.IsNullOrWhiteSpace(pluginId) || pluginId.Length > 256)
            return WindowsAppContainerProfileResult.Failed("Plugin identifier is invalid.");

        var profileName = BuildProfileName(pluginId);
        var hr = NativeMethods.CreateAppContainerProfile(
            profileName, "MovieManager plugin: " + pluginId,
            "Restricted identity for a MovieManager plugin. No capabilities are granted.",
            IntPtr.Zero, 0, out var sid);

        if (hr == HResultAlreadyExists)
        {
            hr = NativeMethods.DeriveAppContainerSidFromAppContainerName(profileName, out sid);
        }

        if (hr < 0 || sid == IntPtr.Zero)
            return WindowsAppContainerProfileResult.Failed(
                $"Windows could not create or derive the AppContainer profile (HRESULT 0x{hr:X8}).");

        try
        {
            if (!NativeMethods.ConvertSidToStringSid(sid, out var sidText))
                return WindowsAppContainerProfileResult.Failed(
                    $"Windows could not convert the AppContainer SID (Win32 error {Marshal.GetLastWin32Error()}).");

            try
            {
                return new WindowsAppContainerProfileResult(
                    true, profileName, Marshal.PtrToStringUni(sidText) ?? string.Empty,
                    "AppContainer identity provisioned with zero optional capabilities. Process launch remains disabled.");
            }
            finally
            {
                NativeMethods.LocalFree(sidText);
            }
        }
        finally
        {
            NativeMethods.FreeSid(sid);
        }
    }

    private static string BuildProfileName(string pluginId)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(pluginId.Trim()));
        return "MovieManager.Plugin." + Convert.ToHexString(hash.AsSpan(0, 16));
    }

    private const int HResultAlreadyExists = unchecked((int)0x800700B7);

    private static class NativeMethods
    {
        [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern int CreateAppContainerProfile(
            string appContainerName, string displayName, string description,
            IntPtr capabilities, uint capabilityCount, out IntPtr appContainerSid);

        [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern int DeriveAppContainerSidFromAppContainerName(
            string appContainerName, out IntPtr appContainerSid);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ConvertSidToStringSid(IntPtr sid, out IntPtr stringSid);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        internal static extern IntPtr FreeSid(IntPtr sid);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        internal static extern IntPtr LocalFree(IntPtr memory);
    }
}

public sealed record WindowsAppContainerProfileResult(
    bool Success,
    string ProfileName,
    string Sid,
    string Message)
{
    public static WindowsAppContainerProfileResult Failed(string message) =>
        new(false, string.Empty, string.Empty, message);
}
