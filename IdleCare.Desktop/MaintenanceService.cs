namespace IdleCare.Desktop;

public sealed class MaintenanceService
{
    internal static readonly MaintenanceGate Gate = new(@"Local\IdleCare.Maintenance",
        MonitorStatusReader.IsRestartPending, () => IsWizardOpen("rstrui"), () => IsWizardOpen("mdsched"));

    private static bool IsWizardOpen(string name)
    {
        // Only at the point of starting work. No background process polling.
        var wizards = System.Diagnostics.Process.GetProcessesByName(name);
        foreach (var wizard in wizards) wizard.Dispose();
        return wizards.Length != 0;
    }

    public Task<MaintenanceResult> RunApplicationsAsync(
        MaintenanceSettings settings,
        CancellationToken cancellationToken,
        Action<string>? progress = null,
        IReadOnlyCollection<PackageKey>? onlyPackageIds = null,
        IReadOnlyDictionary<PackageKey, string>? approvedVersions = null) =>
        RunApplicationBatchAsync(new MaintenanceResult(), settings, cancellationToken, progress, onlyPackageIds, approvedVersions);

    internal Task<MaintenanceResult> RunApplicationBatchAsync(
        MaintenanceResult result,
        MaintenanceSettings settings,
        CancellationToken cancellationToken,
        Action<string>? progress,
        IReadOnlyCollection<PackageKey>? onlyPackageIds,
        IReadOnlyDictionary<PackageKey, string>? approvedVersions) =>
        Task.Run(() => ExecuteWithMaintenanceLock(() =>
        {
            SystemMaintenanceSteps.UpdateApplications(settings, result, cancellationToken, progress, onlyPackageIds, approvedVersions);
            return result;
        }), cancellationToken);

    public Task<MaintenanceResult> RunAsync(
        MaintenanceSettings settings,
        CancellationToken cancellationToken,
        Action<MaintenanceProgress>? progress = null,
        bool manual = true) => RunCoreAsync(settings, cancellationToken, progress, manual, null);

    internal Task<MaintenanceResult> RunCoreAsync(MaintenanceSettings settings, CancellationToken cancellationToken,
        Action<MaintenanceProgress>? progress, bool manual, AutomaticCycle? cycle) =>
        Task.Run(() => ExecuteWithMaintenanceLock(() =>
        {
            var result = new MaintenanceResult { Cycle = cycle };
            if (manual) AutomaticCycle.Clear(IdleCarePaths.UserStateDirectory);
            else cycle?.Begin(settings);
            var before = DiskSpaceSnapshot.Capture();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                try { CleanupEngine.Run(settings, cancellationToken, progress, manual, result); }
                finally
                {
                    result.ActiveSeconds = clock.Elapsed.TotalSeconds;
                    result.NetBytes = DiskSpaceSnapshot.Delta(before, DiskSpaceSnapshot.Capture());
                }
                if (result.SafetyStopped) cycle?.PreserveAfterSafetyStop(result);
                // Commit once, while still holding the maintenance lock. The notification
                // and both monitor modes must see any error raised by history storage.
                MaintenanceHistoryStore.Append(result);
                if (!result.SafetyStopped && settings.Bildirim)
                    WindowsNotificationService.ShowMaintenanceComplete(settings, result);
                return result;
            }
            catch (OperationCanceledException)
            {
                cycle?.Pause(result);
                var paused = cycle?.Paused == true;
                result.Details.Add(paused ? AutomaticCycle.PausedMessage : "Bakım iptal edildi.");
                MaintenanceHistoryStore.Append(result, paused ? "Duraklatıldı" : "İptal edildi");
                BackgroundMonitor.RecordInterruption(settings, result, cancelled: true);
                throw;
            }
            catch (Exception ex)
            {
                result.Details.Add(ex.Message);
                MaintenanceHistoryStore.Append(result, "Durduruldu");
                BackgroundMonitor.RecordInterruption(settings, result, cancelled: false);
                throw;
            }
        }), cancellationToken);

    // Hold the same mutex as the worker across the last status check and Stop.
    // This also covers the short interval in which a status file is being updated.
    internal static bool TryStopMonitor(Func<bool> stop)
    {
        try
        {
            return Gate.Run(() => !MonitorStatusReader.IsMaintenanceRunning() && stop(), allowDuringRestore: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or UnauthorizedAccessException
            or IOException or System.Threading.WaitHandleCannotBeOpenedException) { return false; }
    }

    internal static T ExecuteWithMaintenanceLock<T>(Func<T> operation) => Gate.Run(operation);
    internal static T ExecuteFileOperation<T>(Func<T> operation) => Gate.Run(operation, fileOperation: true);
}

internal sealed class MaintenanceBlockedException(string message) : InvalidOperationException(message);

internal sealed class MaintenanceGate(string mutexName, Func<bool> restartPending, Func<bool> restoreOpen, Func<bool>? memoryOpen = null)
{
    internal const string FileBusy = "Dosya yedekleme veya geri yükleme sürüyor.";
    private readonly string _files = mutexName + ".Files";
    internal const string MemoryBusy = "Windows Bellek Tanılama açık. Pencereyi kapattıktan sonra tekrar deneyin.";
    internal const string RestoreBusy = "Sistem Geri Yükleme sihirbazı açık. Pencereyi kapattıktan sonra tekrar deneyin.";
    internal const string RestoreUnknown = "Sistem Geri Yükleme durumu denetlenemedi. Daha sonra tekrar deneyin.";

    internal string? RestoreBlockReason()
    {
        try { return restoreOpen() ? RestoreBusy : memoryOpen?.Invoke() == true ? MemoryBusy : null; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
            or UnauthorizedAccessException) { return RestoreUnknown; }
    }

    // The window can await a file picker, a conflict prompt or an elevated helper.
    // Keep a handle for the entire batch, never a thread-owned mutex across await.
    internal IDisposable ReserveFiles() => Run(() =>
    {
        var marker = new EventWaitHandle(false, EventResetMode.ManualReset, _files, out var created);
        if (created) return marker;
        marker.Dispose();
        throw new MaintenanceBlockedException(FileBusy);
    });

    internal bool FileOperationActive
    {
        get
        {
            try
            {
                if (!EventWaitHandle.TryOpenExisting(_files, out var marker)) return false;
                marker.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; }
        }
    }

    internal T Run<T>(Func<T> operation, bool allowDuringRestore = false, bool fileOperation = false)
    {
        using var mutex = new Mutex(false, mutexName);
        var ownsMutex = false;

        try
        {
            ownsMutex = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            ownsMutex = true;
        }

        if (!ownsMutex) throw new MaintenanceBlockedException("IdleCare bakımı zaten çalışıyor.");

        try
        {
            // A restart can become pending while a preview or an elevation prompt
            // is open. Check after acquiring the same lock used to publish it.
            if (restartPending())
                throw new MaintenanceBlockedException("Yeniden başlatma bekleniyor.");
            if (!fileOperation && FileOperationActive)
                throw new MaintenanceBlockedException(FileBusy);
            if (!allowDuringRestore && RestoreBlockReason() is { } reason)
                throw new MaintenanceBlockedException(reason);
            return operation();
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }
}
