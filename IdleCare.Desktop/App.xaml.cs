using System.Windows;

namespace IdleCare.Desktop;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is [SharedDesktopRestore.Command, ..])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(await SharedDesktopRestore.RunAsync(e.Args));
            return;
        }
        if (e.Args is ["--refresh-stopped-monitor"] or ["--refresh-stopped-monitor", "--autostart" or "--manual-only"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            bool? startAtLogon = e.Args.Length == 1 ? null : e.Args[1] == "--autostart";
            try { Shutdown(MonitoringTaskInstaller.RefreshStoppedPolicy(startAtLogon) ? 0 : 1); }
            catch { Shutdown(1); }
            return;
        }
        if (e.Args.Any(argument => string.Equals(argument, "--install-monitoring-task", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                if (e.Args.Length > 1 && !WindowsContext.SameAccount(e.Args[1]))
                {
                    Shutdown(WindowsContext.AccountMismatch);
                    return;
                }
                var executable = Environment.ProcessPath;
                var installed = !string.IsNullOrWhiteSpace(executable) && await MonitoringTaskInstaller.InstallAsync(executable);
                Shutdown(installed ? 0 : 1);
            }
            catch { Shutdown(1); }
            return;
        }

        if (e.Args.Any(argument => string.Equals(argument, "--manual-maintenance-worker", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                if (!ManualMaintenanceWorker.TryReadRequest(e.Args, out var runId))
                {
                    Shutdown(WindowsContext.AccountMismatch);
                    return;
                }
                Shutdown(await ManualMaintenanceWorker.RunAsync(runId));
            }
            catch { Shutdown(1); }
            return;
        }

        OpenEditor(TrayCommandLine.Parse(e.Args));
    }

    private void OpenEditor(TrayCommand action)
    {
        // Include normal shortcut launches, even when the editor is hidden.
        // Do not serialize maintenance workers or notification hosts.
        using var startup = new Mutex(false, @"Local\" + TrayBridge.Key + ".EditorStartup");
        bool acquired;
        try { acquired = startup.WaitOne(TimeSpan.FromSeconds(12)); }
        catch (AbandonedMutexException) { acquired = true; }
        try
        {
            var existing = TrayBridge.Window;
            if (existing != 0 || !acquired)
            {
                if (!TrayBridge.Send(existing, action) && existing != 0)
                    TrayNative.SetForegroundWindow(existing);
                Shutdown();
                return;
            }
            var window = new MainWindow();
            MainWindow = window;
            window.AttachTray(action);
            window.Show();
        }
        finally { if (acquired) startup.ReleaseMutex(); }
    }
}
