namespace IdleCare.Desktop;

public sealed class MaintenanceService
{
    private const string MaintenanceMutexName = @"Local\IdleCare.Maintenance";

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
                else if (settings.Bildirim) WindowsNotificationService.ShowMaintenanceComplete(settings, result);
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
            return ExecuteWithMaintenanceLock(() => !MonitorStatusReader.IsMaintenanceRunning() && stop());
        }
        catch (Exception exception) when (exception is InvalidOperationException or UnauthorizedAccessException
            or IOException or System.Threading.WaitHandleCannotBeOpenedException) { return false; }
    }

    internal static T ExecuteWithMaintenanceLock<T>(Func<T> operation)
    {
        using var mutex = new Mutex(false, MaintenanceMutexName);
        var ownsMutex = false;

        try
        {
            ownsMutex = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            ownsMutex = true;
        }

        if (!ownsMutex) throw new InvalidOperationException("IdleCare bakımı zaten çalışıyor.");

        try
        {
            // A restart can become pending while a preview or an elevation prompt
            // is open. Check after acquiring the same lock used to publish it.
            if (MonitorStatusReader.IsRestartPending())
                throw new InvalidOperationException("Yeniden başlatma bekleniyor.");
            return operation();
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }
}
