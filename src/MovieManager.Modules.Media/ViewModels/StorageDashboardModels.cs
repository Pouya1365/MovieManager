using System;
using System.Collections.Generic;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class StorageDashboardSnapshot
{
    public DateTime CapturedUtc { get; set; } = DateTime.UtcNow;
    public string RootPath { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string VolumeName { get; set; } = "";
    public string DriveFormat { get; set; } = "";
    public string DriveType { get; set; } = "";
    public bool IsReady { get; set; }
    public long TotalBytes { get; set; }
    public long FreeBytes { get; set; }
    public long LibraryBytes { get; set; }
    public long MovieBytes { get; set; }
    public long EpisodeBytes { get; set; }
    public int MovieFileCount { get; set; }
    public int EpisodeFileCount { get; set; }
    public int MissingFileCount { get; set; }
    public double FreePercent => TotalBytes > 0 ? FreeBytes * 100d / TotalBytes : 0;
    public double UsedPercent => TotalBytes > 0 ? (TotalBytes - FreeBytes) * 100d / TotalBytes : 0;
    public string FreeDisplay => FormatBytes(FreeBytes);
    public string TotalDisplay => FormatBytes(TotalBytes);
    public string LibraryDisplay => FormatBytes(LibraryBytes);
    public string Health => !IsReady ? "Unavailable" :
        FreePercent < 5 ? "Critical" : FreePercent < 15 ? "Low space" : "Healthy";
    public string Recommendation => !IsReady ? "Check storage connection and permissions." :
        FreePercent < 5 ? "Critical: free space immediately or migrate media." :
        FreePercent < 15 ? "Plan a migration or archive before the volume fills." :
        "Capacity is currently healthy.";
    public string CapacityDisplay => IsReady
        ? $"{LibraryDisplay} library · {FreeDisplay} free / {TotalDisplay}"
        : "Volume capacity unavailable";

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "Unknown";
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = bytes;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }
        return $"{value:0.##} {units[index]}";
    }
}

public sealed class StorageGrowthForecast
{
    public string RootPath { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public long CurrentLibraryBytes { get; init; }
    public long MonthlyGrowthBytes { get; init; }
    public double? DaysUntilFull { get; init; }
    public string ForecastDisplay => MonthlyGrowthBytes > 0
        ? $"{StorageDashboardSnapshot.FormatBytes(MonthlyGrowthBytes)}/month"
        : "No positive growth trend yet";
    public string DaysUntilFullDisplay => DaysUntilFull is null
        ? "Insufficient trend data"
        : DaysUntilFull >= 3650 ? "More than 10 years"
        : $"{DaysUntilFull.Value:0} days";
}

public sealed class StorageDashboardReport
{
    public DateTime GeneratedUtc { get; init; } = DateTime.UtcNow;
    public IReadOnlyList<StorageDashboardSnapshot> Volumes { get; init; } = [];
    public IReadOnlyList<StorageGrowthForecast> Forecasts { get; init; } = [];
    public long TotalCapacityBytes { get; init; }
    public long TotalFreeBytes { get; init; }
    public long TotalLibraryBytes { get; init; }
    public long MovieBytes { get; init; }
    public long EpisodeBytes { get; init; }
    public int MissingFileCount { get; init; }
    public int WarningCount { get; init; }
    public int CriticalCount { get; init; }
    public string GeneratedDisplay => GeneratedUtc.ToLocalTime().ToString("g");
}
