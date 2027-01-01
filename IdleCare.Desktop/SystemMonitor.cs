using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace IdleCare.Desktop;

public sealed class SystemMonitor
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileTimeValue
    {
        public uint LowDateTime;
        public uint HighDateTime;

        public long ToLong() => ((long)HighDateTime << 32) + LowDateTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private class MemoryStatusEx
    {
        public uint Length = (uint)Marshal.SizeOf<MemoryStatusEx>();
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out FileTimeValue idleTime, out FileTimeValue kernelTime, out FileTimeValue userTime);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatusEx buffer);

    private long? _lastIdleTime;
    private long? _lastKernelTime;
    private long? _lastUserTime;
    private Dictionary<string, (long Received, long Sent)>? _lastNetwork;
    private long _lastNetworkAt;

    internal (double? CpuPercent, double? NetworkBytesPerSecond) GetLoad() =>
        (GetCpuUsage(), GetNetworkRate());

    public MonitorSnapshot GetSnapshot()
    {
        var cpu = GetCpuUsage();
        var memory = GetMemoryUsage();
        var network = GetNetworkRate() ?? 0;
        return new MonitorSnapshot(cpu, memory.UsedBytes, memory.TotalBytes, network, SystemStatus.GetIdleTime());
    }

    private double? GetCpuUsage()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return null;
        }

        var currentIdle = idle.ToLong();
        var currentKernel = kernel.ToLong();
        var currentUser = user.ToLong();
        if (_lastIdleTime is not { } lastIdle || _lastKernelTime is not { } lastKernel || _lastUserTime is not { } lastUser)
        {
            _lastIdleTime = currentIdle;
            _lastKernelTime = currentKernel;
            _lastUserTime = currentUser;
            return null;
        }

        _lastIdleTime = currentIdle;
        _lastKernelTime = currentKernel;
        _lastUserTime = currentUser;
        var totalDelta = (currentKernel - lastKernel) + (currentUser - lastUser);
        if (totalDelta <= 0)
        {
            return null;
        }

        return Math.Clamp((1d - (currentIdle - lastIdle) / (double)totalDelta) * 100d, 0d, 100d);
    }

    private static (ulong UsedBytes, ulong TotalBytes) GetMemoryUsage()
    {
        var status = new MemoryStatusEx();
        if (!GlobalMemoryStatusEx(status))
        {
            return (0, 0);
        }

        return (status.TotalPhysical - status.AvailablePhysical, status.TotalPhysical);
    }

    private double? GetNetworkRate()
    {
        var counters = new Dictionary<string, (long Received, long Sent)>(StringComparer.OrdinalIgnoreCase);
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            try
            {
                var statistics = adapter.GetIPStatistics();
                counters[adapter.Id] = (statistics.BytesReceived, statistics.BytesSent);
            }
            catch (NetworkInformationException)
            {
            }
        }

        return MeasureNetwork(counters, Environment.TickCount64);
    }

    internal double? MeasureNetwork(Dictionary<string, (long Received, long Sent)> counters, long now)
    {
        var previous = _lastNetwork;
        var elapsed = now - _lastNetworkAt;
        _lastNetwork = counters;
        _lastNetworkAt = now;
        if (previous is null || elapsed <= 0) return null;

        // Counters are cumulative per adapter. A disconnected adapter must
        // not subtract from another adapter's traffic, or vice versa.
        double bytes = 0;
        foreach (var (id, current) in counters)
        {
            if (!previous.TryGetValue(id, out var last) ||
                current.Received < last.Received || current.Sent < last.Sent) return null;
            bytes += current.Received - last.Received;
            bytes += current.Sent - last.Sent;
        }
        return bytes * 1000d / elapsed;
    }
}

public sealed record MonitorSnapshot(double? CpuPercent, ulong UsedMemoryBytes, ulong TotalMemoryBytes, double NetworkBytesPerSecond, TimeSpan IdleTime);
