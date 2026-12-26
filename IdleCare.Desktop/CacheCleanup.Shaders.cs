using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace IdleCare.Desktop;

internal sealed partial class CacheCleanup
{
    private const FileShare Shared = FileShare.ReadWrite | FileShare.Delete;
    private static readonly string[] BlockNames = ["index", "data_0", "data_1", "data_2", "data_3"];

    private static int ShaderDispositionError(SafeFileHandle handle, int error)
    {
        // DELETE was already granted. NTFS can return ACCESS_DENIED at disposition
        // time for a mapped view. Keep true read-only and open errors separate.
        if (error == 5 && GetFileInformationByHandle(handle, out var info)
            && (info.Attributes & FileAttributes.ReadOnly) == 0) return 1224;
        return error;
    }

    private static bool NvidiaShader(string path)
    {
        var folder = Path.GetDirectoryName(path);
        var name = Path.GetFileNameWithoutExtension(path);
        return folder is not null && Path.GetFileName(folder).Equals("DXCache", StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetFileName(Path.GetDirectoryName(folder)), "NVIDIA", StringComparison.OrdinalIgnoreCase)
            && Path.GetExtension(path).Equals(".nvph", StringComparison.OrdinalIgnoreCase)
            && name.Length == 16 && name.All(Uri.IsHexDigit);
    }

    internal static bool WebViewShaderFolder(string path) =>
        Path.GetFileName(path).Equals("ShaderCache", StringComparison.OrdinalIgnoreCase)
        && string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "EBWebView", StringComparison.OrdinalIgnoreCase);

    private static bool ExactSet(string folder)
    {
        var names = Directory.EnumerateFileSystemEntries(folder).Take(BlockNames.Length + 1)
            .Select(Path.GetFileName).ToArray();
        return names.Length == BlockNames.Length && BlockNames.All(n => names.Contains(n, StringComparer.Ordinal));
    }

    internal void CleanWebView(string label, string folder, MaintenanceResult result)
    {
        try
        {
            if (!ExactSet(folder)) return;
            var stamps = new Stamp[BlockNames.Length];
            for (int i = 0; i < BlockNames.Length; i++)
            {
                using var probe = Open(Path.Combine(folder, BlockNames[i]), ReadAttributes, Shared);
                if (probe.IsInvalid || Snapshot(probe) is not { } stamp) return;
                stamps[i] = stamp;
            }
            var pending = new Pending(label, Path.Combine(folder, BlockNames[0]), null, stamps);
            if (TryWebView(pending, result, out var error)) return;
            if (error is 32 or 33 or 1224 && _pending.Count < 256)
            {
                _pending.Add(pending);
                if (_lastPass == 0) _lastPass = Environment.TickCount64;
                return;
            }
            foreach (var _ in stamps) Report(label, result, error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { result.SkipFile(label, ex); }
    }

    // Only the five standard shader blocks are eligible. Keep all handles until
    // the whole set has passed validation. A rejected disposition is rolled back
    // before closing any handle. Never unlink live databases or arbitrary indexes.
    private bool TryWebView(Pending item, MaintenanceResult result, out int error)
    {
        error = 0;
        var folder = Path.GetDirectoryName(item.Path)!;
        var handles = new List<SafeFileHandle>(BlockNames.Length);
        var shared = false;
        try
        {
            if (!ExactSet(folder)) return true;
            for (int i = 0; i < BlockNames.Length; i++)
            {
                var path = Path.Combine(folder, BlockNames[i]);
                var handle = Open(path, Delete | ReadAttributes, FileShare.None);
                if (handle.IsInvalid && Marshal.GetLastWin32Error() == 32)
                {
                    handle.Dispose();
                    handle = Open(path, Delete | ReadAttributes, Shared);
                    shared = true;
                }
                if (handle.IsInvalid)
                {
                    error = Marshal.GetLastWin32Error();
                    handle.Dispose();
                    return false;
                }
                handles.Add(handle);
                if (Snapshot(handle) != item.Blocks![i]) return true;
            }

            for (var i = 0; i < handles.Count; i++)
            {
                int remove = 1;
                if (SetFileInformationByHandle(handles[i], 4, ref remove, sizeof(int)) ||
                    TryRemoveReadOnly(handles[i], shared, out error)) continue;
                error = ShaderDispositionError(handles[i], error);
                remove = 0;
                for (var j = 0; j < i; j++)
                    if (!SetFileInformationByHandle(handles[j], 4, ref remove, sizeof(int))) error = 5;
                return false;
            }
            if (shared) Defer(item.Label, handles.Count);
            else
            {
                result.DeletedFiles += handles.Count;
                result.ReclaimedBytes += item.Blocks!.Sum(x => x.Length);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.HResult & 0xffff;
            return false;
        }
        finally { foreach (var handle in handles) handle.Dispose(); }
    }
}
