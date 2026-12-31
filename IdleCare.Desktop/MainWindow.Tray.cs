using System.Windows;
using System.Windows.Interop;

namespace IdleCare.Desktop;

public partial class MainWindow
{
    private nint _trayWindow;
    private TrayHost? _localTray;
    private readonly Queue<TrayCommand> _startupActions = new();
    private bool _editorReady, _closeForReal, _exitMonitor, _waitingToExit;
    private WindowState _restoreState = WindowState.Normal;
    private TaskCompletionSource<bool>? _editorShown;

    internal void AttachTray(TrayCommand initial)
    {
        _trayWindow = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(_trayWindow)?.AddHook(ReceiveTrayMessage);
        TrayNative.SetPropW(_trayWindow, TrayBridge.Key, 1);
        if (initial != TrayCommand.Show) _startupActions.Enqueue(initial);
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) _restoreState = WindowState;
            // Restoring from the taskbar does not go through RestoreEditor.
            if (EditorInView) FinishVisibilityWait(true);
        };
        Application.Current.SessionEnding += SessionEnding;
        Closed += (_, _) =>
        {
            FinishVisibilityWait(false);
            Application.Current.SessionEnding -= SessionEnding;
            TrayNative.RemovePropW(_trayWindow, TrayBridge.Key);
            SetTrayWorking(false);
            _trayWindow = 0;
            ReleaseLocalTray();
            if (_exitMonitor) TrayBridge.StopMonitoring();
        };
    }

    private void SessionEnding(object sender, SessionEndingCancelEventArgs args)
    {
        _closeForReal = true;
        FinishVisibilityWait(false);
    }

    internal static bool IsEditorInView(bool visible, WindowState state) => visible && state != WindowState.Minimized;
    private bool EditorInView => IsEditorInView(IsVisible, WindowState);

    // A scan may finish after the user hid or minimized the owner. Do not open
    // a modal window over it, or wait for a user decision once Exit is queued.
    private async Task<bool> CanShowDialogAsync(CancellationToken token = default)
    {
        while (!_waitingToExit && !_closeForReal && _trayWindow != 0)
        {
            token.ThrowIfCancellationRequested();
            if (EditorInView) return true;
            _editorShown ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!await _editorShown.Task.WaitAsync(token)) return false;
        }
        return false;
    }

    private void FinishVisibilityWait(bool restored)
    {
        var waiting = _editorShown;
        _editorShown = null;
        waiting?.TrySetResult(restored);
    }

    private void SetTrayWorking(bool value)
    {
        if (_trayWindow == 0) return;
        if (value) TrayNative.SetPropW(_trayWindow, TrayBridge.Working, 1);
        else TrayNative.RemovePropW(_trayWindow, TrayBridge.Working);
    }

    private nint ReceiveTrayMessage(nint hwnd, int message, nint w, nint l, ref bool handled)
    {
        if (message == 0 || message != TrayBridge.UiMessage) return 0;
        handled = true;
        var action = (TrayCommand)(int)w;
        if (!Enum.IsDefined(action)) return 0;
        if (!_editorReady) _startupActions.Enqueue(action);
        else Dispatcher.BeginInvoke(new Action(() => HandleTrayAction(action)));
        return 0;
    }

    private void EditorReady()
    {
        _localTray?.SetLanguage(_settings.Language);
        _editorReady = true;
        while (_startupActions.TryDequeue(out var action))
            Dispatcher.BeginInvoke(new Action(() => HandleTrayAction(action)));
    }

    private void ReleaseLocalTray()
    {
        _localTray?.Dispose();
        _localTray = null;
    }

    private void HideToTray()
    {
        if (_trayWindow == 0 || _closeForReal || _savingBeforeClose) return;
        if (!TrayNative.IsWindowEnabled(_trayWindow))
        {
            TrayNative.SetForegroundWindow(TrayNative.GetLastActivePopup(_trayWindow));
            return;
        }
        // Never leave a hidden editor (or an unsaved draft) without a way back.
        if (!TrayBridge.HasIcon)
        {
            _localTray ??= new TrayHost(language: _settings.Language);
            if (!_localTray.Available)
            {
                ReleaseLocalTray();
                RestoreEditor();
                SetStatus(FooterText, "Tepsi simgesi oluşturulamadı. Pencereyi küçültebilirsiniz.");
                return;
            }
        }
        Hide();
        _statusTimer.Stop();
    }

    private void RestoreEditor()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = _restoreState;
        Activate();
        ReleaseLocalTray();
        if (EditorInView) FinishVisibilityWait(true);
        if (!_editorReady) return;
        MonitorStatusReader.InvalidateScheduledTaskStateCache();
        StatusTimer_Tick(this, EventArgs.Empty);
    }

    private void HandleTrayAction(TrayCommand action)
    {
        if (_trayWindow == 0) return;
        switch (action)
        {
            case TrayCommand.MonitorReady:
                if (TrayBridge.HasIcon) ReleaseLocalTray();
                goto case TrayCommand.Refresh;
            case TrayCommand.MonitorGone:
                if (!IsVisible && !TrayBridge.HasIcon)
                {
                    ReleaseLocalTray();
                    HideToTray();
                }
                goto case TrayCommand.Refresh;
            case TrayCommand.Refresh:
                MonitorStatusReader.InvalidateScheduledTaskStateCache();
                RefreshOpenBackupReport();
                if (IsVisible) StatusTimer_Tick(this, EventArgs.Empty);
                return;
            case TrayCommand.Exit:
                ExitWhenIdle();
                return;
            case TrayCommand.Hide:
                HideToTray();
                return;
        }
        if (!TrayCommandLine.OpensWindow(action)) return;
        if (!TrayNative.IsWindowEnabled(_trayWindow))
        {
            TrayNative.SetForegroundWindow(TrayNative.GetLastActivePopup(_trayWindow));
            return;
        }
        RestoreEditor();
        switch (action)
        {
            case TrayCommand.Monitor: MainTabs.SelectedItem = MonitoringTab; break;
            case TrayCommand.General: MainTabs.SelectedItem = DashboardTab; break;
            case TrayCommand.Cleanup: MainTabs.SelectedItem = MaintenanceTab; break;
            case TrayCommand.SystemSettings: MainTabs.SelectedItem = SettingsTab; break;
            case TrayCommand.Diagnostics: MainTabs.SelectedItem = DiagnosticsTab; break;
            case TrayCommand.History: MainTabs.SelectedItem = CleanupHistoryTab; break;
            case TrayCommand.Language:
                MainTabs.SelectedItem = DashboardTab;
                LanguageCombo.Focus();
                LanguageCombo.IsDropDownOpen = true;
                break;
            case TrayCommand.Start:
                MainTabs.SelectedItem = MonitoringTab;
                if (RunNowButton.IsEnabled && !_waitingToExit) RunMaintenance_Click(RunNowButton, new RoutedEventArgs());
                break;
            case TrayCommand.Updates:
                MainTabs.SelectedItem = ApplicationsTab;
                if (UpdateAllAppsButton.IsEnabled && !_waitingToExit) UpdateAllApps_Click(UpdateAllAppsButton, new RoutedEventArgs());
                break;
            case TrayCommand.About: AboutLink_Click(AboutLink, new RoutedEventArgs()); break;
        }
    }

    private async void ExitWhenIdle()
    {
        if (_waitingToExit || _savingBeforeClose) return;
        _waitingToExit = true;
        FinishVisibilityWait(false);
        try
        {
            RefreshMonitoringControls();
            if (!TrayNative.IsWindowEnabled(_trayWindow))
                TrayNative.SetForegroundWindow(TrayNative.GetLastActivePopup(_trayWindow));
            // This wait exists only after Exit, never during idle monitoring.
            while (_trayWindow != 0 && (_maintenanceDialogActive || _maintenanceRunning || HasElevatedMaintenanceWorker ||
                   MonitorStatusReader.IsMaintenanceRunning() || MonitorStatusReader.IsRestartPending() ||
                   !TrayNative.IsWindowEnabled(_trayWindow)))
                await Task.Delay(1000);
            if (_trayWindow == 0) return;
            if (HasUnsavedSettings()) RestoreEditor();
            CloseEditor(stopMonitor: true);
        }
        finally
        {
            _waitingToExit = false;
            if (_trayWindow != 0) RefreshMonitoringControls();
        }
    }

    private void CloseEditor(bool stopMonitor)
    {
        _exitMonitor = stopMonitor;
        _closeForReal = true;
        try { Close(); }
        finally
        {
            _closeForReal = false;
            _exitMonitor = false;
        }
    }
}
