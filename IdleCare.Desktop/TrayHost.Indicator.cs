using Microsoft.Win32;
using static IdleCare.Desktop.TrayNative;

namespace IdleCare.Desktop;

internal sealed partial class TrayHost
{
    private const uint IndicatorTimer = 2;
    private volatile MaintenanceSettings? _preferences;
    private MaintenanceSettings? _activePlan;
    private TrayIconSlot? _icons;
    private int _iconSize;
    private bool _lightTaskbar, _reloadPreferences, _queued;

    // Called on the STA only. Collapse bursts of progress reports without
    // resetting the deadline on every event.
    private void QueueIndicator()
    {
        if (!_added || _queued) return;
        _queued = SetTimer(_window, IndicatorTimer, 180, 0) != 0;
    }

    private bool PublishIcon(nint handle)
    {
        var update = _icon;
        update.Flags = 2; // NIF_ICON
        update.Icon = handle;
        if (!Shell_NotifyIconW(Modify, update)) return false;
        _icon.Icon = handle;
        return true;
    }

    private void RefreshIndicator()
    {
        KillTimer(_window, IndicatorTimer);
        _queued = false;
        if (!_added || _icons == null || _disposed) return;
        TimeSpan? next = null;
        try
        {
            if (_reloadPreferences)
            {
                SetPreferencesFromDisk();
                // A sharing violation must leave the request pending for the retry timer.
                _reloadPreferences = false;
                _activePlan = null;
            }
            var settings = _preferences;
            if (settings == null) return;
            if (settings.TrayIconStyle == "classic")
            {
                _activePlan = null;
                if (!_icons.Apply(null, PublishIcon)) next = TimeSpan.FromSeconds(10);
                else SetTip("IdleCare · " + T(ReadState().Status));
                return;
            }

            var active = MonitorStatusReader.ReadTrayEstimate(() => _activePlan ??= SettingsStore.ReadTraySettings());
            if (active == null) _activePlan = null;
            var now = DateTimeOffset.Now;
            var pause = Monitoring && active == null ? _pause.ActiveUntil(now) : null;
            var state = TrayIndicator.Resolve(settings, Monitoring, now, pause, active,
                active == null && MonitorStatusReader.IsRestartPending());
            next = state.NextRefresh();
            if (_iconSize == 0) ReadTaskbarAppearance();

            var frame = new TrayFrame(settings.TrayIconStyle, state.Glyph, state.Running, _iconSize, _lightTaskbar);
            if (!_icons.Apply(frame, PublishIcon)) next = TimeSpan.FromSeconds(10);
            // Keyboard focus can expose the tooltip before the first mouse move.
            SetTip(state.Tooltip(_language));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Text.Json.JsonException or ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            _activePlan = null;
            _icons.Apply(null, PublishIcon);
            SetTip("IdleCare");
            next = TimeSpan.FromSeconds(30);
        }
        finally
        {
            if (next is { } interval && !_disposed)
                SetTimer(_window, IndicatorTimer, (uint)Math.Clamp(Math.Ceiling(interval.TotalMilliseconds), 100, 86400100), 0);
        }
    }

    private void SetPreferencesFromDisk()
    {
        var settings = SettingsStore.ReadTraySettings();
        _preferences = settings;
        _language = settings.Language;
    }

    private void ReadTaskbarAppearance()
    {
        var bar = FindWindowW("Shell_TrayWnd", null);
        var dpi = bar != 0 && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393) ? GetDpiForWindow(bar) : 96;
        _iconSize = Math.Clamp((int)Math.Round(dpi / 6d), 16, 96);
        try
        {
            _lightTaskbar = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme", 0) is 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _lightTaskbar = false;
        }
    }
}
