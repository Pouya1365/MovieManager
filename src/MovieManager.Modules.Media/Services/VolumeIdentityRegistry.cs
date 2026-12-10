using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Media.Services;

/// <summary>Persists Windows volume GUID identities for library roots without changing the database schema.</summary>
internal sealed class VolumeIdentityRegistry
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path = Path.Combine(DatabaseBootstrapper.DataDirectory,
        "Reports", "StorageIntelligence", "volume-identities.json");

    public Dictionary<int, string> Load()
    {
        try
        {
            if (!File.Exists(_path)) return new Dictionary<int, string>();
            return JsonSerializer.Deserialize<Dictionary<int, string>>(File.ReadAllText(_path))
                   ?? new Dictionary<int, string>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Dictionary<int, string>();
        }
    }

    public void Save(Dictionary<int, string> identities)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(identities, JsonOptions));
        File.Move(temporary, _path, true);
    }

    public static string? GetVolumeGuid(string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var mountPoint = Path.GetPathRoot(fullPath);
            if (string.IsNullOrWhiteSpace(mountPoint) || !OperatingSystem.IsWindows()) return null;
            var buffer = new char[1024];
            return GetVolumeNameForVolumeMountPoint(mountPoint, buffer, (uint)buffer.Length)
                ? new string(buffer).TrimEnd('\0').TrimEnd('\\')
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException)
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string volumeMountPoint, [Out] char[] volumeName, uint bufferLength);
}
