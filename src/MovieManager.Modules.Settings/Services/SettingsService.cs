using System.IO;
using System.Text.Json;
using MovieManager.Modules.Settings.Models;

namespace MovieManager.Modules.Settings.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MovieManager", "appsettings.json");

    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        if (!File.Exists(SettingsPath))
        {
            var defaults = new AppSettings();
            ApplyDirectoryDefaults(defaults);
            return defaults;
        }
        try
        {
            var json = await File.ReadAllTextAsync(SettingsPath, ct);
            var settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            ApplyDirectoryDefaults(settings);
            return settings;
        }
        catch (JsonException) { return new AppSettings(); }
    }

    private static void ApplyDirectoryDefaults(AppSettings settings)
    {
        var root = MovieManager.Infrastructure.Data.DatabaseBootstrapper.DataDirectory;
        if (string.IsNullOrWhiteSpace(settings.DataDirectory)) settings.DataDirectory = root;
        if (string.IsNullOrWhiteSpace(settings.ImageDirectory)) settings.ImageDirectory = Path.Combine(root, "Images");
        if (string.IsNullOrWhiteSpace(settings.CacheDirectory)) settings.CacheDirectory = Path.Combine(root, "Cache");
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        var temp = SettingsPath + ".tmp";
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        await File.WriteAllTextAsync(temp, json, ct);
        File.Move(temp, SettingsPath, true);
    }

    // Keep the existing media-lifecycle-policy.json format so existing policies survive upgrades.
    public string LifecyclePolicyPath => Path.Combine(
        MovieManager.Infrastructure.Data.DatabaseBootstrapper.DataDirectory,
        "Settings", "media-lifecycle-policy.json");

    public async Task<MediaLifecyclePreferences> LoadLifecyclePolicyAsync(CancellationToken ct = default)
    {
        if (!File.Exists(LifecyclePolicyPath)) return new MediaLifecyclePreferences();
        try
        {
            return JsonSerializer.Deserialize<MediaLifecyclePreferences>(
                await File.ReadAllTextAsync(LifecyclePolicyPath, ct)) ?? new MediaLifecyclePreferences();
        }
        catch (JsonException) { return new MediaLifecyclePreferences(); }
    }

    public async Task SaveLifecyclePolicyAsync(MediaLifecyclePreferences policy, CancellationToken ct = default)
    {
        if (policy.HotDays < 0 || policy.ColdDays <= policy.HotDays ||
            policy.ArchiveAfterDays < policy.ColdDays || policy.KeepNewestVersions < 1)
            throw new InvalidOperationException("Lifecycle thresholds must be ordered and at least one version retained.");
        Directory.CreateDirectory(Path.GetDirectoryName(LifecyclePolicyPath)!);
        var tmp = LifecyclePolicyPath + ".tmp";
        await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(policy, JsonOptions), ct);
        File.Move(tmp, LifecyclePolicyPath, true);
    }

    public string CreateBackup()
    {
        var source = MovieManager.Infrastructure.Data.DatabaseBootstrapper.DatabasePath;
        if (!File.Exists(source)) throw new FileNotFoundException("Movie Manager database was not found.", source);
        var folder = Path.Combine(MovieManager.Infrastructure.Data.DatabaseBootstrapper.DataDirectory, "Backups");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, $"movie-manager-{DateTime.Now:yyyyMMdd-HHmmss}.db");
        File.Copy(source, target, false);
        return target;
    }

    public int ClearCache(string cacheDirectory)
    {
        if (string.IsNullOrWhiteSpace(cacheDirectory) || !Directory.Exists(cacheDirectory)) return 0;
        var root = Path.GetFullPath(cacheDirectory);
        var appData = Path.GetFullPath(MovieManager.Infrastructure.Data.DatabaseBootstrapper.DataDirectory);
        if (!root.StartsWith(appData, StringComparison.OrdinalIgnoreCase) ||
            root.Equals(appData, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("For safety, cache cleanup is restricted to a subfolder of Movie Manager data.");
        var count = 0;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            File.Delete(file);
            count++;
        }
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                     .OrderByDescending(x => x.Length))
        {
            try { Directory.Delete(dir, false); } catch { }
        }
        return count;
    }

    public string CreateCustomTheme(AppSettings settings)
    {
        ValidateColor(settings.CustomBackground);
        ValidateColor(settings.CustomSurface);
        ValidateColor(settings.CustomText);
        ValidateColor(settings.CustomAccent);
        var safeName = string.Concat(settings.CustomThemeName.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "Custom";
        var folder = Path.Combine(MovieManager.Infrastructure.Data.DatabaseBootstrapper.DataDirectory, "Themes");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, safeName + ".xaml");
        var xaml = $"""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <SolidColorBrush x:Key="AppBackground" Color="{settings.CustomBackground}"/>
              <SolidColorBrush x:Key="SidebarBackground" Color="{settings.CustomBackground}"/>
              <SolidColorBrush x:Key="Surface" Color="{settings.CustomSurface}"/>
              <SolidColorBrush x:Key="SurfaceHover" Color="{settings.CustomSurface}"/>
              <SolidColorBrush x:Key="BorderColor" Color="{settings.CustomSurface}"/>
              <SolidColorBrush x:Key="TextPrimary" Color="{settings.CustomText}"/>
              <SolidColorBrush x:Key="TextSecondary" Color="{settings.CustomText}"/>
              <SolidColorBrush x:Key="AccentBrush" Color="{settings.CustomAccent}"/>
              <SolidColorBrush x:Key="AccentSoftBrush" Color="{settings.CustomAccent}" Opacity="0.16"/>
              <SolidColorBrush x:Key="SuccessBrush" Color="#34D399"/>
              <SolidColorBrush x:Key="WarningBrush" Color="#FBBF24"/>
              <SolidColorBrush x:Key="DangerBrush" Color="#FB7185"/>
            </ResourceDictionary>
            """;
        File.WriteAllText(path, xaml);
        return path;
    }

    private static void ValidateColor(string value)
    {
        if (value.Length != 7 || value[0] != '#' ||
            !value.Skip(1).All(Uri.IsHexDigit))
            throw new InvalidOperationException($"Invalid color value: {value}. Use #RRGGBB.");
    }
}
