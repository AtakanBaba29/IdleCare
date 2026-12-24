using System.Runtime.InteropServices;
using System.Text;

namespace IdleCare.Desktop;

internal static class DiskSpaceSnapshot
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string root, StringBuilder name, int length);

    internal static Dictionary<string, long>? Capture()
    {
        try
        {
            var snapshot = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                var volume = new StringBuilder(128);
                // A second drive letter can point to the same volume.
                if (!GetVolumeNameForVolumeMountPoint(drive.Name, volume, volume.Capacity)) return null;
                snapshot.TryAdd(volume.ToString(), drive.TotalFreeSpace);
            }
            return snapshot.Count == 0 ? null : snapshot;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return null;
        }
    }

    internal static long? Delta(Dictionary<string, long>? before, Dictionary<string, long>? after)
    {
        if (before is not { Count: > 0 } || after is null || before.Count != after.Count) return null;
        decimal net = 0;
        foreach (var (volume, free) in before)
        {
            if (!after.TryGetValue(volume, out var current) || current < 0 || free < 0) return null;
            net += current - free;
        }
        return net is >= long.MinValue and <= long.MaxValue ? (long)net : null;
    }

    internal static string Format(long? bytes) => bytes switch
    {
        null => "—",
        0 => "0 B",
        < 0 => "−" + MaintenanceResult.FormatBytes(bytes == long.MinValue ? long.MaxValue : -bytes.Value),
        _ => "+" + MaintenanceResult.FormatBytes(bytes.Value)
    };
}
