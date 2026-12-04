using System.Runtime.InteropServices;

namespace IdleCare.Desktop;

internal static class GameActivityDetector
{
    private const uint MonitorDefaultToNearest = 2;
    private static readonly HashSet<string> ShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "SearchHost", "SearchApp", "StartMenuExperienceHost", "ShellExperienceHost", "LockApp", "dwm", "IdleCare"
    };
    private static readonly HashSet<string> KnownGameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "RobloxPlayerBeta", "RobloxStudioBeta", "FortniteClient-Win64-Shipping", "VALORANT-Win64-Shipping",
        "cs2", "GTA5", "Minecraft.Windows", "Minecraft", "Overwatch", "Overwatch2", "RocketLeague", "r5apex",
        "RainbowSix", "Destiny2", "GenshinImpact"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(IntPtr window, out NativeRect rectangle);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    public static bool IsFullscreenGameForeground()
    {
        try
        {
            var window = GetForegroundWindow();
            if (window == IntPtr.Zero || !GetWindowRect(window, out var rectangle)) return false;
            GetWindowThreadProcessId(window, out var processId);
            if (processId == 0) return false;
            using var process = System.Diagnostics.Process.GetProcessById((int)processId);
            if (KnownGameProcesses.Contains(process.ProcessName)) return true;
            if (ShellProcesses.Contains(process.ProcessName)) return false;

            var monitor = MonitorFromWindow(window, MonitorDefaultToNearest);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return false;

            const int tolerance = 3;
            var screen = info.Monitor;
            var width = rectangle.Right - rectangle.Left;
            var height = rectangle.Bottom - rectangle.Top;
            return width >= 800 && height >= 450 &&
                   rectangle.Left <= screen.Left + tolerance && rectangle.Top <= screen.Top + tolerance &&
                   rectangle.Right >= screen.Right - tolerance && rectangle.Bottom >= screen.Bottom - tolerance;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
