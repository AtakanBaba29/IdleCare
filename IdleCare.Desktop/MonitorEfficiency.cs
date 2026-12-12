using System.Runtime.InteropServices;

namespace IdleCare.Desktop;

// Only the scheduled monitor changes these hints, and only while it waits.
// Leave the working set to Windows. Never evict pages or force a GC on a timer.
internal sealed class MonitorEfficiency : IDisposable
{
    private const int MemoryPriority = 0, PowerThrottling = 4;
    private const uint Low = 2, ExecutionSpeed = 1;
    private static readonly nint Self = -1; // Current process pseudo-handle.

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerState
    {
        public uint Version, ControlMask, StateMask;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetProcessInformation")]
    private static extern bool ReadMemory(nint process, int kind, out uint value, uint size);
    [DllImport("kernel32.dll", EntryPoint = "SetProcessInformation")]
    private static extern bool WriteMemory(nint process, int kind, in uint value, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetProcessInformation")]
    private static extern bool ReadPower(nint process, int kind, ref PowerState value, uint size);
    [DllImport("kernel32.dll", EntryPoint = "SetProcessInformation")]
    private static extern bool WritePower(nint process, int kind, in PowerState value, uint size);

    private uint _memory;
    private PowerState _power;
    private bool _waiting, _memoryChanged, _powerChanged;

    internal MonitorEfficiency() => SetWaiting(true);

    internal void SetWaiting(bool waiting)
    {
        if (_waiting == waiting) return;
        _waiting = waiting;
        const uint powerSize = 3 * sizeof(uint);
        if (!waiting)
        {
            if (_memoryChanged) WriteMemory(Self, MemoryPriority, _memory, sizeof(uint));
            if (_powerChanged) WritePower(Self, PowerThrottling, _power, powerSize);
            return;
        }

        _memoryChanged = ReadMemory(Self, MemoryPriority, out _memory, sizeof(uint))
            && _memory > Low && WriteMemory(Self, MemoryPriority, Low, sizeof(uint));
        _powerChanged = false;
        _power = new PowerState { Version = 1 };
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299)
            && ReadPower(Self, PowerThrottling, ref _power, powerSize)
            && (_power.ControlMask & ExecutionSpeed) == 0)
        {
            var eco = _power;
            eco.ControlMask |= ExecutionSpeed;
            eco.StateMask |= ExecutionSpeed;
            _powerChanged = WritePower(Self, PowerThrottling, eco, powerSize);
        }
    }

    public void Dispose() => SetWaiting(false);
}
