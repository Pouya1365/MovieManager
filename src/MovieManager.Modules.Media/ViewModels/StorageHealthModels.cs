using System;
using System.Collections.Generic;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class PhysicalDiskHealth
{
    public string FriendlyName { get; init; } = "";
    public string SerialNumber { get; init; } = "";
    public string MediaType { get; init; } = "";
    public string BusType { get; init; } = "";
    public string HealthStatus { get; init; } = "Unknown";
    public string OperationalStatus { get; init; } = "";
    public double? TemperatureCelsius { get; init; }
    public double? WearPercentage { get; init; }
    public long? PowerOnHours { get; init; }
    public long? ReadErrorsTotal { get; init; }
    public long? WriteErrorsTotal { get; init; }
    public int HealthScore { get; init; }
    public bool HasReliabilityData { get; init; }
    public string HealthLabel => !HasReliabilityData ? "Unknown" : HealthScore >= 85 ? "Healthy" :
        HealthScore >= 60 ? "Warning" : "Critical";
    public string TemperatureDisplay => TemperatureCelsius.HasValue
        ? $"{TemperatureCelsius.Value:0} °C" : "N/A";
    public string WearDisplay => WearPercentage.HasValue
        ? $"{WearPercentage.Value:0}%" : "N/A";
    public string PowerOnDisplay => PowerOnHours.HasValue
        ? $"{PowerOnHours.Value:N0} h" : "N/A";
    public string ErrorsDisplay => $"{ReadErrorsTotal?.ToString("N0") ?? "N/A"} / {WriteErrorsTotal?.ToString("N0") ?? "N/A"}";
}

public sealed class PhysicalDiskIoSample
{
    public string InstanceName { get; init; } = "";
    public double ReadsPerSecond { get; init; }
    public double WritesPerSecond { get; init; }
    public double ReadLatencyMs { get; init; }
    public double WriteLatencyMs { get; init; }
    public double QueueLength { get; init; }
    public double ActiveTimePercent { get; init; }
    public string ReadLatencyDisplay => $"{ReadLatencyMs:0.00} ms";
    public string WriteLatencyDisplay => $"{WriteLatencyMs:0.00} ms";
    public string QueueDisplay => $"{QueueLength:0.00}";
    public string ActiveDisplay => $"{ActiveTimePercent:0.0}%";
    public string BottleneckAssessment =>
        ActiveTimePercent >= 90 && QueueLength >= 2 ? "Possible bottleneck" :
        ReadLatencyMs >= 25 || WriteLatencyMs >= 25 ? "High latency" :
        "No obvious pressure";
}

public sealed class StorageHealthSnapshot
{
    public DateTime CapturedUtc { get; init; } = DateTime.UtcNow;
    public IReadOnlyList<PhysicalDiskHealth> Disks { get; init; } = [];
    public IReadOnlyList<PhysicalDiskIoSample> Performance { get; init; } = [];
    public string ProviderStatus { get; init; } = "";
    public string DiagnosticsNote { get; init; } = "";
    public int OverallHealthScore { get; init; }
    public string OverallHealthLabel => Disks.Count == 0 || OverallHealthScore < 0 ? "Unknown" :
        OverallHealthScore >= 85 ? "Healthy" : OverallHealthScore >= 60 ? "Warning" : "Critical";
    public string CapturedDisplay => CapturedUtc.ToLocalTime().ToString("g");
}

public sealed class StorageHealthHistoryEntry
{
    public DateTime CapturedUtc { get; init; }
    public int OverallHealthScore { get; init; }
    public int DiskCount { get; init; }
    public double AverageReadLatencyMs { get; init; }
    public double AverageWriteLatencyMs { get; init; }
    public string ProviderStatus { get; init; } = "";
}
