using System.Runtime.InteropServices;

namespace IdleCare.Desktop;

// The monitor must not initialize either desktop UI framework to host an icon.
internal static class TrayNative
{
    internal const uint Add = 0, Modify = 1, Delete = 2, SetFocus = 3, SetVersion = 4;
    internal const uint Close = 0x10, Destroy = 2, Timer = 0x113, ContextMenu = 0x7b,
        Select = 0x400, KeySelect = 0x401, MouseMove = 0x200, Callback = 0x8001;
    internal const int IconId = 1;
    internal delegate nint WindowProc(nint window, uint message, nuint wParam, nint lParam);
    internal delegate bool EnumProc(nint window, nint data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WindowClass
    {
        public uint Style;
        public WindowProc Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background, MenuName;
        public string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Point { internal int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public Point Position;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct IconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    internal static uint NotifySize => (uint)Marshal.SizeOf<IconData>();

    // Build a 32-bit RT_ICON. Its DIB is bottom-up and the height includes
    // the DWORD-aligned monochrome mask that follows the color bitmap.
    internal static nint CreateTrayIcon(byte[] pixels, int size)
    {
        if (size is < 16 or > 96 || pixels.Length != size * size * 4) throw new ArgumentException(nameof(pixels));
        int stride = size * 4, mask = (size + 31) / 32 * 4;
        var data = new byte[40 + size * (stride + mask)];
        BitConverter.TryWriteBytes(data.AsSpan(), 40);
        BitConverter.TryWriteBytes(data.AsSpan(4), size);
        BitConverter.TryWriteBytes(data.AsSpan(8), size * 2);
        data[12] = 1;
        data[14] = 32;
        for (int y = 0; y < size; y++)
        {
            int source = (size - y - 1) * stride;
            Buffer.BlockCopy(pixels, source, data, 40 + y * stride, stride);
            for (int x = 0; x < size; x++)
                if (pixels[source + x * 4 + 3] == 0)
                    data[40 + pixels.Length + y * mask + x / 8] |= (byte)(0x80 >> (x % 8));
        }
        return CreateIconFromResourceEx(data, (uint)data.Length, true, 0x00030000, size, size, 0);
    }

    [DllImport("user32.dll")]
    private static extern nint CreateIconFromResourceEx(byte[] data, uint length, bool icon, uint version, int width, int height, uint flags);
    internal static (int X, int Y) UnpackPoint(int packed) => (unchecked((short)packed), packed >> 16);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern ushort RegisterClassW(in WindowClass cls);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern bool UnregisterClassW(string name, nint instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern nint CreateWindowExW(uint ex, string cls, string title,
        uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] internal static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] internal static extern nint DefWindowProcW(nint window, uint id, nuint w, nint l);
    [DllImport("user32.dll")] internal static extern int GetMessageW(out Message msg, nint window, uint min, uint max);
    [DllImport("user32.dll")] internal static extern bool TranslateMessage(in Message msg);
    [DllImport("user32.dll")] internal static extern nint DispatchMessageW(in Message msg);
    [DllImport("user32.dll")] internal static extern void PostQuitMessage(int exitCode);
    [DllImport("user32.dll")] internal static extern bool PostMessageW(nint window, uint id, nuint w = 0, nint l = 0);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern uint RegisterWindowMessageW(string message);
    [DllImport("user32.dll")] internal static extern bool ChangeWindowMessageFilterEx(nint window, uint id, uint action, nint filter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern nint FindWindowW(string cls, string? title);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumProc proc, nint param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern bool SetPropW(nint window, string name, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern nint GetPropW(nint window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern nint RemovePropW(nint window, string name);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] internal static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] internal static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] internal static extern nint GetLastActivePopup(nint window);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] internal static extern bool AllowSetForegroundWindow(uint process);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] internal static extern nuint SetTimer(nint window, nuint id, uint interval, nint proc);
    [DllImport("user32.dll")] internal static extern bool KillTimer(nint window, nuint id);
    [DllImport("user32.dll")] internal static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] internal static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern bool AppendMenuW(nint menu, uint flags, nuint id, string? text);
    [DllImport("user32.dll")] internal static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint owner, nint options);
    [DllImport("user32.dll")] internal static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] internal static extern bool EndMenu();
    [DllImport("user32.dll")] internal static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint window);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] internal static extern uint ExtractIconExW(string path, int index, out nint large, out nint small, uint count);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] internal static extern bool Shell_NotifyIconW(uint action, in IconData data);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint action, uint size, ref HighContrast data, uint flags);
    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast { public uint Size, Flags; public nint Scheme; }
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern nint GetProcAddress(nint module, nint ordinal);
    private delegate int SetPreferredAppMode(int mode);
    private delegate void FlushMenuThemes();

    internal static void TryEnableDarkMenus()
    {
        // Ordinal 135 meant AllowDarkModeForApp on older releases.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)) return;
        var contrast = new HighContrast { Size = (uint)Marshal.SizeOf<HighContrast>() };
        if (!SystemParametersInfoW(0x42, contrast.Size, ref contrast, 0) || (contrast.Flags & 1) != 0) return;
        if (!NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, "uxtheme.dll"), out var module)) return;
        try
        {
            nint mode = GetProcAddress(module, 135), flush = GetProcAddress(module, 136);
            if (mode == 0 || flush == 0) return;
            Marshal.GetDelegateForFunctionPointer<SetPreferredAppMode>(mode)(2); // ForceDark
            Marshal.GetDelegateForFunctionPointer<FlushMenuThemes>(flush)();
        }
        catch (Exception ex) when (ex is ArgumentException or MarshalDirectiveException or EntryPointNotFoundException) { }
        finally { NativeLibrary.Free(module); }
    }
}
