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
    private DateTime _lastGpuRefresh = DateTime.MinValue;

    public SystemTelemetryService()
    {
        try { _cpu = new PerformanceCounter("Processor", "% Processor Time", "_Total", true); } catch { }
        try { _availableRam = new PerformanceCounter("Memory", "Available MBytes", true); } catch { }
    }

    public SystemInformationSnapshot Sample()
    {
        var cpu = ReadCounter(_cpu);
        var availableRam = ReadCounter(_availableRam);
        var totalRam = 0L;
        try
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref status)) totalRam = (long)(status.TotalPhysical / (1024 * 1024));
        }
        catch { }

        RefreshGpuCountersIfNeeded();
        var gpu = 0f;
        foreach (var counter in _gpuCounters) gpu += ReadCounter(counter);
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
        catch
        {
            foreach (var counter in _gpuCounters) counter.Dispose();
            _gpuCounters.Clear();
        }
    }

    private static float ReadCounter(PerformanceCounter? counter)
    {
        try { return counter?.NextValue() ?? 0; }
        catch { return 0; }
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
