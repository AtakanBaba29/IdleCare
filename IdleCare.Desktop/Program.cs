using System.Runtime.CompilerServices;
using System.Windows;

namespace IdleCare.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--diagnostics-action", ..]) return RepairTools.Worker(args);
        if (args is ["--privacy-diagtrack", ..]) return DiagTrackPrivacy.Worker(args);
        if (args is [SharedDesktopRestore.Command, ..]) return RunDesktop();
        if (!Array.Exists(args, static arg => string.Equals(arg, "--background", StringComparison.OrdinalIgnoreCase)))
            return RunDesktop();

        // Only the monitor opts into the OS pool. Avoid dedicated managed I/O
        // polling threads for one file watcher that rarely fires.
        AppContext.SetSwitch("System.Threading.ThreadPool.UseWindowsThreadPool", true);
        using var efficiency = new MonitorEfficiency();
        using var stop = new CancellationTokenSource();
        using var tray = new TrayHost(stop.Cancel);
        // Do not create an Application, dispatcher or visual resources just to wait.
        // Keep the original STA available for prompts and notifications during maintenance.
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var monitor = BackgroundMonitor.RunAsync(CancellationToken.None, () =>
        {
            requested.TrySetResult();
            return ready.Task;
        }, efficiency, stop.Token, tray.SetPreferences);
        if (Task.WhenAny(requested.Task, monitor).GetAwaiter().GetResult() == requested.Task)
            RunNotificationHost(ready, monitor);
        try { monitor.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunDesktop()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunNotificationHost(TaskCompletionSource ready, Task monitor)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += (_, _) => ready.TrySetResult();
        _ = monitor.ContinueWith(_ => app.Dispatcher.InvokeAsync(app.Shutdown), TaskScheduler.Default);
        app.Run();
    }
}
