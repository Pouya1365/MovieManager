using System.Runtime.InteropServices;

namespace MovieManager.Modules.Media.Services;

/// <summary>
/// Best-effort Windows GPU Engine and GPU Adapter Memory telemetry through PDH.
/// Counter availability depends on Windows version, driver and localized counter providers.
/// </summary>
public sealed class GpuPerformanceCounterSampler : IDisposable
{
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhMoreData = 0x800007D2;
    private IntPtr _query;
    private IntPtr _gpuEngineCounter;
    private IntPtr _dedicatedMemoryCounter;
    private bool _disposed;

    public GpuPerformanceCounterSampler()
    {
        try
        {
            if (PdhOpenQueryW(IntPtr.Zero, IntPtr.Zero, out _query) != 0)
                return;

            if (PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage",
                    0, out _gpuEngineCounter) != 0)
                _gpuEngineCounter = IntPtr.Zero;

            if (PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Dedicated Usage",
                    0, out _dedicatedMemoryCounter) != 0)
                _dedicatedMemoryCounter = IntPtr.Zero;
        }
        catch
        {
            if (_query != IntPtr.Zero)
            {
                try { PdhCloseQuery(_query); } catch { }
            }
            _query = IntPtr.Zero;
            _gpuEngineCounter = IntPtr.Zero;
            _dedicatedMemoryCounter = IntPtr.Zero;
        }
    }

    public GpuPerformanceSample Read(int processId)
    {
        if (_disposed || _query == IntPtr.Zero)
            return new(null, null, "Windows GPU performance counters are unavailable.");

        try
        {
            var collectStatus = PdhCollectQueryData(_query);
            if (collectStatus != 0)
                return new(null, null, $"GPU counter collection failed (0x{collectStatus:X8}).");

            var engineValues = _gpuEngineCounter == IntPtr.Zero
                ? new List<(string Name, double Value)>()
                : ReadWildcardValues(_gpuEngineCounter, PdhFmtDouble);
            var processEngineValues = engineValues
                .Where(x => x.Name.Contains($"pid_{processId}_", StringComparison.OrdinalIgnoreCase))
                .Select(x => x.Value).ToArray();
            double? utilization = processEngineValues.Length == 0
                ? null : processEngineValues.Sum();

            var memoryValues = _dedicatedMemoryCounter == IntPtr.Zero
                ? Array.Empty<double>()
                : ReadWildcardValues(_dedicatedMemoryCounter, PdhFmtDouble)
                    .Select(x => x.Value).Where(x => x >= 0).ToArray();
            double? memoryBytes = memoryValues.Length == 0 ? null : memoryValues.Sum();

            return new GpuPerformanceSample(
                utilization.HasValue ? Math.Clamp(utilization.Value, 0, 100) : null,
                memoryBytes.HasValue ? Math.Max(0, memoryBytes.Value) : null,
                utilization.HasValue || memoryBytes.HasValue
                    ? null : "GPU counters are not exposed by this Windows driver.");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or
                                   ExternalException or InvalidOperationException)
        {
            return new GpuPerformanceSample(null, null, "GPU telemetry unavailable: " + ex.Message);
        }
    }

    private static List<(string Name, double Value)> ReadWildcardValues(IntPtr counter, uint format)
    {
        var size = 0u;
        var count = 0u;
        var status = PdhGetFormattedCounterArrayW(counter, format, ref size, ref count, IntPtr.Zero);
        if (status != PdhMoreData || size == 0 || count == 0)
            return [];

        var buffer = Marshal.AllocHGlobal(checked((int)size));
        try
        {
            status = PdhGetFormattedCounterArrayW(counter, format, ref size, ref count, buffer);
            if (status != 0) return [];

            var itemSize = Marshal.SizeOf<PdhFormattedCounterItem>();
            var result = new List<(string Name, double Value)>(checked((int)count));
            for (var index = 0; index < count; index++)
            {
                var itemPointer = IntPtr.Add(buffer, checked((int)index * itemSize));
                var item = Marshal.PtrToStructure<PdhFormattedCounterItem>(itemPointer);
                if (item.Name == IntPtr.Zero || item.Value.Status is not (0 or 1)) continue;
                var name = Marshal.PtrToStringUni(item.Name);
                if (string.IsNullOrWhiteSpace(name)) continue;
                var value = item.Value.DoubleValue;
                if (double.IsFinite(value))
                    result.Add((name, value));
            }
            return result;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_query != IntPtr.Zero)
        {
            PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFormattedCounterItem
    {
        public IntPtr Name;
        public PdhFormattedCounterValue Value;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PdhFormattedCounterValue
    {
        [FieldOffset(0)] public uint Status;
        [FieldOffset(8)] public double DoubleValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhOpenQueryW(
        IntPtr dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhAddEnglishCounterW(
        IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterArrayW(
        IntPtr counter, uint format, ref uint bufferSize, ref uint itemCount, IntPtr itemBuffer);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCloseQuery(IntPtr query);
}

public sealed record GpuPerformanceSample(
    double? UtilizationPercent,
    double? DedicatedMemoryBytes,
    string? Diagnostic);
