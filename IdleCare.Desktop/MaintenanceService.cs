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
        bool manual = true) =>
        Task.Run(() => ExecuteWithMaintenanceLock(() =>
        {
            var result = new MaintenanceResult();
            try { return CleanupEngine.Run(settings, cancellationToken, progress, manual, result); }
            catch (OperationCanceledException)
            {
                result.Details.Add("Bakım iptal edildi.");
                MaintenanceHistoryStore.Append(result, "İptal edildi");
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

    private static T ExecuteWithMaintenanceLock<T>(Func<T> operation)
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
            return operation();
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }
}
