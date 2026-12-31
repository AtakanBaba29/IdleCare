using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.CSharp.RuntimeBinder;

namespace IdleCare.Desktop;

// Lazy, one snapshot per local source volume and only after a sharing violation.
// The caller never receives a live volume path or elevated backup privileges.
internal sealed class BackupSnapshots : IDisposable
{
    private readonly Dictionary<string, string> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _failures = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Guid> _owned = [];
    private readonly Func<bool> _elevated;
    private object? _service;
    private bool _released;

    internal BackupSnapshots() : this(IsElevated) { }
    internal BackupSnapshots(Func<bool> elevated) => _elevated = elevated;

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal FileStream Open(string path, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_released, this);
        token.ThrowIfCancellationRequested();
        if (!_elevated()) throw BackupWindows.WinError(740);
        if (BackupWindows.Classify(path) != BackupEntryKind.Local) throw BackupWindows.WinError(4350);
        var (mount, volume) = BackupWindows.LocalVolume(path);
        var relative = BackupWindows.Relative(mount, Path.GetFullPath(path));
        if (_failures.TryGetValue(volume, out var reason)) throw new IOException(reason);
        if (!_devices.TryGetValue(volume, out var device))
        {
            try
            {
                device = Create(volume);
                _devices.Add(volume, device);
            }
            catch (Exception ex) when (ex is COMException or RuntimeBinderException or InvalidCastException
                or UnauthorizedAccessException or IOException or NotSupportedException or FormatException)
            {
                _failures[volume] = "VSS · " + ex.Message;
                throw new IOException(_failures[volume], ex);
            }
        }
        token.ThrowIfCancellationRequested();
        return BackupWindows.OpenSnapshot(device, relative);
    }

    private string Create(string volume)
    {
        if (_service is null)
        {
            var type = Type.GetTypeFromProgID("WbemScripting.SWbemLocator") ?? throw BackupWindows.WinError(50);
            dynamic locator = Activator.CreateInstance(type)!;
            _service = locator.ConnectServer(".", @"root\cimv2");
        }
        dynamic services = _service;
        dynamic shadow = services.Get("Win32_ShadowCopy");
        dynamic input = shadow.Methods_.Item("Create").InParameters.SpawnInstance_();
        input.Volume = volume;
        input.Context = "ClientAccessible";
        dynamic result = services.ExecMethod("Win32_ShadowCopy", "Create", input);
        var code = Convert.ToUInt32((object)result.ReturnValue);
        if (code != 0) throw new IOException($"Win32_ShadowCopy.Create ({code})");
        var id = Guid.Parse((string)result.ShadowID);
        // Register ownership before any cancellable or fallible follow-up work.
        _owned.Add(id);
        dynamic item = services.Get(ObjectPath(id));
        string device = item.DeviceObject;
        if (!volume.Equals((string)item.VolumeName, StringComparison.OrdinalIgnoreCase) ||
            !System.Text.RegularExpressions.Regex.IsMatch(device, @"\A\\\\\?\\GLOBALROOT\\Device\\HarddiskVolumeShadowCopy[0-9]+\\?\z",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw BackupWindows.WinError(13);
        return device.TrimEnd('\\');
    }

    private static string ObjectPath(Guid id) => $"Win32_ShadowCopy.ID=\"{id:B}\"";

    internal void Release(Action<string> report)
    {
        if (_released) return;
        _released = true;
        if (_service is null) return;
        dynamic service = _service;
        foreach (var id in _owned)
        {
            try { service.Delete(ObjectPath(id)); }
            catch (COMException ex) when ((uint)ex.HResult == 0x80041002) { } // Already absent
            catch (Exception ex) when (ex is COMException or RuntimeBinderException or UnauthorizedAccessException)
            {
                report($"VSS · {id:B} · {ex.Message}");
            }
        }
        _owned.Clear();
        _devices.Clear();
        _service = null;
    }

    public void Dispose() => Release(message => System.Diagnostics.Trace.TraceWarning(message));
}
