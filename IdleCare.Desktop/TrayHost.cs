using static IdleCare.Desktop.TrayNative;

namespace IdleCare.Desktop;

// The logon monitor normally owns the icon. When monitoring is disabled,
// a hidden editor can host the same native shell without enabling maintenance.
internal sealed partial class TrayHost : IDisposable
{
    private readonly Action? _stopMonitor;
    private readonly Thread _thread;
    private readonly WindowProc _procedure;
    private readonly TaskCompletionSource<bool> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly AutomaticMaintenancePause _pause = new(IdleCarePaths.UserStateDirectory);
    private volatile string _language;
    private nint _window;
    private uint _taskbarCreated;
    private IconData _icon;
    private bool _menuOpen, _added;
    private long _lastHover;
    private int _retries;
    private volatile bool _disposed;
    private bool Monitoring => _stopMonitor != null;

    internal TrayHost(Action? stopMonitor = null, MaintenanceSettings? preferences = null)
    {
        _stopMonitor = stopMonitor;
        _preferences = preferences;
        _language = preferences?.Language ?? MaintenanceSettings.DefaultLanguage(System.Globalization.CultureInfo.CurrentUICulture);
        _procedure = ProcessMessage;
        _thread = new Thread(Run) { IsBackground = true, Name = "IdleCare tray" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    internal bool Available => _started.Task.Wait(TimeSpan.FromSeconds(4)) && _started.Task.Result;
    internal void SetPreferences(MaintenanceSettings preferences)
    {
        _preferences = preferences;
        _language = preferences.Language;
        if (_window != 0 && TrayBridge.IndicatorMessage != 0)
            PostMessageW(_window, TrayBridge.IndicatorMessage);
    }

    private void Run()
    {
        var name = Monitoring ? TrayBridge.MonitorClass : TrayBridge.FallbackClass;
        var instance = GetModuleHandleW(null);
        var cls = new WindowClass { Name = name, Procedure = _procedure, Instance = instance };
        var registered = false;
        try
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063))
                SetThreadDpiAwarenessContext(-4); // Per-monitor aware v2, this thread only.
            if (FindWindowW(name, null) != 0 || RegisterClassW(cls) == 0) return;
            registered = true;
            _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            // A hidden top-level popup receives Explorer broadcasts. HWND_MESSAGE does not.
            _window = CreateWindowExW(0x80, name, "IdleCare", 0x80000000, 0, 0, 0, 0, 0, 0, instance, 0);
            if (_window == 0) return;
            if (_taskbarCreated != 0) ChangeWindowMessageFilterEx(_window, _taskbarCreated, 1, 0);
            ChangeWindowMessageFilterEx(_window, Callback, 1, 0);
            if (TrayBridge.IndicatorMessage != 0)
                ChangeWindowMessageFilterEx(_window, TrayBridge.IndicatorMessage, 1, 0);
            if (Monitoring && TrayBridge.StopMessage != 0)
                ChangeWindowMessageFilterEx(_window, TrayBridge.StopMessage, 1, 0);
            if (Environment.ProcessPath is not { } exe) return;
            ExtractIconExW(exe, 0, out var large, out var small, 1);
            if (small != 0 && large != 0 && large != small) DestroyIcon(large);
            if (small == 0 && large == 0) return;
            _icon = new IconData
            {
                Size = NotifySize, Window = _window, Id = IconId, Icon = small != 0 ? small : large,
                Flags = 1 | 2 | 4 | 0x80, CallbackMessage = Callback, Version = 4,
                Tip = "IdleCare", Info = "", Title = ""
            };
            _icons = new TrayIconSlot(_icon.Icon, static frame => frame.Create(), static icon => DestroyIcon(icon));
            AddIcon();
            _started.TrySetResult(_added);
            while (!_disposed && GetMessageW(out var msg, 0, 0, 0) > 0)
            {
                TranslateMessage(msg);
                DispatchMessageW(msg);
            }
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Tray: " + ex.Message); }
        finally
        {
            _started.TrySetResult(false);
            if (_window != 0)
            {
                if (_added) RemoveIcon();
                DestroyWindow(_window);
                _window = 0;
            }
            _icons?.Dispose();
            if (registered) UnregisterClassW(name, instance);
            if (Monitoring && registered) TrayBridge.Send(TrayBridge.Window, TrayCommand.MonitorGone);
            GC.KeepAlive(_procedure);
        }
    }

    private void AddIcon()
    {
        KillTimer(_window, 1);
        // A previously queued retry may arrive after TaskbarCreated has already
        // registered the icon. A duplicate NIM_ADD would invalidate our ready flag.
        if (_added || _disposed) return;
        if (Shell_NotifyIconW(Add, _icon))
        {
            _added = Shell_NotifyIconW(SetVersion, _icon);
            if (!_added) Shell_NotifyIconW(Delete, _icon);
        }
        else _added = false;
        if (_added)
        {
            _retries = 0;
            SetPropW(_window, TrayBridge.Ready, 1);
            _iconSize = 0;
            QueueIndicator();
            if (Monitoring) TrayBridge.Send(TrayBridge.Window, TrayCommand.MonitorReady);
        }
        else
        {
            RemovePropW(_window, TrayBridge.Ready);
            if (++_retries <= 10) SetTimer(_window, 1, 1500, 0);
            else TrayBridge.Send(TrayBridge.Window, TrayCommand.MonitorGone);
        }
    }

    private void RemoveIcon()
    {
        KillTimer(_window, IndicatorTimer);
        _queued = false;
        RemovePropW(_window, TrayBridge.Ready);
        Shell_NotifyIconW(Delete, _icon);
        _added = false;
    }

    private nint ProcessMessage(nint window, uint message, nuint w, nint l)
    {
        try
        {
            if (message != 0 && message == _taskbarCreated)
            {
                if (_added) RemoveIcon();
                _retries = 0;
                AddIcon();
                return 0;
            }
            if (message != 0 && message == TrayBridge.StopMessage && Monitoring)
            {
                _stopMonitor!();
                return 0;
            }
            if (message != 0 && message == TrayBridge.IndicatorMessage)
            {
                _reloadPreferences |= w == 1;
                QueueIndicator();
                return 0;
            }
            switch (message)
            {
                case TrayNative.Timer when w == 1: AddIcon(); return 0;
                case TrayNative.Timer when w == IndicatorTimer:
                    RefreshIndicator();
                    return 0;
                case 0x001a: // WM_SETTINGCHANGE
                case 0x031a: // WM_THEMECHANGED
                case 0x007e: // WM_DISPLAYCHANGE
                case 0x02e0: // WM_DPICHANGED
                    _iconSize = 0;
                    QueueIndicator();
                    break;
                case 0x001e: // WM_TIMECHANGE
                case 0x0218 when w is 7 or 18: // WM_POWERBROADCAST resume
                    QueueIndicator();
                    break;
                case Close when !_disposed:
                    // An external WM_CLOSE must not strand a hidden settings editor.
                    if (Monitoring) _stopMonitor!();
                    else TrayBridge.Send(TrayBridge.Window, TrayCommand.Show);
                    return 0;
                case 0x16 when w != 0: // WM_ENDSESSION
                case Close:
                    if (_menuOpen) EndMenu();
                    if (_added) RemoveIcon();
                    PostQuitMessage(0);
                    return 0;
                case Callback when (ushort)(l >> 16) == IconId && !_menuOpen:
                    switch ((uint)l & 0xffff)
                    {
                        case ContextMenu: ShowMenu(unchecked((int)w)); break;
                        case Select: case KeySelect:
                            Activate(ReadState().Primary);
                            break;
                        case MouseMove when Environment.TickCount64 - _lastHover > 1500:
                            _lastHover = Environment.TickCount64;
                            RefreshTip();
                            break;
                    }
                    return 0;
            }
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Tray command: " + ex.Message); }
        return DefWindowProcW(window, message, w, l);
    }

    private TrayState ReadState()
    {
        var editor = TrayBridge.Window;
        var visible = editor != 0 && IsWindowVisible(editor) && !IsIconic(editor);
        var busy = (editor != 0 && GetPropW(editor, TrayBridge.Working) != 0) || MonitorStatusReader.IsMaintenanceRunning();
        DateTimeOffset? paused = null;
        try { paused = _pause.ActiveUntil(DateTimeOffset.UtcNow); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new(Monitoring, visible, busy, paused, MonitorStatusReader.IsRestartPending());
    }

    private string T(string text) => UiTranslations.Translate(text, _language);
    private void RefreshTip(TrayState? state = null)
    {
        if (_preferences is { TrayIconStyle: not "classic" })
        {
            RefreshIndicator();
            return;
        }
        SetTip("IdleCare · " + T((state ?? ReadState()).Status));
    }

    private void SetTip(string tip)
    {
        if (tip == _icon.Tip) return;
        var update = _icon;
        update.Flags = 4 | 0x80; // NIF_TIP | NIF_SHOWTIP for version 4
        update.Tip = tip;
        if (Shell_NotifyIconW(Modify, update)) _icon.Tip = tip;
    }

    private void ShowMenu(int packed)
    {
        var (x, y) = UnpackPoint(packed);
        if (x == -1 && y == -1 && GetCursorPos(out var point)) (x, y) = (point.X, point.Y);
        var state = ReadState();
        RefreshTip(state);
        TryEnableDarkMenus();
        var menu = BuildMenu(state.Menu());
        if (menu == 0) return;
        _menuOpen = true;
        TrayCommand selected;
        try
        {
            SetForegroundWindow(_window);
            selected = (TrayCommand)TrackPopupMenuEx(menu, 0x100 | 2, x, y, _window, 0);
        }
        finally
        {
            PostMessageW(_window, 0); // WM_NULL completes foreground/menu dismissal
            DestroyMenu(menu);
            _menuOpen = false;
        }
        if (_disposed) return;
        if (selected == TrayCommand.None) Shell_NotifyIconW(SetFocus, _icon);
        else Activate(selected, state.PauseUntil);
    }

    private nint BuildMenu(TrayItem[] items)
    {
        var menu = CreatePopupMenu();
        if (menu == 0) return 0;
        foreach (var item in items)
        {
            var child = item.Children == null ? 0 : BuildMenu(item.Children);
            var flags = item.Text.Length == 0 ? 0x800u : child != 0 ? 0x10u : 0u;
            if (!item.Enabled) flags |= 1;
            if ((item.Children != null && child == 0) ||
                !AppendMenuW(menu, flags, child == 0 ? (nuint)item.Command : (nuint)child, T(item.Text)))
            {
                if (child != 0) DestroyMenu(child);
                DestroyMenu(menu);
                return 0;
            }
        }
        return menu;
    }

    private void Activate(TrayCommand action, DateTimeOffset? displayedPause = null)
    {
        var window = TrayBridge.Window;
        if (action == TrayCommand.Website)
        {
            if (!ExplorerLauncher.Open(action)) Warn("GitHub sayfası açılamadı.");
            return;
        }
        if (action is TrayCommand.DeferHour or TrayCommand.DeferFourHours or TrayCommand.Resume)
        {
            try
            {
                var now = DateTimeOffset.UtcNow;
                if (action == TrayCommand.Resume || ReadState().CanDefer)
                    _pause.TryChange(displayedPause, action == TrayCommand.Resume ? null :
                        now.AddHours(action == TrayCommand.DeferHour ? 1 : 4), now);
                TrayBridge.Send(window, TrayCommand.Refresh);
                RefreshTip();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warn("Erteleme değiştirilemedi."); }
            return;
        }
        if (TrayBridge.Send(window, action)) return;
        if (action == TrayCommand.Exit) _stopMonitor?.Invoke();
        else if (TrayCommandLine.OpensWindow(action) && !ExplorerLauncher.Open(action))
            Warn("Pencere açılamadı. IdleCare’i Başlat menüsünden açabilirsiniz.");
    }

    private void Warn(string message)
    {
        var notice = _icon;
        notice.Flags = 0x10; // NIF_INFO, presented by Windows
        notice.Title = "IdleCare";
        notice.Info = T(message);
        notice.InfoFlags = 2;
        Shell_NotifyIconW(Modify, notice);
    }

    public void Dispose()
    {
        _disposed = true;
        var window = _window;
        if (window != 0) PostMessageW(window, Close);
        if (Thread.CurrentThread != _thread) _thread.Join(TimeSpan.FromSeconds(3));
    }
}
