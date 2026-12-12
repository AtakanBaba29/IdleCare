using System.Windows;

namespace IdleCare.Desktop;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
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

        if (e.Args.Any(argument => string.Equals(argument, "--background", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { await BackgroundMonitor.RunAsync(CancellationToken.None); }
            catch (TaskCanceledException) { }
            finally { Shutdown(); }
            return;
        }

        if (e.Args.Any(argument => string.Equals(argument, "--manual-maintenance-worker", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                if (e.Args.Length != 2 || !WindowsContext.SameAccount(e.Args[1]))
                {
                    Shutdown(WindowsContext.AccountMismatch);
                    return;
                }
                Shutdown(await ManualMaintenanceWorker.RunAsync());
            }
            catch { Shutdown(1); }
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }
}
