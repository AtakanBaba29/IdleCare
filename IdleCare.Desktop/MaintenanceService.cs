namespace IdleCare.Desktop;

public sealed class MaintenanceService
{
    private const string MaintenanceMutexName = @"Local\IdleCare.Maintenance";

    public Task<MaintenanceResult> RunApplicationsAsync(
        MaintenanceSettings settings,
        CancellationToken cancellationToken,
        Action<string>? progress = null,
        IReadOnlyCollection<string>? onlyPackageIds = null) =>
        Task.Run(() => ExecuteWithMaintenanceLock(() =>
        {
            var result = new MaintenanceResult();
            SystemMaintenanceSteps.UpdateApplications(settings, result, cancellationToken, progress, onlyPackageIds);
            return result;
        }), cancellationToken);

    public Task<MaintenanceResult> RunAsync(
        MaintenanceSettings settings,
        CancellationToken cancellationToken,
        Action<MaintenanceProgress>? progress = null,
        bool manual = true) =>
        Task.Run(() => ExecuteWithMaintenanceLock(() =>
            CleanupEngine.Run(settings, cancellationToken, progress, manual)), cancellationToken);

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
