using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Services;

public sealed class StorageHealthService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public string HistoryPath => Path.Combine(DatabaseBootstrapper.DataDirectory,
        "Reports", "StorageHealth", "health-history.json");

    public async Task<StorageHealthSnapshot> CollectAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return new StorageHealthSnapshot
            {
                ProviderStatus = "Unsupported",
                DiagnosticsNote = "Physical disk SMART and Windows performance diagnostics require Windows."
            };

        try
        {
            var json = await RunPowerShellAsync(BuildReadOnlyScript(), TimeSpan.FromSeconds(20), ct);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var disks = ReadArray(root, "PhysicalDisks").Select(ParseDisk).ToList();
            var performance = ReadArray(root, "Performance").Select(ParsePerformance).ToList();
            var supportedDisks = disks.Where(x => x.HasReliabilityData).ToList();
            var score = supportedDisks.Count == 0 ? -1 :
                (int)Math.Round(supportedDisks.Average(x => x.HealthScore));
            return new StorageHealthSnapshot
            {
                CapturedUtc = DateTime.UtcNow,
                Disks = disks,
                Performance = performance,
                OverallHealthScore = score,
                ProviderStatus = disks.Count == 0 ? "No physical disk data" : "Windows Storage / CIM",
                DiagnosticsNote = disks.Count == 0
                    ? "No physical disk data was returned. The system may expose storage through a RAID, USB bridge, virtual disk or unsupported provider."
                    : "Read-only diagnostics. SMART/reliability fields depend on controller, driver and device support."
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or JsonException or SecurityException or TimeoutException)
        {
            return new StorageHealthSnapshot
            {
                CapturedUtc = DateTime.UtcNow,
                ProviderStatus = "Unavailable",
                DiagnosticsNote = "Windows diagnostics could not be collected: " + ex.Message
            };
        }
    }

    public async Task<IReadOnlyList<StorageHealthHistoryEntry>> LoadHistoryAsync(CancellationToken ct = default)
    {
        if (!File.Exists(HistoryPath)) return [];
        try
        {
            var json = await File.ReadAllTextAsync(HistoryPath, ct);
            return JsonSerializer.Deserialize<List<StorageHealthHistoryEntry>>(json) ?? [];
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Storage health history is invalid. Preserve the file and repair it before continuing.", ex);
        }
    }

    public async Task SaveSnapshotAsync(StorageHealthSnapshot snapshot, CancellationToken ct = default)
    {
        var history = (await LoadHistoryAsync(ct)).ToList();
        history.Add(new StorageHealthHistoryEntry
        {
            CapturedUtc = snapshot.CapturedUtc,
            OverallHealthScore = snapshot.OverallHealthScore,
            DiskCount = snapshot.Disks.Count,
            AverageReadLatencyMs = snapshot.Performance.Count == 0 ? 0 : snapshot.Performance.Average(x => x.ReadLatencyMs),
            AverageWriteLatencyMs = snapshot.Performance.Count == 0 ? 0 : snapshot.Performance.Average(x => x.WriteLatencyMs),
            ProviderStatus = snapshot.ProviderStatus
        });
        history = history.OrderBy(x => x.CapturedUtc).TakeLast(2000).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath)!);
        var temp = HistoryPath + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(history, JsonOptions), ct);
        File.Move(temp, HistoryPath, true);
    }

    private static string BuildReadOnlyScript() => """
$ErrorActionPreference = 'SilentlyContinue'
$physical = @()
if (Get-Command Get-PhysicalDisk -ErrorAction SilentlyContinue) {
  $physical = @(Get-PhysicalDisk | ForEach-Object {
    $d = $_
    $r = $null
    try { $r = $d | Get-StorageReliabilityCounter -ErrorAction Stop } catch {}
    [pscustomobject]@{
      FriendlyName = [string]$d.FriendlyName
      SerialNumber = [string]$d.SerialNumber
      MediaType = [string]$d.MediaType
      BusType = [string]$d.BusType
      HealthStatus = [string]$d.HealthStatus
      OperationalStatus = (@($d.OperationalStatus) -join ', ')
      TemperatureCelsius = if ($null -ne $r -and $null -ne $r.Temperature) { [double]$r.Temperature } else { $null }
      WearPercentage = if ($null -ne $r -and $null -ne $r.Wear) { [double]$r.Wear } else { $null }
      PowerOnHours = if ($null -ne $r -and $null -ne $r.PowerOnHours) { [long]$r.PowerOnHours } else { $null }
      ReadErrorsTotal = if ($null -ne $r -and $null -ne $r.ReadErrorsTotal) { [long]$r.ReadErrorsTotal } else { $null }
      WriteErrorsTotal = if ($null -ne $r -and $null -ne $r.WriteErrorsTotal) { [long]$r.WriteErrorsTotal } else { $null }
    }
  })
}
$perf = @()
try {
  $perf = @(Get-CimInstance -ClassName Win32_PerfFormattedData_PerfDisk_PhysicalDisk | ForEach-Object {
    [pscustomobject]@{
      InstanceName = [string]$_.Name
      ReadsPerSecond = [double]$_.DiskReadsPersec
      WritesPerSecond = [double]$_.DiskWritesPersec
      ReadLatencyMs = [double]$_.AvgDisksecPerRead * 1000
      WriteLatencyMs = [double]$_.AvgDisksecPerWrite * 1000
      QueueLength = [double]$_.CurrentDiskQueueLength
      ActiveTimePercent = [double]$_.PercentDiskTime
    }
  })
} catch {}
@{ PhysicalDisks = @($physical); Performance = @($perf) } | ConvertTo-Json -Depth 5 -Compress
""";

    private static async Task<string> RunPowerShellAsync(string script, TimeSpan timeout, CancellationToken ct)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            },
            EnableRaisingEvents = true
        };
        process.StartInfo.ArgumentList.Add("-NoProfile");
        process.StartInfo.ArgumentList.Add("-NonInteractive");
        process.StartInfo.ArgumentList.Add("-EncodedCommand");
        process.StartInfo.ArgumentList.Add(encoded);
        if (!process.Start()) throw new InvalidOperationException("Could not start Windows PowerShell.");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
            await process.WaitForExitAsync(timeoutCts.Token);
            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            if (process.ExitCode != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr)
                    ? $"PowerShell exited with code {process.ExitCode}."
                    : stderr.Trim());
            if (string.IsNullOrWhiteSpace(stdout))
                throw new InvalidDataException("Windows diagnostics returned an empty response.");
            return stdout.Trim();
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (ct.IsCancellationRequested) throw;
            throw new TimeoutException($"Windows storage diagnostics exceeded {timeout.TotalSeconds:0} seconds.");
        }
    }

    private static IEnumerable<JsonElement> ReadArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return [];
        return value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().Select(x => x.Clone()).ToList() : [value.Clone()];
    }

    private static PhysicalDiskHealth ParseDisk(JsonElement item)
    {
        var friendlyName = Text(item, "FriendlyName");
        var health = Text(item, "HealthStatus");
        var operational = Text(item, "OperationalStatus");
        var score = 100;
        var tempValue = OptionalNumber(item, "TemperatureCelsius");
        var wearValue = OptionalNumber(item, "WearPercentage");
        var powerOn = OptionalInteger(item, "PowerOnHours");
        var readErrorValue = OptionalInteger(item, "ReadErrorsTotal");
        var writeErrorValue = OptionalInteger(item, "WriteErrorsTotal");
        var hasData = !string.IsNullOrWhiteSpace(health) && !health.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(operational) || tempValue.HasValue || wearValue.HasValue ||
            powerOn.HasValue || readErrorValue.HasValue || writeErrorValue.HasValue;
        if (!string.IsNullOrWhiteSpace(health) && !health.Equals("Healthy", StringComparison.OrdinalIgnoreCase) &&
            !health.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) score -= 35;
        if (!string.IsNullOrWhiteSpace(operational) &&
            !operational.Contains("OK", StringComparison.OrdinalIgnoreCase) &&
            !operational.Contains("Online", StringComparison.OrdinalIgnoreCase)) score -= 20;
        if (tempValue >= 70) score -= 35;
        else if (tempValue >= 60) score -= 15;
        if (wearValue >= 90) score -= 35;
        else if (wearValue >= 80) score -= 15;
        if (readErrorValue > 0) score -= 20;
        if (writeErrorValue > 0) score -= 20;
        return new PhysicalDiskHealth
        {
            FriendlyName = string.IsNullOrWhiteSpace(friendlyName) ? "Unknown disk" : friendlyName,
            SerialNumber = Text(item, "SerialNumber"),
            MediaType = Text(item, "MediaType"),
            BusType = Text(item, "BusType"),
            HealthStatus = string.IsNullOrWhiteSpace(health) ? "Unknown" : health,
            OperationalStatus = operational,
            TemperatureCelsius = OptionalNumber(item, "TemperatureCelsius") ?? 0,
            WearPercentage = OptionalNumber(item, "WearPercentage") ?? 0,
            PowerOnHours = OptionalInteger(item, "PowerOnHours"),
            ReadErrorsTotal = OptionalInteger(item, "ReadErrorsTotal"),
            WriteErrorsTotal = OptionalInteger(item, "WriteErrorsTotal"),
            HealthScore = hasData ? Math.Clamp(score, 0, 100) : -1,
            HasReliabilityData = hasData
        };
    }

    private static PhysicalDiskIoSample ParsePerformance(JsonElement item) => new()
    {
        InstanceName = Text(item, "InstanceName"),
        ReadsPerSecond = OptionalNumber(item, "ReadsPerSecond") ?? 0,
        WritesPerSecond = OptionalNumber(item, "WritesPerSecond")??0,
        ReadLatencyMs = OptionalNumber(item, "ReadLatencyMs")??0,
        WriteLatencyMs = OptionalNumber(item, "WriteLatencyMs") ?? 0,
        QueueLength = OptionalNumber(item, "QueueLength") ?? 0,
        ActiveTimePercent = OptionalNumber(item, "ActiveTimePercent") ?? 0
    };

    private static string Text(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.ToString() : "";

    private static double? OptionalNumber(JsonElement item, string property)
    {
        if (!item.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        return double.TryParse(value.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : null;
    }

    private static long? OptionalInteger(JsonElement item, string property)
    {
        if (!item.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) return number;
        return long.TryParse(value.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : null;
    }
}
