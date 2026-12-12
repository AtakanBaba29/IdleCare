using System.Runtime.InteropServices;

namespace IdleCare.Desktop;

public static class SystemStatus
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo lastInputInfo);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out NativePowerStatus status);

    internal static bool? BatteryPresent(byte flags, byte percentage) =>
        flags == byte.MaxValue ? (percentage <= 100 ? true : null) : (flags & 128) == 0;

    internal static bool? GetBatteryPresence() =>
        GetSystemPowerStatus(out var status) ? BatteryPresent(status.BatteryFlag, status.BatteryLifePercent) : null;

    public static (bool OnBattery, int? BatteryPercent)? GetPowerStatus()
    {
        if (!GetSystemPowerStatus(out var status)) return null;
        var present = BatteryPresent(status.BatteryFlag, status.BatteryLifePercent) == true;
        return (present && status.AcLineStatus == 0,
            present && status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : null);
    }

    public static (string Root, long FreeBytes)? GetSystemDriveSpace()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            if (string.IsNullOrWhiteSpace(root)) return null;
            var drive = new DriveInfo(root);
            return drive.IsReady ? (drive.Name, drive.AvailableFreeSpace) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
    }

    public static TimeSpan GetIdleTime()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info))
        {
            return TimeSpan.Zero;
        }

        var elapsedMilliseconds = unchecked((uint)Environment.TickCount - info.Time);
        return TimeSpan.FromMilliseconds(elapsedMilliseconds);
    }

    public static string GetSystemSummary()
    {
        var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        var freeGb = drive.AvailableFreeSpace / 1024d / 1024d / 1024d;
        var totalGb = drive.TotalSize / 1024d / 1024d / 1024d;
        return $"{drive.Name} • {freeGb:N1} GB free of {totalGb:N1} GB";
    }
}
