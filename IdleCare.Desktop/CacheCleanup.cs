using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace IdleCare.Desktop;

// Most locks are retried only within this maintenance pass. Only known shader
// cache entries with a verified file identity can be retried by the monitor.
internal sealed partial class CacheCleanup
{
    private readonly HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Pending> _pending = [];
    internal ShaderQueue? FollowUp { get; set; }
    private readonly Dictionary<string, int> _onClose = [];
    private long _lastPass;
    private int _passes;
    private int _extraFiles;
    private long _extraBytes;

    internal bool Visit(string folder) => _folders.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
    internal int PendingCount => _pending.Sum(p => p.Count);
    internal int OnCloseCount => _onClose.Values.Sum();
    internal void Defer(string label, int count = 1) => _onClose[label] = _onClose.GetValueOrDefault(label) + count;

    // Limit live cleanup to standalone cache entries. Databases, sessions, indexes,
    // journals and multi-file caches in a running app must stay consistent.
    private static bool ExplorerCache(string path)
    {
        if (Path.GetDirectoryName(path) is not { } folder ||
            !folder.EndsWith(@"\Microsoft\Windows\Explorer", StringComparison.OrdinalIgnoreCase)) return false;
        var name = Path.GetFileName(path);
        return (name.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("iconcache_", StringComparison.OrdinalIgnoreCase)) && name.EndsWith(".db", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool LiveEntry(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return ExplorerCache(path) || extension is ".cache" or ".nvph" or ".nvgl" or ".shader" or ".dxcache"
            || (extension is ".jpg" or ".jpeg" or ".webp" or ".png" or ".bmp"
                && string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "thumbnails", StringComparison.OrdinalIgnoreCase));
    }

    internal void Clean(string label, FileInfo file, bool running, MaintenanceResult result, Func<bool>? browserEligible = null)
    {
        if (running && !LiveEntry(file.FullName)) return;
        var pending = new Pending(label, file.FullName, null) { BrowserEligible = browserEligible };
        if (TryClean(pending, result, out var error)) return;
        if (error is 32 or 33 or 1224 && _pending.Count < 256)
        {
            // A metadata-only handle can normally read the identity even under a sharing lock.
            using var probe = Open(file.FullName, ReadAttributes, FileShare.ReadWrite | FileShare.Delete);
            if (!probe.IsInvalid && Snapshot(probe) is { } stamp && file.Length == stamp.Length
                && file.LastWriteTimeUtc.ToFileTimeUtc() == stamp.Written)
            {
                _pending.Add(pending with { Original = stamp });
                if (_lastPass == 0) _lastPass = Environment.TickCount64;
                return;
            }
        }
        Report(label, result, error);
    }

    internal void Retry(MaintenanceResult result, CancellationToken token, bool final)
    {
        token.ThrowIfCancellationRequested();
        if (!final && (_pending.Count == 0 || _passes >= 3 || Environment.TickCount64 - _lastPass < 2000)) return;
        _lastPass = Environment.TickCount64;
        _passes++;
        List<Pending> locked = [];
        var browserChecks = new Dictionary<Func<bool>, bool>();
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            token.ThrowIfCancellationRequested();
            var pending = _pending[i];
            if (pending.BrowserEligible is { } eligible)
            {
                // Recheck each profile once per pass. Site state may change while a file is locked.
                if (!browserChecks.TryGetValue(eligible, out var allowed))
                {
                    browserChecks[eligible] = allowed = eligible();
                    if (!allowed)
                        result.Details.Add($"{pending.Label} · Oturum verilerini korumak için atlanan profil: 1");
                }
                if (!allowed) { _pending.RemoveAt(i); continue; }
            }
            if (!CleanupScope.CanScan(Path.GetDirectoryName(pending.Path)!))
            {
                _pending.RemoveAt(i);
                continue;
            }
            var count = result.DeletedFiles;
            var bytes = result.ReclaimedBytes;
            if (!TryClean(pending, result, out var error))
            {
                if (error is 32 or 33 or 1224)
                {
                    if (!final) continue;
                    locked.Add(pending);
                }
                else for (var n = 0; n < pending.Count; n++) Report(pending.Label, result, error);
            }
            _extraFiles += result.DeletedFiles - count;
            _extraBytes += result.ReclaimedBytes - bytes;
            _pending.RemoveAt(i);
        }
        if (!final) return;
        token.ThrowIfCancellationRequested();
        if (locked.Count > 0)
        {
            var scheduled = FollowUp?.Save(locked) ?? [];
            foreach (var pending in locked.Except(scheduled))
                for (var n = 0; n < pending.Count; n++) Report(pending.Label, result, 32);
            foreach (var group in scheduled.GroupBy(item => item.Label))
            {
                var note = $"{group.Key} · Windows kullanıyor, arka planda yeniden denenecek ({group.Sum(item => item.Count):N0})";
                result.Details.Add(note);
                result.SummaryLines.Add("Temp|I|" + note);
            }
        }
        if (_extraFiles > 0)
        {
            result.Details.Add($"Bakım sırasında kilidi açılıp temizlenen önbellek dosyaları: {_extraFiles:N0} ({MaintenanceResult.FormatBytes(_extraBytes)})");
            if (_summaryIndex >= 0) result.SummaryLines[_summaryIndex] = Summary();
        }
        foreach (var (label, count) in _onClose)
        {
            var note = $"{label} · Dosya serbest bırakıldığında Windows silecek ({count:N0})";
            result.Details.Add(note);
            result.SummaryLines.Add("AtlananDosyalar|I|" + note);
        }
    }

    private int _summaryIndex = -1;
    private int _initialFiles;
    private long _initialBytes;
    internal void RecordSummary(MaintenanceResult result, int files, long bytes)
    {
        _initialFiles = files;
        _initialBytes = bytes;
        _summaryIndex = result.SummaryLines.Count;
        result.SummaryLines.Add(Summary());
    }
    private string Summary() => $"Temp|S|Dosya ve önbellek temizliği: {_initialFiles + _extraFiles:N0} dosya işlendi ({MaintenanceResult.FormatBytes(_initialBytes + _extraBytes)}).";

    private static void Report(string label, MaintenanceResult result, int error)
    {
        if (error is not (2 or 3)) result.SkipFile(label, error);
    }

    internal sealed record Pending(string Label, string Path, Stamp? Original, Stamp[]? Blocks = null)
    {
        internal Func<bool>? BrowserEligible { get; init; }
        internal int Count => Blocks?.Length ?? 1;
    }
    internal readonly record struct Stamp(uint Volume, uint High, uint Low, long Created, long Written, long Length);
    private const uint Delete = 0x10000, ReadAttributes = 0x80;

    private bool TryClean(Pending item, MaintenanceResult result, out int error)
    {
        if (item.Blocks is not null) return TryWebView(item, result, out error);
        // Only recognized disposable shaders and Explorer caches may have a writer.
        var disposable = NvidiaShader(item.Path) || ExplorerCache(item.Path);
        // Windows must explicitly grant DELETE access. Never close another process's handle.
        var handle = Open(item.Path, Delete | ReadAttributes, FileShare.None);
        var shared = false;
        error = handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
        if (error == 32 && item.BrowserEligible == null && LiveEntry(item.Path))
        {
            handle.Dispose();
            handle = Open(item.Path, Delete | ReadAttributes, disposable ? Shared : FileShare.Read);
            error = handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
            shared = true;
        }
        using (handle)
        {
            if (handle.IsInvalid) return false;
            if (Snapshot(handle) is not { } stamp || item.Original is { } original && original != stamp)
                return true; // Replaced, modified, linked or no longer a regular file.
            // FILE_DISPOSITION_INFO on this exact handle; never delete by name after checking it.
            int remove = 1;
            if (!SetFileInformationByHandle(handle, 4, ref remove, sizeof(int)) &&
                !TryRemoveReadOnly(handle, shared, out error))
            {
                int disposition = error;
                error = disposition == 5 && disposable
                    ? ShaderDispositionError(handle, disposition) : disposition;
                return false;
            }
            if (shared)
                Defer(item.Label);
            else
            {
                result.DeletedFiles++;
                result.ReclaimedBytes += stamp.Length;
            }
            return true;
        }
    }

    private static bool TryRemoveReadOnly(SafeFileHandle handle, bool shared, out int error)
    {
        error = Marshal.GetLastWin32Error();
        if (error != 5 || !GetFileInformationByHandle(handle, out var info) || info.Links != 1 ||
            (info.Attributes & (FileAttributes.Directory | FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) != FileAttributes.ReadOnly)
            return false;
        // Only use the read-only exception after exclusive access is established.
        // Otherwise retry by identity after the last reader releases its handle.
        if (shared) { error = 32; return false; }
        // FileDispositionInfoEx, DELETE | IGNORE_READONLY_ATTRIBUTE. No ACL or attribute changes.
        int flags = 0x11;
        if (SetFileInformationByHandle(handle, 21, ref flags, sizeof(int))) return true;
        error = Marshal.GetLastWin32Error();
        return false;
    }

    private static Stamp? Snapshot(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info) || info.Links != 1 ||
            (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return null;
        return new(info.Volume, info.IdHigh, info.IdLow, info.Created, info.Written, ((long)info.SizeHigh << 32) | info.SizeLow);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct HandleInfo
    {
        public FileAttributes Attributes;
        public long Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IdHigh, IdLow;
    }

    private static SafeFileHandle Open(string path, uint access, FileShare share) =>
        CreateFileW(path, access, share, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero); // OPEN_EXISTING, OPEN_REPARSE_POINT

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out HandleInfo info);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int type, ref int remove, uint size);
}
