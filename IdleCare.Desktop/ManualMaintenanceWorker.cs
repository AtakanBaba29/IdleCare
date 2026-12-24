using System.Text.Json;

namespace IdleCare.Desktop;

internal sealed record ManualMaintenanceCompletion(bool Succeeded, bool SafetyStopped, string Message, List<string> Details, int SkippedFiles, string? Outcome = null);

/// <summary>Runs an elevated manual maintenance cycle without opening a second IdleCare window.</summary>
internal static class ManualMaintenanceWorker
{
    private const string CompletionFileName = "manual-maintenance-result.json";
    private const string CancellationSignalName = "manual.cancel.request";

    public static async Task<int> RunAsync()
    {
        ClearCompletion();
        var settingsStore = new SettingsStore();
        using var cancellation = new CancellationTokenSource();
        using var watcherStop = new CancellationTokenSource();
        var watcher = WatchForCancellationAsync(cancellation, watcherStop.Token);

        try
        {
            var settings = await settingsStore.LoadAsync();
            if (settingsStore.LastLoadWarning is { } settingsWarning)
            {
                var warningMessage = "Ayarlar gözden geçirilmeli; bakım başlatılmadı. " + settingsWarning;
                WriteCompletion(new(false, false, warningMessage, [warningMessage], 0));
                return 1;
            }
            var result = await new MaintenanceService().RunAsync(settings, cancellation.Token,
                progress => BackgroundMonitor.RecordProgress(settings, progress), manual: true);

            if (!result.SafetyStopped)
            {
                settings = await settingsStore.SaveMaintenanceStateAsync(
                    DateTimeOffset.Now,
                    result.LastHeavyMaintenanceAt ?? settings.LastHeavyMaintenanceAt);
            }

            BackgroundMonitor.RecordCompletion(settings.LastMaintenanceAt ?? DateTimeOffset.MinValue, result);
            if (!result.SafetyStopped)
                await SafeRestartService.HandleIfRequiredAsync(settings, result, cancellation.Token);

            var message = result.SafetyStopped
                ? "Geri yükleme noktası oluşturulamadı; bakım güvenlik için durduruldu. IdleCare'i Yönetici olarak açıp Sistem Korumasını kontrol edin."
                : result.SummaryForLanguage(settings.Language);
            WriteCompletion(new(true, result.SafetyStopped, message, result.Details.ToList(), result.SkippedFiles, result.Outcome));
            return 0;
        }
        catch (OperationCanceledException)
        {
            WriteCompletion(new(false, false, "Bakım iptal edildi.", ["Bakım kullanıcı tarafından iptal edildi."], 0));
            return 2;
        }
        catch (Exception exception)
        {
            WriteCompletion(new(false, false, "Bakım tamamlanamadı: " + exception.Message, [exception.Message], 0));
            return 1;
        }
        finally
        {
            watcherStop.Cancel();
            try { await watcher; } catch (OperationCanceledException) { }
            BackgroundMonitor.ClearManualStatus();
            IdleCarePaths.ClearSignal(CancellationSignalName);
        }
    }

    public static void ClearCompletion()
    {
        var path = Path.Combine(IdleCarePaths.UserStateDirectory, CompletionFileName);
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public static ManualMaintenanceCompletion? TakeCompletion()
    {
        var path = Path.Combine(IdleCarePaths.UserStateDirectory, CompletionFileName);
        try
        {
            if (!File.Exists(path)) return null;
            var result = JsonSerializer.Deserialize<ManualMaintenanceCompletion>(File.ReadAllText(path));
            File.Delete(path);
            return result is { Details: not null, Message.Length: > 0 } ? result : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (JsonException) { return null; }
    }

    private static void WriteCompletion(ManualMaintenanceCompletion completion)
    {
        var directory = IdleCarePaths.GetWritableStateDirectory();
        var path = Path.Combine(directory, CompletionFileName);
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(completion));
        File.Move(temporaryPath, path, true);
    }

    private static async Task WatchForCancellationAsync(CancellationTokenSource cancellation, CancellationToken stopToken)
    {
        var signalPath = Path.Combine(IdleCarePaths.UserStateDirectory, CancellationSignalName);
        while (!stopToken.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            if (File.Exists(signalPath))
            {
                IdleCarePaths.ClearSignal(CancellationSignalName);
                cancellation.Cancel();
                return;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(250), stopToken);
        }
    }
}
