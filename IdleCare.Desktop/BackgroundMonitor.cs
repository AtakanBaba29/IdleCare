using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IdleCare.Desktop;

public static class BackgroundMonitor
{
    private static readonly TimeSpan NormalRefreshInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan NearMaintenanceRefreshInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan NearMaintenanceWindow = TimeSpan.FromMinutes(1);

    public static async Task RunAsync(CancellationToken cancellationToken)
    {
        var settingsStore = new SettingsStore();
        var service = new MaintenanceService();
        var monitor = new SystemMonitor();
        var stateDirectory = IdleCarePaths.GetWritableStateDirectory();
        var statusPath = Path.Combine(stateDirectory, "durum.json");
        var pause = new AutomaticMaintenancePause(stateDirectory);
        var cancelPath = Path.Combine(stateDirectory, "cancel.request");
        var settings = await settingsStore.LoadAsync();
        var maintenanceRunning = false;
        CancellationTokenSource? maintenanceCancellation = null;
        DateTimeOffset? maintenanceStartedAt = null;
        DateTimeOffset? retryAfter = null;
        var lastInfo = "Bilgisayar izleniyor.";
        string? lastGameModeMessage = null;

        while (!cancellationToken.IsCancellationRequested)
        {
            var refreshInterval = NormalRefreshInterval;
            try
            {
                settings = await settingsStore.LoadAsync();
                if (settingsStore.LastLoadWarning is { } settingsWarning)
                {
                    lastInfo = $"Ayarlar gözden geçirilmeli; otomatik bakım durduruldu. {settingsWarning}";
                    WriteStatus(statusPath, "Idle", "", "", lastInfo, 0, Math.Max(1, settings.BostaDakika), manual: false, null);
                    await Task.Delay(NormalRefreshInterval, cancellationToken);
                    continue;
                }
                var gameModeMessage = SystemMaintenanceSteps.EnsureGameMode(settings);
                if (!string.Equals(gameModeMessage, lastGameModeMessage, StringComparison.Ordinal))
                {
                    if (gameModeMessage is not null) AppendLog(gameModeMessage);
                    lastGameModeMessage = gameModeMessage;
                }
                var snapshot = monitor.GetSnapshot();
                var now = DateTimeOffset.Now;
                var idleMinutes = snapshot.IdleTime.TotalMinutes;
                var needMinutes = Math.Max(1, settings.BostaDakika);
                if (TimeSpan.FromMinutes(needMinutes) - snapshot.IdleTime <= NearMaintenanceWindow)
                    refreshInterval = NearMaintenanceRefreshInterval;

                if (File.Exists(cancelPath))
                {
                    if (maintenanceRunning) maintenanceCancellation?.Cancel();
                    try { File.Delete(cancelPath); } catch (IOException) { }
                }

                if (!maintenanceRunning)
                {
                    lastInfo = pause.ActiveUntil(now) is not null
                        ? AutomaticMaintenancePause.WaitingMessage
                        : GetWaitingReason(settings, snapshot, idleMinutes, needMinutes, now, retryAfter);
                    if (lastInfo == "Bakım koşulları uygun; bakım başlatılıyor.")
                    {
                        maintenanceCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        maintenanceRunning = true;
                        maintenanceStartedAt = DateTimeOffset.Now;
                        var currentStepStartedAt = maintenanceStartedAt;
                        var stepDurations = ReadStepDurations(stateDirectory);
                        WriteStatus(statusPath, "Bakim", "Geri yükleme noktası", "GeriYukleme",
                            settings.GeriYuklemeNoktasi ? "Bakım öncesi sistem geri yükleme noktası oluşturuluyor." : "Geri yükleme noktası ayarlardan kapalı; adım atlanıyor.",
                            idleMinutes, needMinutes, manual: false, currentStepStartedAt);
                        AppendLog("WPF arka plan bakımı başladı.");
                        using var cancelWatcherStop = new CancellationTokenSource();
                        var cancelWatcher = WatchForCancellationAsync(cancelPath, maintenanceCancellation, cancelWatcherStop.Token, needMinutes);
                        try
                        {
                            var result = await service.RunAsync(settings, maintenanceCancellation.Token, progress =>
                            {
                                RecordCompletedStepDuration(statusPath, progress.CompletedSteps, stepDurations, DateTimeOffset.Now);
                                currentStepStartedAt = ReadStepStarted(statusPath, progress.StepName) ?? DateTimeOffset.Now;
                                WriteStatus(statusPath, "Bakim", progress.StepLabel, progress.StepName, progress.Info, idleMinutes, needMinutes, manual: false, currentStepStartedAt, progress.Apps, progress.WindowsUpdate);
                                WriteProgressState(stateDirectory, settings.LastMaintenanceAt ?? DateTimeOffset.MinValue, settings.LastHeavyMaintenanceAt ?? DateTimeOffset.MinValue, progress, stepDurations);
                            }, manual: false);
                            MaintenanceHistoryStore.Append(result);
                            if (!result.SafetyStopped)
                            {
                                settings = await settingsStore.SaveMaintenanceStateAsync(
                                    DateTimeOffset.Now,
                                    result.LastHeavyMaintenanceAt ?? settings.LastHeavyMaintenanceAt);
                                RecordCompletedStepDuration(statusPath, result.CompletedSteps, stepDurations, DateTimeOffset.Now);
                                WriteState(stateDirectory, settings.LastMaintenanceAt ?? DateTimeOffset.MinValue, result, stepDurations: stepDurations);
                                WriteStatus(statusPath, "Tamamlandi", "", "", "Bakım tamamlandı.", idleMinutes, needMinutes, manual: false, null);
                                await SafeRestartService.HandleIfRequiredAsync(settings, result, maintenanceCancellation.Token);
                                retryAfter = null;
                            }
                            else
                            {
                                retryAfter = DateTimeOffset.Now.AddMinutes(30);
                                lastInfo = "Geri yükleme noktası oluşturulamadı; güvenlik için bakım durduruldu. Yönetici izni ve Sistem Korumasını kontrol edin.";
                            }
                            if (result.SafetyStopped) RecordCompletedStepDuration(statusPath, result.CompletedSteps, stepDurations, DateTimeOffset.Now);
                            WriteState(stateDirectory, settings.LastMaintenanceAt ?? DateTimeOffset.MinValue, result, stepDurations: stepDurations);
                            if (!result.SafetyStopped) lastInfo = maintenanceCancellation.IsCancellationRequested ? "Bakım iptal edildi." : result.SummaryForLanguage(settings.Language);
                            AppendLog(lastInfo);
                        }
                        catch (OperationCanceledException)
                        {
                            retryAfter = SystemStatus.GetIdleTime() >= TimeSpan.FromMinutes(needMinutes)
                                ? DateTimeOffset.Now.AddMinutes(30)
                                : null;
                            lastInfo = "Bakım isteği iptal edildi.";
                            AppendLog(lastInfo);
                        }
                        catch (InvalidOperationException exception)
                        {
                            retryAfter = DateTimeOffset.Now.AddMinutes(10);
                            lastInfo = exception.Message;
                            AppendLog("Bakım başlatılamadı: " + exception.Message);
                        }
                        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                        {
                            retryAfter = DateTimeOffset.Now.AddMinutes(10);
                            lastInfo = "Bakım tamamlanamadı: " + exception.Message;
                            AppendLog(lastInfo);
                        }
                        finally
                        {
                            cancelWatcherStop.Cancel();
                            try { await cancelWatcher; } catch (OperationCanceledException) { }
                            maintenanceCancellation?.Dispose();
                            maintenanceCancellation = null;
                            maintenanceRunning = false;
                            maintenanceStartedAt = null;
                            try { File.Delete(cancelPath); } catch (IOException) { }
                        }
                    }
                }

                WriteStatus(statusPath, maintenanceRunning ? "Bakim" : "Idle", maintenanceRunning ? "Geçici dosyalar" : string.Empty,
                    maintenanceRunning ? "Temp" : string.Empty, lastInfo, idleMinutes, needMinutes, manual: false, maintenanceStartedAt);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                lastInfo = "İzleme durumu okunamadı: " + exception.Message;
                AppendLog(lastInfo);
            }
            await Task.Delay(refreshInterval, cancellationToken);
        }
    }

    private static string GetWaitingReason(MaintenanceSettings settings, MonitorSnapshot snapshot, double idleMinutes, int needMinutes, DateTimeOffset now, DateTimeOffset? retryAfter)
    {
        if (retryAfter is { } retry && retry > now) return $"Bakım tekrar denenmeden önce {retry:dd.MM.yyyy HH:mm} bekleniyor.";
        if (settings.DusukPildeBakimiErtele && SystemStatus.GetPowerStatus() is { OnBattery: true, BatteryPercent: { } battery } && battery < settings.MinimumPilYuzdesi)
            return $"Pil düzeyi %{battery}; otomatik bakım için %{settings.MinimumPilYuzdesi} gerekiyor.";
        if (settings.LastMaintenanceAt is { } lastRun && now - lastRun < TimeSpan.FromHours(settings.BakimAraligiSaat))
            return $"Bakım aralığı bekleniyor; en erken {lastRun.AddHours(settings.BakimAraligiSaat):dd.MM.yyyy HH:mm}.";
        if (idleMinutes < needMinutes) return "Bilgisayarın boşta kalması bekleniyor.";
        if (snapshot.CpuPercent is { } cpu && cpu > settings.CpuEsigiYuzde) return $"İşlemci kullanımı yüksek (%{cpu:N0}); bakım ertelendi.";
        var networkKbs = snapshot.NetworkBytesPerSecond / 1024d;
        if (networkKbs > settings.AgEsigiKBs) return $"Ağ trafiği yüksek ({networkKbs:N0} KB/sn); bakım ertelendi.";
        if (snapshot.CpuPercent is null) return "İşlemci kullanımı ölçülüyor.";
        return "Bakım koşulları uygun; bakım başlatılıyor.";
    }

    private static async Task WatchForCancellationAsync(string signalPath, CancellationTokenSource maintenanceCancellation, CancellationToken stopToken, int idleThresholdMinutes)
    {
        while (!stopToken.IsCancellationRequested && !maintenanceCancellation.IsCancellationRequested)
        {
            if (File.Exists(signalPath))
            {
                try { File.Delete(signalPath); } catch (IOException) { }
                maintenanceCancellation.Cancel();
                return;
            }
            if (SystemStatus.GetIdleTime() < TimeSpan.FromMinutes(idleThresholdMinutes))
            {
                AppendLog("Kullanıcı geri döndü; otomatik bakım güvenle durduruluyor.");
                maintenanceCancellation.Cancel();
                return;
            }
            await Task.Delay(TimeSpan.FromSeconds(1), stopToken);
        }
    }

    private static void WriteStatus(string path, string phase, string step, string stepName, string info, double idleMinutes, int needMinutes, bool manual, DateTimeOffset? stepStarted,
        AppBatchProgress? apps = null, WindowsUpdateProgress? windowsUpdate = null, bool appsOnly = false)
    {
        var payload = new
        {
            Phase = phase,
            Apps = apps,
            WindowsUpdate = windowsUpdate,
            AppsOnly = appsOnly,
            Step = step,
            StepName = stepName,
            Info = info,
            IdleMin = idleMinutes,
            NeedMin = needMinutes,
            StepStarted = phase == "Bakim" ? (stepStarted ?? DateTimeOffset.Now).ToString("O", CultureInfo.InvariantCulture) : null,
            Updated = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Pid = Environment.ProcessId,
            Manual = manual
        };
        try { File.WriteAllText(path, JsonSerializer.Serialize(payload)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static void RecordCompletion(DateTimeOffset lastRun, MaintenanceResult result)
    {
        MaintenanceHistoryStore.Append(result);
        var directory = IdleCarePaths.GetWritableStateDirectory();
        var stepDurations = ReadStepDurations(directory);
        var statusPath = Path.Combine(directory, "durum-elle.json");
        RecordCompletedStepDuration(statusPath, result.CompletedSteps, stepDurations, DateTimeOffset.Now);
        WriteState(directory, lastRun, result, stepDurations: stepDurations);
        WriteStatus(statusPath, result.SafetyStopped ? "Durduruldu" : "Tamamlandi", "", "",
            result.SafetyStopped ? "Bakım güvenlik için durduruldu." : "Bakım tamamlandı.",
            SystemStatus.GetIdleTime().TotalMinutes, 1, manual: true, stepStarted: null);
        AppendLog(result.SafetyStopped ? "Bakım geri yükleme noktası oluşturulamadığı için durduruldu." : result.SummaryForLanguage("tr-TR"));
    }

    public static void RecordProgress(MaintenanceSettings settings, MaintenanceProgress progress)
    {
        var directory = IdleCarePaths.GetWritableStateDirectory();
        var statusPath = Path.Combine(directory, "durum-elle.json");
        var stepDurations = ReadStepDurations(directory);
        RecordCompletedStepDuration(statusPath, progress.CompletedSteps, stepDurations, DateTimeOffset.Now);
        var started = ReadStepStarted(statusPath, progress.StepName) ?? DateTimeOffset.Now;
        WriteStatus(statusPath, "Bakim", progress.StepLabel, progress.StepName, progress.Info,
            SystemStatus.GetIdleTime().TotalMinutes, Math.Max(1, settings.BostaDakika), manual: true, started, progress.Apps, progress.WindowsUpdate);
        WriteProgressState(directory, settings.LastMaintenanceAt ?? DateTimeOffset.MinValue, settings.LastHeavyMaintenanceAt ?? DateTimeOffset.MinValue, progress, stepDurations);
        if (!progress.Info.Contains(" · WinGet: %", StringComparison.Ordinal)) AppendLog(progress.Info);
    }

    public static void RecordActivity(MaintenanceSettings settings, string info) => RecordActivity(settings, info, null);

    internal static void RecordActivity(MaintenanceSettings settings, string info, AppBatchProgress? apps)
    {
        var directory = IdleCarePaths.GetWritableStateDirectory();
        var statusPath = Path.Combine(directory, "durum-elle.json");
        var started = ReadStepStarted(statusPath, "Uygulamalar") ?? DateTimeOffset.Now;
        WriteStatus(statusPath, "Bakim", "Uygulama güncellemesi", "Uygulamalar", info,
            SystemStatus.GetIdleTime().TotalMinutes, Math.Max(1, settings.BostaDakika), manual: true, started, apps, appsOnly: true);
        AppendLog(info);
    }

    public static void RecordActivityCompletion(MaintenanceSettings settings, string info)
    {
        var directory = IdleCarePaths.GetWritableStateDirectory();
        var statusPath = Path.Combine(directory, "durum-elle.json");
        var stepDurations = ReadStepDurations(directory);
        RecordCompletedStepDuration(statusPath, ["Uygulamalar"], stepDurations, DateTimeOffset.Now);
        WriteStepDurations(directory, stepDurations);
        WriteStatus(statusPath, "Tamamlandi", "", "", info, SystemStatus.GetIdleTime().TotalMinutes,
            Math.Max(1, settings.BostaDakika), manual: true, null, appsOnly: true);
        AppendLog(info);
    }

    private static DateTimeOffset? ReadStepStarted(string statusPath, string stepName)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(statusPath));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("StepName", out var name) || name.ValueKind != JsonValueKind.String || name.GetString() != stepName ||
                !root.TryGetProperty("StepStarted", out var started) || started.ValueKind != JsonValueKind.String ||
                !DateTimeOffset.TryParse(started.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value)) return null;
            return value;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (JsonException) { return null; }
    }

    public static void ClearManualStatus()
    {
        try { File.Delete(Path.Combine(IdleCarePaths.UserStateDirectory, "durum-elle.json")); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void WriteProgressState(string directory, DateTimeOffset lastRun, DateTimeOffset lastHeavy, MaintenanceProgress progress, IReadOnlyDictionary<string, double> stepDurations)
    {
        var snapshot = new MaintenanceResult();
        snapshot.LastHeavyMaintenanceAt = lastHeavy;
        snapshot.CompletedSteps.AddRange(progress.CompletedSteps);
        snapshot.SummaryLines.AddRange(progress.UpdateSummary);
        WriteState(directory, lastRun, snapshot, includeSummary: false, stepDurations: stepDurations);
    }

    internal static void RecordInterruption(MaintenanceSettings settings, MaintenanceResult result, bool cancelled)
    {
        try
        {
            var directory = IdleCarePaths.GetWritableStateDirectory();
            result.LastHeavyMaintenanceAt ??= settings.LastHeavyMaintenanceAt;
            WriteState(directory, settings.LastMaintenanceAt ?? DateTimeOffset.MinValue, result,
                interruption: cancelled ? "Cancelled" : "Failed");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void WriteState(string directory, DateTimeOffset lastRun, MaintenanceResult result, bool includeSummary = true,
        IReadOnlyDictionary<string, double>? stepDurations = null, string? interruption = null)
    {
        IEnumerable<string> summary = includeSummary ? result.CompletedSteps.Select(step => step switch
        {
            "Temp" => $"Temp|S|Dosya ve önbellek temizliği: {result.DeletedFiles:N0} dosya işlendi ({MaintenanceResult.FormatBytes(result.ReclaimedBytes)}).",
            "Indirilenler" => "Indirilenler|S|İndirilenler temizliği ayarlara göre tamamlandı.",
            "Onbellek" => "Onbellek|S|DNS, Store ve Teslim İyileştirme adımları ayarlara göre tamamlandı.",
            _ => $"{step}|S|Adım tamamlandı."
        }).ToArray() : Array.Empty<string>();
        IEnumerable<string> done = includeSummary ? Array.Empty<string>() : result.CompletedSteps;
        var payload = new
        {
            LastRun = lastRun.ToString("O", CultureInfo.InvariantCulture),
            LastHeavy = (result.LastHeavyMaintenanceAt ?? DateTimeOffset.MinValue).ToString("O", CultureInfo.InvariantCulture),
            Outcome = interruption ?? (!includeSummary ? "Running" : result.SafetyStopped ? "SafetyStopped" : "Completed"),
            Cleanup = includeSummary && !result.SafetyStopped ? result.Summary : null,
            CycleStart = lastRun.ToString("O", CultureInfo.InvariantCulture),
            Done = done,
            Report = result.SkipDetails.Concat(result.Details).Distinct().ToArray(),
            Warnings = Array.Empty<string>(),
            Summary = result.SummaryLines.Count > 0 ? result.SummaryLines : summary,
            StepDurations = stepDurations ?? ReadStepDurations(directory),
            UnusedPrompts = new Dictionary<string, string>()
        };
        try { File.WriteAllText(Path.Combine(directory, "state.json"), JsonSerializer.Serialize(payload)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static Dictionary<string, double> ReadStepDurations(string directory)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "state.json")));
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("StepDurations", out var values) || values.ValueKind != JsonValueKind.Object) return new(StringComparer.Ordinal);
            var durations = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var value in values.EnumerateObject())
                if (value.Value.ValueKind == JsonValueKind.Number && value.Value.TryGetDouble(out var seconds) && seconds is >= 3 and <= 86400) durations[value.Name] = seconds;
            return durations;
        }
        catch (IOException) { return new(StringComparer.Ordinal); }
        catch (UnauthorizedAccessException) { return new(StringComparer.Ordinal); }
        catch (JsonException) { return new(StringComparer.Ordinal); }
    }

    private static void WriteStepDurations(string directory, IReadOnlyDictionary<string, double> stepDurations)
    {
        var path = Path.Combine(directory, "state.json");
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject();
            root["StepDurations"] = JsonSerializer.SerializeToNode(stepDurations);
            File.WriteAllText(path, root.ToJsonString());
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (JsonException) { }
    }

    private static void RecordCompletedStepDuration(string statusPath, IReadOnlyList<string> completedSteps, IDictionary<string, double> durations, DateTimeOffset endedAt)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(statusPath));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            var name = root.TryGetProperty("StepName", out var nameValue) && nameValue.ValueKind == JsonValueKind.String ? nameValue.GetString() : null;
            var startedText = root.TryGetProperty("StepStarted", out var startedValue) && startedValue.ValueKind == JsonValueKind.String ? startedValue.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || !completedSteps.Contains(name, StringComparer.Ordinal) ||
                !DateTimeOffset.TryParse(startedText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var started)) return;
            var seconds = (endedAt - started).TotalSeconds;
            if (seconds is < 3 or > 86400) return;
            durations[name] = durations.TryGetValue(name, out var average) ? average * 0.65 + seconds * 0.35 : seconds;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (JsonException) { }
    }

    private static void AppendLog(string message)
    {
        try
        {
            Directory.CreateDirectory(IdleCarePaths.LogDirectory);
            File.AppendAllText(Path.Combine(IdleCarePaths.LogDirectory, "idlecare.log"), $"{DateTimeOffset.Now:O}  {message}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
