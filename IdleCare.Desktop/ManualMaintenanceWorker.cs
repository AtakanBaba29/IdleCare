using System.Text.Json;

namespace IdleCare.Desktop;

internal sealed record ManualMaintenanceCompletion(bool Succeeded, bool SafetyStopped, string Message, List<string> Details,
    int SkippedFiles, string? Outcome = null, Guid RunId = default);

/// <summary>Runs an elevated manual maintenance cycle without opening a second IdleCare window.</summary>
internal static class ManualMaintenanceWorker
{
    private const string CompletionFileName = "manual-maintenance-result.json";
    private const string CancellationSignalName = "manual.cancel.request";

    internal static (string Title, string Message) StartFailure(int code) => code switch
    {
        1223 => (MaintenanceResult.Title("Cancelled"), "Yönetici onayı iptal edildi."),
        5 or 740 => ("Bakım başlatılamadı", $"Bakım için Yönetici izni verilmedi. (0x{code:X8})"),
        _ => ("Bakım başlatılamadı", $"Bakım Yönetici izniyle başlatılamadı: 0x{code:X8}")
    };

    internal static bool TryReadRequest(string[] args, out Guid runId)
    {
        runId = Guid.Empty;
        return args.Length is 2 or 3 &&
            args[0].Equals("--manual-maintenance-worker", StringComparison.OrdinalIgnoreCase) &&
            WindowsContext.SameAccount(args[1]) &&
            (args.Length == 2 || (Guid.TryParseExact(args[2], "N", out runId) && runId != Guid.Empty));
    }

    public static async Task<int> RunAsync(Guid runId)
    {
        void WriteCompletion(ManualMaintenanceCompletion result) =>
            SaveCompletion(IdleCarePaths.GetWritableStateDirectory(), runId, result);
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
                ? result.RestoreMessage
                : result.SummaryForLanguage(settings.Language);
            WriteCompletion(new(!result.SafetyStopped, result.SafetyStopped, message, result.Details.ToList(), result.SkippedFiles, result.Outcome));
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

    internal static ManualMaintenanceCompletion? TakeCompletion(string directory, Guid runId)
    {
        var path = Path.Combine(directory, CompletionFileName);
        try
        {
            if (!File.Exists(path)) return null;
            var result = JsonSerializer.Deserialize<ManualMaintenanceCompletion>(File.ReadAllText(path));
            if (result is not { Details: not null, Message.Length: > 0 } || result.RunId != runId) return null;
            // A reader may temporarily prevent file deletion without invalidating the result.
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return result;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (JsonException) { return null; }
    }

    internal static void SaveCompletion(string directory, Guid runId, ManualMaintenanceCompletion completion)
    {
        var path = Path.Combine(directory, CompletionFileName);
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(completion with { RunId = runId }));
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
