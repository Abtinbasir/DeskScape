using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DeskScape;

public sealed record SystemInformationSnapshot(float CurrentCpu, float CurrentGpu3D, float CurrentRamAvail, long TotalRam);

/// <summary>Samples the same system fields consumed by Lively's livelySystemInformation callback.</summary>
public sealed class SystemTelemetryService : IDisposable
{
    private readonly PerformanceCounter? _cpu;
    private readonly PerformanceCounter? _availableRam;
    private readonly List<PerformanceCounter> _gpuCounters = [];
    private readonly HashSet<string> _reportedFailures = new(StringComparer.Ordinal);
    private DateTime _lastGpuRefresh = DateTime.MinValue;

    public SystemTelemetryService()
    {
        try { _cpu = new PerformanceCounter("Processor", "% Processor Time", "_Total", true); }
        catch (Exception ex) { ReportOnce("cpu-init", "CPU performance counter is unavailable.", ex); }
        try { _availableRam = new PerformanceCounter("Memory", "Available MBytes", true); }
        catch (Exception ex) { ReportOnce("ram-init", "Available RAM performance counter is unavailable.", ex); }
    }

    public SystemInformationSnapshot Sample()
    {
        var cpu = ReadCounter(_cpu, "cpu", "CPU performance counter could not be read.");
        var availableRam = ReadCounter(_availableRam, "ram", "Available RAM performance counter could not be read.");
        var totalRam = 0L;
        try
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref status)) totalRam = (long)(status.TotalPhysical / (1024 * 1024));
        }
        catch { }

        RefreshGpuCountersIfNeeded();
        var gpu = 0f;
        foreach (var counter in _gpuCounters) gpu += ReadCounter(counter, "gpu", "GPU performance counter could not be read.");
        return new SystemInformationSnapshot(Math.Clamp(cpu, 0, 100), Math.Clamp(gpu, 0, 100), Math.Max(availableRam, 0), totalRam);
    }

    private void RefreshGpuCountersIfNeeded()
    {
        if (DateTime.UtcNow - _lastGpuRefresh < TimeSpan.FromSeconds(15)) return;
        _lastGpuRefresh = DateTime.UtcNow;
        foreach (var counter in _gpuCounters) counter.Dispose();
        _gpuCounters.Clear();
        try
        {
            var category = new PerformanceCounterCategory("GPU Engine");
            foreach (var instance in category.GetInstanceNames().Where(x => x.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var counter in category.GetCounters(instance).Where(x => x.CounterName == "Utilization Percentage"))
                    _gpuCounters.Add(counter);
            }
        }
        catch (Exception ex)
        {
            foreach (var counter in _gpuCounters) counter.Dispose();
            _gpuCounters.Clear();
            ReportOnce("gpu-enumerate", "GPU Engine counters could not be enumerated.", ex);
        }
    }

    private float ReadCounter(PerformanceCounter? counter, string key, string message)
    {
        if (counter is null) return 0;
        try { return counter.NextValue(); }
        catch (Exception ex) { ReportOnce(key, message, ex); return 0; }
    }

    private void ReportOnce(string key, string message, Exception ex)
    {
        if (_reportedFailures.Add(key)) DiagnosticLog.Error(message, ex);
    }

    public void Dispose()
    {
        _cpu?.Dispose();
        _availableRam?.Dispose();
        foreach (var counter in _gpuCounters) counter.Dispose();
        _gpuCounters.Clear();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
}
