using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace IdleCare.Desktop;

internal static class BackupWindows
{
    private const string VolumePrefix = @"\\?\Volume";
    private const int MaxPath = 32768;
    private const uint OpenExisting = 3;
    private const uint ShareAll = 7;
    private const uint OpenNoRecall = 0x00100000;
    private const uint OpenReparse = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const uint Sequential = 0x08000000;
    private const uint GenericRead = 0x80000000;

    private static readonly Dictionary<string, Guid> KnownFolders = new(StringComparer.Ordinal)
    {
        ["Desktop"] = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"),
        ["PublicDesktop"] = new("C4AA340D-F20F-4863-AFEF-F87EF2E6BA25"),
        ["Documents"] = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"),
        ["Downloads"] = new("374DE290-123F-4565-9164-39C4925E467B"),
        ["Pictures"] = new("33E28130-4E1E-4676-835A-98395C3BC3BB")
    };

    internal static string ResolveSource(string key)
    {
        if (!KnownFolders.TryGetValue(key, out var id)) return Absolute(key);
        // Ask the shell on every run. Do not create a missing redirected folder.
        int hr = SHGetKnownFolderPath(in id, 0x4000, 0, out var buffer);
        try
        {
            if (hr < 0) throw new IOException(Marshal.GetExceptionForHR(hr)?.Message ?? key, hr);
            return Absolute(Marshal.PtrToStringUni(buffer) ?? "");
        }
        finally { Marshal.FreeCoTaskMem(buffer); }
    }

    // Retain shell identities when a removed default folder is selected again.
    // A redirected Downloads folder must remain eligible for the download guard.
    internal static string SourceKey(string selectedPath, Func<string, string>? resolve = null,
        Func<string, string?>? mapping = null)
    {
        var path = ExpandMapping(Absolute(selectedPath), mapping);
        resolve ??= ResolveSource;
        foreach (var key in BackupOptions.KnownSources.OrderByDescending(key => key == "Downloads"))
        {
            try
            {
                var known = resolve(key);
                if (path.Equals(known, StringComparison.Ordinal) ||
                    (IsNetwork(path) && Path.IsPathFullyQualified(known) &&
                     path.Equals(ExpandMapping(known, mapping), StringComparison.Ordinal))) return key;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // An unavailable unrelated known folder does not block a custom source.
            }
        }
        return path;
    }

    // A mapping created by Explorer may be absent from the elevated worker's logon session.
    private static string? NetworkRoot(string root)
    {
        if (GetDriveTypeW(root) != 4) return null;
        int size = MaxPath;
        var network = new StringBuilder(size);
        int error = WNetGetConnectionW(root[..2], network, ref size);
        if (error != 0) throw WinError(error);
        return network.ToString();
    }

    private static string ExpandMapping(string path, Func<string, string?>? mapping = null)
    {
        if (IsNetwork(path)) return path;
        var root = Path.GetPathRoot(path)!;
        if ((mapping ?? NetworkRoot)(root) is not { } mapped) return path;
        var unc = Absolute(mapped);
        if (!IsNetwork(unc)) throw WinError(53);
        return Path.Combine(unc, path[root.Length..]);
    }

    internal static string StoreTarget(string selectedPath)
    {
        var path = ExpandMapping(Absolute(selectedPath));
        if (IsNetwork(path)) return path;
        var (mount, volume) = LocalVolume(path);
        return volume + Relative(mount, path);
    }

    internal static string ResolveTarget(string stored)
    {
        if (!stored.StartsWith(VolumePrefix, StringComparison.OrdinalIgnoreCase)) return Absolute(stored);
        var (volume, suffix) = SplitVolume(stored);
        var names = new char[MaxPath];
        if (!GetVolumePathNamesForVolumeNameW(volume, names, names.Length, out _))
            throw WinError(Marshal.GetLastWin32Error());
        foreach (var mount in new string(names).Split('\0', StringSplitOptions.RemoveEmptyEntries).OrderBy(x => x.Length))
        {
            if (GetVolumeId(mount).Equals(volume, StringComparison.OrdinalIgnoreCase))
                return Path.Combine(mount, suffix);
        }
        throw WinError(21);
    }

    internal static (string Volume, string Suffix) SplitVolume(string stored)
    {
        var split = stored.IndexOf('\\', VolumePrefix.Length);
        if (split < 0 || !stored.StartsWith(VolumePrefix, StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(stored[VolumePrefix.Length..split], "B", out var id))
            throw WinError(123);
        var suffix = stored[(split + 1)..];
        if (suffix.Contains('/') || suffix.Contains(':') || Path.IsPathRooted(suffix) ||
            suffix.Split('\\').Any(part => part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.')))
            throw WinError(123);
        return (VolumePrefix + id.ToString("B") + "\\", suffix);
    }

    internal static bool? SameDisk(string source, string target)
    {
        try
        {
            if (IsNetwork(source) || IsNetwork(target)) return null;
            var a = LocalVolume(source).Volume;
            var b = LocalVolume(target).Volume;
            if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return true;
            var first = DiskNumbers(a);
            var second = DiskNumbers(b);
            return first.Count == 0 || second.Count == 0 ? null : first.Overlaps(second);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static HashSet<uint> DiskNumbers(string volume)
    {
        using var handle = CreateFileW(volume.TrimEnd('\\'), 0, ShareAll, 0, OpenExisting, 0, 0);
        var data = new byte[4096];
        // IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS. Both structs are aligned to 8 bytes on x64.
        if (handle.IsInvalid || !DeviceIoControl(handle, 0x560000, 0, 0, data, data.Length, out var bytes, 0) || bytes < 8)
            return [];
        var count = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (count > (bytes - 8) / 24) return [];
        var disks = new HashSet<uint>();
        for (int i = 0; i < count; i++)
            disks.Add(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8 + 24 * i)));
        return disks;
    }

    internal static long FreeBytes(string directory)
    {
        var path = Extended(Absolute(directory));
        if (!GetDiskFreeSpaceExW(Path.EndsInDirectorySeparator(path) ? path : path + "\\", out ulong free, 0, 0))
            throw WinError(Marshal.GetLastWin32Error());
        return (long)Math.Min((ulong)long.MaxValue, free);
    }

    internal static (string Mount, string Volume) LocalVolume(string path)
    {
        if (IsNetwork(path)) throw WinError(50);
        var name = new StringBuilder(MaxPath);
        if (!GetVolumePathNameW(Extended(path), name, name.Capacity)) throw WinError(Marshal.GetLastWin32Error());
        var mount = name.ToString();
        if (mount.StartsWith(@"\\?\", StringComparison.Ordinal)) mount = mount[4..];
        return (mount, GetVolumeId(mount));
    }

    private static string GetVolumeId(string mount)
    {
        var volume = new StringBuilder(80);
        if (!GetVolumeNameForVolumeMountPointW(mount, volume, volume.Capacity)) throw WinError(Marshal.GetLastWin32Error());
        return volume.ToString();
    }

    internal static string Relative(string root, string path)
    {
        if (Path.TrimEndingDirectorySeparator(path).Equals(Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase))
            return "";
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Path.EndsInDirectorySeparator(root))
            throw WinError(123);
        return path[root.Length..];
    }

    private static bool IsNetwork(string path) => path.StartsWith(@"\\", StringComparison.Ordinal);

    private static string Absolute(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw WinError(123);
        var value = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (value.StartsWith(@"\\?\", StringComparison.Ordinal) || value.StartsWith(@"\\.\", StringComparison.Ordinal) ||
            value.AsSpan().IndexOfAny('\0', '?', '*') >= 0 || value.AsSpan(IsNetwork(value) ? 0 : 2).Contains(':'))
            throw WinError(123);
        if (IsNetwork(value) && Path.GetPathRoot(value)!.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length != 2)
            throw WinError(123);
        return value;
    }

    private static string Extended(string path) => path.Length < 248 ? path :
        IsNetwork(path) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;

    internal static BackupEntryKind Classify(string path) => Inspect(Extended(Absolute(path)));

    private static BackupEntryKind Inspect(string path)
    {
        // RECALL_ON_OPEN is only reported by directory enumeration. Inspect the
        // directory entry without opening the file or dereferencing its target.
        if (!Path.EndsInDirectorySeparator(path))
        {
            var search = FindFirstFileExW(path, 1, out var row, 0, 0, 0);
            if (search != -1)
            {
                FindClose(search);
                if ((row.Attributes & 0x00040000) != 0) return BackupEntryKind.Cloud;
                return ClassifyAttributes(row.Attributes, row.Tag);
            }
            int error = Marshal.GetLastWin32Error();
            if (error is not (1 or 50 or 87)) throw WinError(error);
        }
        // UNC roots and some filesystem providers have no enumerable entry.
        using var metadata = CreateFileW(path, 0, ShareAll, 0, OpenExisting, OpenNoRecall | OpenReparse | BackupSemantics, 0);
        return Inspect(metadata);
    }

    private static BackupEntryKind Inspect(SafeFileHandle handle)
    {
        if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, 9, out var info, 8))
            throw WinError(Marshal.GetLastWin32Error());
        return ClassifyAttributes(info.Attributes, info.Tag);
    }

    internal static BackupEntryKind ClassifyAttributes(uint attributes, uint tag)
    {
        // Reparse tags for IO_REPARSE_TAG_CLOUD and _1 ... _F are not links.
        // Decline unknown redirects, including junctions, symlinks and app execution aliases.
        if ((attributes & 0x400) != 0 && (tag & ~0x0000F000u) != 0x9000001A)
            return BackupEntryKind.Link;
        return (attributes & (0x00400000 | 0x00001000)) != 0
            ? BackupEntryKind.Cloud : BackupEntryKind.Local;
    }

    internal static FileStream OpenLocal(string path) => OpenData(Extended(Absolute(path)));

    internal static FileStream OpenSnapshot(string device, string relative)
    {
        // The live tree can change after a snapshot. Check its independent parents too.
        var parts = relative.Split('\\');
        var path = device;
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] is "" or "." or ".." || parts[i].AsSpan().IndexOfAny(':', '/', '*') >= 0 || parts[i].Contains('?'))
                throw WinError(123);
            path += "\\" + parts[i];
            if (i + 1 < parts.Length && Inspect(path) != BackupEntryKind.Local) throw WinError(4350);
        }
        return OpenData(path);
    }

    private static FileStream OpenData(string nativePath)
    {
        if (Inspect(nativePath) != BackupEntryKind.Local) throw WinError(4350);
        var data = CreateFileW(nativePath, GenericRead, 1, 0, OpenExisting, Sequential | OpenReparse | OpenNoRecall, 0);
        try
        {
            // Repeat the guard on the actual read handle in case attributes changed between opens.
            if (Inspect(data) != BackupEntryKind.Local) throw WinError(4350);
            return new FileStream(data, FileAccess.Read, 65536);
        }
        catch { data.Dispose(); throw; }
    }

    internal static Exception WinError(int error)
    {
        var native = new Win32Exception(error);
        return error switch
        {
            2 => new FileNotFoundException(native.Message),
            3 => new DirectoryNotFoundException(native.Message),
            5 => new UnauthorizedAccessException(native.Message, native),
            _ => new IOException(native.Message, unchecked((int)0x80070000) | (error & 0xffff))
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTag { public uint Attributes, Tag; }

    [StructLayout(LayoutKind.Explicit, Size = 592)]
    private struct FindData
    {
        [FieldOffset(0)] public uint Attributes;
        [FieldOffset(36)] public uint Tag;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint FindFirstFileExW(string path, int infoLevel, out FindData result, int searchOp, nint filter, int flags);
    [DllImport("kernel32.dll")]
    private static extern bool FindClose(nint search);
    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint buffer);
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetGetConnectionW(string name, StringBuilder remote, ref int length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetDriveTypeW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathNameW(string path, StringBuilder volume, int length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string path, StringBuilder name, int length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathNamesForVolumeNameW(string name, [Out] char[] paths, int length, out int needed);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDiskFreeSpaceExW(string dir, out ulong free, nint total, nint totalFree);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint mode, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int type, out AttributeTag data, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, nint input, int inputLength,
        [Out] byte[] output, int outputLength, out int returned, nint overlapped);
}
