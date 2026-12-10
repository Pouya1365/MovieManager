using System.IO;
using System.Runtime.InteropServices;

namespace MovieManager.Desktop.Services;

public sealed record PluginSandboxEnvironmentStatus(
    bool IsWindows,
    bool AppContainerApiAvailable,
    bool ProcessAttributeApiAvailable,
    bool DedicatedHostAvailable,
    bool Ready,
    string[] MissingRequirements);

/// <summary>
/// Probes the Windows primitives required by the future OS-enforced plugin sandbox.
/// This is deliberately a readiness probe, not a sandbox implementation. It never launches
/// plugin code and never reports Ready until a dedicated, reviewed host and policy backend exist.
/// </summary>
public static class PluginSandboxEnvironment
{
    public static PluginSandboxEnvironmentStatus Inspect(string? applicationBaseDirectory = null)
    {
        var isWindows = OperatingSystem.IsWindows();
        if (!isWindows)
            return new(false, false, false, false, false,
                ["Windows is required for the desktop plugin sandbox."]);

        var kernelLoaded = NativeLibrary.TryLoad("kernel32.dll", out var kernel);
        var userEnvLoaded = NativeLibrary.TryLoad("userenv.dll", out var userEnv);
        if (!kernelLoaded || !userEnvLoaded)
        {
            if (kernelLoaded) NativeLibrary.Free(kernel);
            if (userEnvLoaded) NativeLibrary.Free(userEnv);
            return new(true, false, false, false, false,
                ["kernel32.dll or userenv.dll could not be loaded."]);
        }

        try
        {
            // AppContainer profile APIs are exported by userenv.dll.
            var appContainer = HasExports(userEnv,
                "CreateAppContainerProfile",
                "DeriveAppContainerSidFromAppContainerName",
                "DeleteAppContainerProfile");
            var processAttributes = HasExports(kernel,
                "InitializeProcThreadAttributeList",
                "UpdateProcThreadAttribute",
                "DeleteProcThreadAttributeList",
                "CreateProcessW");

            var baseDirectory = applicationBaseDirectory ?? AppContext.BaseDirectory;
            var hostPath = Path.Combine(baseDirectory, "PluginHost", "MovieManager.PluginHost.exe");
            var hostAvailable = File.Exists(hostPath);

            var missing = new List<string>();
            if (!appContainer) missing.Add("Windows AppContainer profile APIs in userenv.dll are unavailable.");
            if (!processAttributes) missing.Add("Extended process creation APIs are unavailable.");
            if (!hostAvailable) missing.Add("Dedicated MovieManager.PluginHost.exe is not installed.");
            // The policy/ACL/IPC backend is intentionally not considered ready in this phase.
            missing.Add("OS-enforced capability ACLs, network policy, job limits and authenticated IPC are not yet implemented and verified.");

            return new(true, appContainer, processAttributes, hostAvailable, false, missing.ToArray());
        }
        finally
        {
            NativeLibrary.Free(kernel);
            NativeLibrary.Free(userEnv);
        }
    }

    private static bool HasExports(nint library, params string[] names) =>
        names.All(name => NativeLibrary.TryGetExport(library, name, out _));
}
