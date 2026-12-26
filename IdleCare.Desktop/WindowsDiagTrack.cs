using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using static IdleCare.Desktop.DiagTrackPrivacy;

namespace IdleCare.Desktop;

// Machine-wide control is restricted to one service. No changes to Windows
// diagnostic policies, other services, service permissions or scheduled tasks.
internal sealed class WindowsDiagTrack : IPlatform
{
    private const string BackupKey = @"SOFTWARE\IdleCare\Privacy";
    private const string ValueName = "DiagTrack";
    private const uint ChangeConfig = 2, QueryStatus = 4, StartAccess = 16, StopAccess = 32;
    private const uint Stopped = 1, Running = 4;
    private const uint NoChange = uint.MaxValue;

    public Status Inspect()
    {
        using var handle = Open(QueryStatus);
        using var config = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\DiagTrack")
            ?? throw new InvalidOperationException();
        var mode = config.GetValue("Start") switch
        {
            2 => config.GetValue("DelayedAutoStart") is 1 ? Startup.Delayed : Startup.Automatic,
            3 => Startup.Manual,
            4 => Startup.Disabled,
            _ => throw new InvalidOperationException()
        };
        var active = ReadStatus(handle) switch
        {
            Running => true, Stopped => false, _ => throw new InvalidOperationException()
        };
        using var policy = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection");
        using var mdm = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\PolicyManager\current\device\System");
        var managed = policy?.GetValue("AllowTelemetry") != null || policy?.GetValue("DisableTelemetryOptInSettingsUx") is 1
            || mdm?.GetValue("AllowTelemetry_ProviderSet") is 1;
        return new(new(mode, active), ReadBackup(), managed);
    }

    private static State? ReadBackup()
    {
        using var key = Registry.LocalMachine.OpenSubKey(BackupKey);
        return key?.GetValue(ValueName) switch
        {
            null => null,
            int code and >= 0 and <= 5 => new((Startup)(code / 2), code % 2 == 1),
            _ => throw new InvalidDataException()
        };
    }

    public void Save(State? value)
    {
        if (value is { } state)
        {
            if (state.Mode == Startup.Disabled) throw new InvalidOperationException();
            using var key = Registry.LocalMachine.CreateSubKey(BackupKey, true) ?? throw new IOException();
            key.SetValue(ValueName, 2 * (int)state.Mode + (state.Running ? 1 : 0), RegistryValueKind.DWord);
        }
        else
        {
            using var key = Registry.LocalMachine.OpenSubKey(BackupKey, true);
            key?.DeleteValue(ValueName, false);
        }
        if (ReadBackup() != value) throw new IOException();
    }

    public void Configure(Startup mode)
    {
        using var service = Open(ChangeConfig);
        uint start = mode switch
        {
            Startup.Automatic or Startup.Delayed => 2, Startup.Manual => 3, Startup.Disabled => 4,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        if (!ChangeServiceConfigW(service, NoChange, start, NoChange, 0, 0, 0, 0, 0, 0, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (start != 2) return;
        var delayed = mode == Startup.Delayed ? 1 : 0;
        if (!ChangeServiceConfig2W(service, 3, ref delayed))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public void Run(bool running)
    {
        using var service = Open(QueryStatus | (running ? StartAccess : StopAccess));
        uint target = running ? Running : Stopped;
        if (ReadStatus(service) == target) return;
        bool ok = running ? StartServiceW(service, 0, 0) : ControlService(service, 1, out _);
        if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
        var watch = Stopwatch.StartNew();
        while (ReadStatus(service) != target)
        {
            if (watch.Elapsed >= TimeSpan.FromSeconds(12)) throw new TimeoutException();
            Thread.Sleep(200);
        }
    }

    private static ServiceHandle Open(uint access)
    {
        using var manager = OpenSCManagerW(0, 0, 1);
        if (manager.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var service = OpenServiceW(manager, ValueName, access);
        if (!service.IsInvalid) return service;
        var error = Marshal.GetLastWin32Error();
        service.Dispose();
        throw new Win32Exception(error);
    }

    private static uint ReadStatus(ServiceHandle handle) => QueryServiceStatus(handle, out var status)
        ? status.State : throw new Win32Exception(Marshal.GetLastWin32Error());

    private sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ServiceHandle() : base(true) { }
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeStatus
    {
        internal uint Type, State, Controls, ExitCode, SpecificCode, Checkpoint, WaitHint;
    }

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern ServiceHandle OpenSCManagerW(nint machine, nint database, uint access);
    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenServiceW(ServiceHandle manager, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(ServiceHandle service, out NativeStatus status);
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool ChangeServiceConfigW(ServiceHandle service, uint type, uint start, uint errorControl,
        nint path, nint group, nint tag, nint dependencies, nint account, nint password, nint display);
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool ChangeServiceConfig2W(ServiceHandle service, uint level, ref int delayed);
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool StartServiceW(ServiceHandle service, uint count, nint args);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(ServiceHandle service, uint code, out NativeStatus status);
    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(nint handle);
}
