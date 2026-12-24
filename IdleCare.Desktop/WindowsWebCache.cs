using System.Runtime.InteropServices;

namespace IdleCare.Desktop;

// Windows keeps the WebCache database open. Remove only ordinary cached HTTP
// content through its owner. Never enumerate cookies, history or offline groups.
internal static class WindowsWebCache
{
    private const uint Normal = 1;
    private const int NotFound = 2, AccessDenied = 5, InsufficientBuffer = 122, NoMoreItems = 259;
    private const int MaxBuffer = 1024 * 1024;

    internal static bool IsDatabase(string path) =>
        path.EndsWith(@"\Microsoft\Windows\WebCache", StringComparison.OrdinalIgnoreCase);

    internal static bool IsContent(uint type, string? key) => type == Normal
        && Uri.TryCreate(key, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    internal static void Clean(MaintenanceResult result, CancellationToken token)
    {
        var report = Process(Enumerate(token), key => DeleteUrlCacheEntryW(key) ? 0 : Marshal.GetLastWin32Error(), token);
        if (report.Deleted > 0)
        {
            result.DeletedFiles += report.Deleted;
            result.ReclaimedBytes += report.Bytes;
            var text = $"Windows WebCache · Temizlenen önbellek girdisi: {report.Deleted:N0}";
            result.Details.Add(text);
            result.SummaryLines.Add("Temp|S|" + text);
        }
        if (report.Deferred > 0)
            result.Caches.Defer("Windows WebCache", report.Deferred);
        if (report.Errors > 0)
            result.SummaryLines.Add($"Temp|W|Windows WebCache · Temizlenemeyen girdi: {report.Errors:N0}");
    }

    internal static (int Deleted, long Bytes, int Deferred, int Errors) Process(
        IEnumerable<(string Key, long Size)> items, Func<string, int> delete, CancellationToken token)
    {
        int removed = 0, deferred = 0, errors = 0;
        long bytes = 0;
        foreach (var (key, size) in items)
        {
            token.ThrowIfCancellationRequested();
            switch (delete(key))
            {
                case 0: removed++; bytes += size; break;
                // WinINet marks a locked entry for removal when the last user releases it.
                case AccessDenied: deferred++; break;
                case NotFound: break;
                default: errors++; break;
            }
        }
        return (removed, bytes, deferred, errors);
    }

    internal static IEnumerable<(string Key, long Size)> Enumerate(CancellationToken token)
    {
        var handle = IntPtr.Zero;
        uint capacity = 8192;
        var buffer = Marshal.AllocHGlobal((int)capacity);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                uint size = capacity;
                bool found;
                if (handle == IntPtr.Zero)
                {
                    handle = FindFirstUrlCacheEntryExW(IntPtr.Zero, 0, Normal, 0, buffer, ref size, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    found = handle != IntPtr.Zero;
                }
                else found = FindNextUrlCacheEntryExW(handle, buffer, ref size, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (!found)
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error is NotFound or NoMoreItems) yield break;
                    if (error == InsufficientBuffer && size > capacity && size <= MaxBuffer)
                    {
                        buffer = Marshal.ReAllocHGlobal(buffer, (IntPtr)size);
                        capacity = size;
                        continue;
                    }
                    throw new IOException($"Windows WebCache ({error})");
                }
                var entry = Marshal.PtrToStructure<EntryHeader>(buffer);
                if (entry.Type != Normal || entry.LocalFile == IntPtr.Zero || entry.High > int.MaxValue) continue;
                var key = Marshal.PtrToStringUni(entry.Key);
                if (IsContent(entry.Type, key)) yield return (key!, ((long)entry.High << 32) | entry.Low);
            }
        }
        finally
        {
            if (handle != IntPtr.Zero) FindCloseUrlCache(handle);
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EntryHeader
    {
        public uint Size;
        public IntPtr Key, LocalFile;
        public uint Type, UseCount, HitRate, Low, High;
    }

    [DllImport("wininet.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr FindFirstUrlCacheEntryExW(IntPtr pattern, uint flags, uint filter, long group,
        IntPtr item, ref uint size, IntPtr attributes, IntPtr attributeSize, IntPtr reserved);
    [DllImport("wininet.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool FindNextUrlCacheEntryExW(IntPtr handle, IntPtr item, ref uint size,
        IntPtr attributes, IntPtr attributeSize, IntPtr reserved);
    [DllImport("wininet.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool DeleteUrlCacheEntryW(string key);
    [DllImport("wininet.dll", ExactSpelling = true)]
    private static extern bool FindCloseUrlCache(IntPtr handle);
}
