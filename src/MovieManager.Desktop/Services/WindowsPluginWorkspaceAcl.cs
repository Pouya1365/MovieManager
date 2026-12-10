using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MovieManager.Desktop.Services;

/// <summary>
/// Creates a private per-plugin workspace and applies a protected DACL that grants the
/// AppContainer SID only the requested workspace access. This does not grant access to the
/// application database, profile, or installation directory.
/// </summary>
public sealed class WindowsPluginWorkspaceAcl
{
    public WindowsPluginWorkspaceResult Create(
        string localDataRoot,
        string pluginId,
        string appContainerSid)
    {
        if (!OperatingSystem.IsWindows())
            return WindowsPluginWorkspaceResult.Failed("Plugin workspaces with AppContainer ACLs require Windows.");

        if (string.IsNullOrWhiteSpace(pluginId) || pluginId.Length > 256 ||
            string.IsNullOrWhiteSpace(appContainerSid) ||
            !System.Text.RegularExpressions.Regex.IsMatch(appContainerSid, @"^S-1-(?:[0-9]+-)*[0-9]+$",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            return WindowsPluginWorkspaceResult.Failed("Plugin ID or AppContainer SID is invalid.");

        try
        {
            var root = Path.GetFullPath(localDataRoot);
            Directory.CreateDirectory(root);
            RejectReparsePoint(root);

            var safeId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pluginId.Trim())).AsSpan(0, 16));
            var workspace = Path.GetFullPath(Path.Combine(root, "PluginWorkspaces", safeId));
            var parent = Path.GetDirectoryName(workspace)!;
            Directory.CreateDirectory(parent);
            RejectReparsePoint(parent);
            Directory.CreateDirectory(workspace);
            RejectReparsePoint(workspace);

            // Protected DACL: SYSTEM and the current owner retain full control; the exact
            // AppContainer SID gets modify rights only within this plugin's workspace.
            var sddl = $"D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;OW)(A;OICI;0x1301bf;;;{appContainerSid})";
            if (!NativeMethods.ConvertStringSecurityDescriptorToSecurityDescriptor(
                sddl, 1, out var descriptor, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create workspace security descriptor.");

            try
            {
                if (!NativeMethods.SetFileSecurity(
                    workspace, DaclSecurityInformation | ProtectedDaclSecurityInformation, descriptor))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not apply workspace DACL.");
            }
            finally
            {
                NativeMethods.LocalFree(descriptor);
            }

            return new WindowsPluginWorkspaceResult(true, workspace,
                "Private per-plugin workspace created with a protected DACL for SYSTEM, owner and the exact AppContainer SID.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception)
        {
            return WindowsPluginWorkspaceResult.Failed(ex.Message);
        }
    }

    private static void RejectReparsePoint(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Reparse points are not allowed in the plugin workspace path.");
    }

    private const uint DaclSecurityInformation = 0x00000004;
    private const uint ProtectedDaclSecurityInformation = 0x80000000;

    private static class NativeMethods
    {
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(
            string stringSecurityDescriptor, uint revision, out IntPtr securityDescriptor, out uint size);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetFileSecurity(
            string fileName, uint securityInformation, IntPtr securityDescriptor);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        internal static extern IntPtr LocalFree(IntPtr memory);
    }
}

public sealed record WindowsPluginWorkspaceResult(bool Success, string Path, string Message)
{
    public static WindowsPluginWorkspaceResult Failed(string message) => new(false, string.Empty, message);
}
