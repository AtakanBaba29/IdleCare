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
    private long _lastNetworkBytes;
    private DateTimeOffset? _lastNetworkAt;

    internal (double? CpuPercent, double NetworkBytesPerSecond) GetLoad() =>
        (GetCpuUsage(), GetNetworkRate());

    public MonitorSnapshot GetSnapshot()
    {
        var cpu = GetCpuUsage();
        var memory = GetMemoryUsage();
        var network = GetNetworkRate();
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

    private double GetNetworkRate()
    {
        long currentBytes = 0;
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            try
            {
                var statistics = adapter.GetIPStatistics();
                currentBytes += statistics.BytesReceived + statistics.BytesSent;
            }
            catch (NetworkInformationException)
            {
            }
        }

        var now = DateTimeOffset.UtcNow;
        if (_lastNetworkAt is not { } lastTime)
        {
            _lastNetworkAt = now;
            _lastNetworkBytes = currentBytes;
            return 0;
        }

        var elapsedSeconds = (now - lastTime).TotalSeconds;
        var rate = elapsedSeconds > 0 ? Math.Max(0, currentBytes - _lastNetworkBytes) / elapsedSeconds : 0;
        _lastNetworkAt = now;
        _lastNetworkBytes = currentBytes;
        return rate;
    }
}

public sealed record MonitorSnapshot(double? CpuPercent, ulong UsedMemoryBytes, ulong TotalMemoryBytes, double NetworkBytesPerSecond, TimeSpan IdleTime);
