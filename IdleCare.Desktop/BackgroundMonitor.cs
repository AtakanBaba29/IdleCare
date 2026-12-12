using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IdleCare.Desktop;

public static class BackgroundMonitor
{
    private static readonly TimeSpan ErrorRetry = TimeSpan.FromMinutes(1);
    private const string Ready = "Bakım koşulları uygun; bakım başlatılıyor.";

    public static Task RunAsync(CancellationToken cancellationToken) => RunAsync(cancellationToken, null);

    internal static async Task RunAsync(CancellationToken cancellationToken, Func<Task>? prepareNotifications,
        MonitorEfficiency? efficiency = null)
    {
        var settingsStore = new SettingsStore();
        SystemMonitor? monitor = null;
        var stateDirectory = IdleCarePaths.GetWritableStateDirectory();
        var statusPath = Path.Combine(stateDirectory, "durum.json");
        var pause = new AutomaticMaintenancePause(stateDirectory);
        var cancelPath = Path.Combine(stateDirectory, "cancel.request");
        using var wake = new MonitorWake(stateDirectory);
        MaintenanceSettings? settings = null;
        DateTimeOffset? pauseUntil = null;
        DateTimeOffset? retryAfter = null;
        var reload = false;
        var reloadBy = DateTimeOffset.MinValue;
        MonitorWake.Inputs? previousInputs = null;
        string? lastGameModeMessage = null;
        string? lastError = null;
        var idleStatus = new IdleStatus(statusPath);

        while (!cancellationToken.IsCancellationRequested)
        {
            efficiency?.SetWaiting(true);
            TimeSpan delay;
            try
            {
                if (settings is null || reload || DateTimeOffset.UtcNow >= reloadBy)
                {
                    var changed = wake.ConsumeFileChange();
                    var inputs = MonitorWake.Inputs.Read(stateDirectory);
                    if (settings is null || changed || inputs != previousInputs || wake.Fallback
                        || settingsStore.LastLoadWarning is not null)
                    {
                        settings = await settingsStore.LoadMonitorAsync();
                        // Absent pause files are the normal case. The preflight below
                        // always checks the actual file before starting work.
                        pauseUntil = File.Exists(pause.FilePath) ? pause.ActiveUntil(DateTimeOffset.Now) : null;
                        previousInputs = inputs;
                    }
                    reloadBy = DateTimeOffset.UtcNow.AddMinutes(30);
                    monitor = null;
                    reload = false;
                    if (settingsStore.LastLoadWarning is null)
                    {
                        var gameMode = settings.OyunModuAcikTut ? SystemMaintenanceSteps.EnsureGameMode(settings) : null;
                        if (gameMode != lastGameModeMessage && gameMode is not null) AppendLog(gameMode);
                        lastGameModeMessage = gameMode;
                    }
                }
                var needMinutes = Math.Max(1, settings.BostaDakika);
                if (settingsStore.LastLoadWarning is { } settingsWarning)
                {
                    idleStatus.Report($"Ayarlar gözden geçirilmeli; otomatik bakım durduruldu. {settingsWarning}", 0, needMinutes);
                    await wake.WaitAsync(ErrorRetry, cancellationToken);
                    reload = true;
                    continue;
                }

                var now = DateTimeOffset.Now;
                var idle = SystemStatus.GetIdleTime();
                var idleMinutes = idle.TotalMinutes;
                var wait = WaitBeforeSampling(settings, now, idle, pauseUntil, retryAfter, wake);
                string lastInfo;
                if (wait is { } blocked)
                {
                    monitor = null;
                    delay = blocked.Delay;
                    lastInfo = blocked.Reason;
                }
                else
                {
                    // Only collect CPU and network counters once a run is actually possible.
                    monitor ??= new SystemMonitor();
                    var sample = monitor.GetLoad();
                    lastInfo = LoadReason(settings, sample.CpuPercent, sample.NetworkBytesPerSecond);
                    // With sustained load, check less often and avoid rewriting fluctuating
                    // percentages every few seconds. A settings or power change wakes us early.
                    delay = TimeSpan.FromSeconds(sample.CpuPercent is null ? 5 : 60);
                    if (lastInfo == Ready)
                    {
                        // Always re-read before a run, including after a missed file notification.
                        var latest = await settingsStore.LoadAsync();
                        var latestPause = pause.ActiveUntil(DateTimeOffset.Now);
                        idle = SystemStatus.GetIdleTime();
                        if (wake.Pending || settingsStore.LastLoadWarning is not null
                            || WaitBeforeSampling(latest, DateTimeOffset.Now, idle, latestPause, retryAfter) is not null
                            || LoadReason(latest, sample.CpuPercent, sample.NetworkBytesPerSecond) != Ready)
                        {
                            await wake.WaitAsync(TimeSpan.FromMilliseconds(250), cancellationToken);
                            previousInputs = null;
                            reload = true;
                            continue;
                        }
                        settings = latest;
                        idleMinutes = idle.TotalMinutes;
                        needMinutes = Math.Max(1, settings.BostaDakika);
                        efficiency?.SetWaiting(false);
                        if (prepareNotifications is not null && (settings.Bildirim || settings.KullanilmayanUygulamalariTara))
                            await prepareNotifications();
                        cancellationToken.ThrowIfCancellationRequested();
                        if (wake.Pending || SystemStatus.GetIdleTime().TotalMinutes < needMinutes)
                        {
                            reload = true;
                            continue;
                        }
                        if (File.Exists(cancelPath)) File.Delete(cancelPath);
                        idleStatus.Invalidate();
                        (lastInfo, retryAfter) = await RunAutomaticAsync(settingsStore, settings, stateDirectory,
                            statusPath, cancelPath, idleMinutes, needMinutes, cancellationToken);
                        monitor = null;
                        previousInputs = null;
                        reload = true;
                        delay = TimeSpan.FromSeconds(15);
                    }
                }

                idleStatus.Report(lastInfo, idleMinutes, needMinutes);
                lastError = null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or InvalidOperationException or System.Net.NetworkInformation.NetworkInformationException)
            {
                reload = true;
                monitor = null;
                previousInputs = null;
                delay = ErrorRetry;
                var error = "İzleme durumu okunamadı: " + exception.Message;
                if (lastError != error) AppendLog(error);
                lastError = error;
            }
            efficiency?.SetWaiting(true);
            if (await wake.WaitAsync(delay, cancellationToken)) reload = true;
        }
    }

    // Keep the maintenance state machine and its callbacks out of the standby path.
    private static async Task<(string Info, DateTimeOffset? RetryAfter)> RunAutomaticAsync(
        SettingsStore settingsStore, MaintenanceSettings settings, string stateDirectory, string statusPath,
        string cancelPath, double idleMinutes, int needMinutes, CancellationToken cancellationToken)
    {
        using var maintenanceCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        DateTimeOffset? retryAfter = null;
        var lastInfo = Ready;
        var stepDurations = ReadStepDurations(stateDirectory);
        var tracker = new AutomaticProgress(stateDirectory, settings, stepDurations, DateTimeOffset.Now);
        WriteStatus(statusPath, "Bakim", "Geri yükleme noktası", "GeriYukleme",
            settings.GeriYuklemeNoktasi ? "Bakım öncesi sistem geri yükleme noktası oluşturuluyor." : "Geri yükleme noktası ayarlardan kapalı; adım atlanıyor.",
            idleMinutes, needMinutes, manual: false, tracker.Started);
        AppendLog("WPF arka plan bakımı başladı.");
        using var cancelWatcherStop = new CancellationTokenSource();
        var cancelWatcher = WatchForCancellationAsync(cancelPath, maintenanceCancellation, cancelWatcherStop.Token, needMinutes);
        try
        {
            var result = await new MaintenanceService().RunAsync(settings, maintenanceCancellation.Token, progress =>
            {
                tracker.Report(progress, DateTimeOffset.Now, statusPath, idleMinutes, needMinutes);
            }, manual: false);
            MaintenanceHistoryStore.Append(result);
            if (!result.SafetyStopped)
                settings = await settingsStore.SaveMaintenanceStateAsync(
                    DateTimeOffset.Now,
                    result.LastHeavyMaintenanceAt ?? settings.LastHeavyMaintenanceAt);
            tracker.Finish(result.CompletedSteps, DateTimeOffset.Now);
            WriteState(stateDirectory, settings.LastMaintenanceAt ?? DateTimeOffset.MinValue, result, stepDurations: stepDurations);
            if (result.SafetyStopped)
            {
                retryAfter = DateTimeOffset.Now.AddMinutes(30);
                lastInfo = "Geri yükleme noktası oluşturulamadı; güvenlik için bakım durduruldu. Yönetici izni ve Sistem Korumasını kontrol edin.";
            }
            else
            {
                WriteStatus(statusPath, "Tamamlandi", "", "", "Bakım tamamlandı.", idleMinutes, needMinutes, manual: false, null);
                await SafeRestartService.HandleIfRequiredAsync(settings, result, maintenanceCancellation.Token);
                // The maintenance itself has finished. Only its optional restart can still be cancelled.
                lastInfo = result.SummaryForLanguage(settings.Language);
            }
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
            try { File.Delete(cancelPath); } catch (IOException) { }
        }
        return (lastInfo, retryAfter);
    }

    // One tracker per run. The status file is an output for the UI, never a clock
    // for the process that wrote it. Store ETA history once per completed step.
    internal sealed class AutomaticProgress(string directory, MaintenanceSettings settings,
        Dictionary<string, double> durations, DateTimeOffset started)
    {
        private readonly string _statePath = Path.Combine(directory, "state.json");
        private string _step = "GeriYukleme";
        private MaintenanceProgress? _saved;
        internal DateTimeOffset Started { get; private set; } = started;

        internal static bool SameSummary(MaintenanceProgress? saved, MaintenanceProgress current) =>
            saved is not null && saved.StepName == current.StepName
            && current.CompletedSteps.SequenceEqual(saved.CompletedSteps, StringComparer.Ordinal)
            && current.UpdateSummary.SequenceEqual(saved.UpdateSummary, StringComparer.Ordinal);

        internal void Finish(IReadOnlyList<string> completed, DateTimeOffset now)
        {
            if (_step.Length != 0 && completed.Contains(_step, StringComparer.Ordinal))
                LearnDuration(durations, _step, Started, now);
            _step = string.Empty;
        }

        internal void Report(MaintenanceProgress progress, DateTimeOffset now, string statusPath,
            double idleMinutes, int needMinutes)
        {
            if (progress.StepName != _step)
            {
                Finish(progress.CompletedSteps, now);
                _step = progress.StepName;
                Started = now;
            }

            // Live percentages and messages always go to the status file. The summary
            // depends only on completed steps, durations and update summaries.
            WriteStatus(statusPath, "Bakim", progress.StepLabel, _step, progress.Info, idleMinutes,
                needMinutes, manual: false, Started, progress.Apps, progress.WindowsUpdate);
            if (SameSummary(_saved, progress) && File.Exists(_statePath)) return;
            _saved = WriteProgressState(directory, settings.LastMaintenanceAt ?? DateTimeOffset.MinValue,
                settings.LastHeavyMaintenanceAt ?? DateTimeOffset.MinValue, progress, durations) ? progress : null;
        }
    }

    private static void LearnDuration(IDictionary<string, double> durations, string name,
        DateTimeOffset started, DateTimeOffset endedAt)
    {
        var seconds = (endedAt - started).TotalSeconds;
        if (seconds is < 3 or > 86400) return;
        durations[name] = durations.TryGetValue(name, out var average) ? average * 0.65 + seconds * 0.35 : seconds;
    }

    internal static (TimeSpan Delay, string Reason)? WaitBeforeSampling(MaintenanceSettings settings,
        DateTimeOffset now, TimeSpan idle, DateTimeOffset? pauseUntil, DateTimeOffset? retryAfter,
        MonitorWake? wake = null)
    {
        wake?.WatchBattery(false);
        if (pauseUntil is { } end && end > now)
            return (end - now, AutomaticMaintenancePause.WaitingMessage);
        if (retryAfter is { } retry && retry > now)
            return (retry - now, $"Bakım tekrar denenmeden önce {retry:dd.MM.yyyy HH:mm} bekleniyor.");
        if (settings.InvalidMaintenanceTimestamp || settings.LastMaintenanceAt > now)
            return (TimeSpan.FromMinutes(30), MaintenancePlan.InvalidLastRun);
        if (settings.LastMaintenanceAt is { } lastRun)
        {
            if (MaintenancePlan.NextRun(lastRun, settings.BakimAraligiSaat) is not { } next)
                return (TimeSpan.FromMinutes(30), MaintenancePlan.InvalidLastRun);
            if (next > now)
                return (next - now, string.Create(CultureInfo.InvariantCulture, $"Bakım aralığı bekleniyor; en erken {next:dd.MM.yyyy HH:mm}."));
        }
        var remaining = TimeSpan.FromMinutes(Math.Max(1, settings.BostaDakika)) - idle;
        if (remaining > TimeSpan.Zero)
            return (remaining, "Bilgisayarın boşta kalması bekleniyor.");
        wake?.WatchBattery(settings.DusukPildeBakimiErtele);
        if (settings.DusukPildeBakimiErtele && SystemStatus.GetPowerStatus() is { OnBattery: true, BatteryPercent: { } battery } && battery < settings.MinimumPilYuzdesi)
            return (TimeSpan.FromMinutes(2), $"Pil düzeyi < %{settings.MinimumPilYuzdesi}. Otomatik bakım ertelendi.");
        return null;
    }

    internal static string LoadReason(MaintenanceSettings settings, double? cpu, double networkBytesPerSecond)
    {
        if (cpu is null) return "İşlemci kullanımı ölçülüyor.";
        if (cpu > settings.CpuEsigiYuzde) return $"İşlemci kullanımı yüksek (> %{settings.CpuEsigiYuzde}). Otomatik bakım ertelendi.";
        var networkKbs = networkBytesPerSecond / 1024d;
        if (networkKbs > settings.AgEsigiKBs) return $"Ağ trafiği yüksek (> {settings.AgEsigiKBs:N0} KB/sn). Otomatik bakım ertelendi.";
        return Ready;
    }

    internal sealed class IdleStatus(string path)
    {
        private string? _info;
        private int _minutes;
        public void Invalidate() => _info = null;

        public bool Report(string info, double idle, int minutes)
        {
            // The UI reads the live Windows idle counter. Never use this file as a clock.
            if (_info == info && _minutes == minutes && File.Exists(path)) return false;
            // Only idle fields consumed by the reader. Avoid loading update/maintenance
            // serializers when waiting for hours before the first scheduled run.
            try
            {
                var buffer = new System.Buffers.ArrayBufferWriter<byte>(384);
                using (var writer = new Utf8JsonWriter(buffer))
                {
                    writer.WriteStartObject();
                    writer.WriteString("Phase"u8, "Idle"u8);
                    writer.WriteString("Info"u8, info);
                    writer.WriteNumber("IdleMin"u8, idle);
                    writer.WriteNumber("NeedMin"u8, minutes);
                    writer.WriteString("Updated"u8, DateTimeOffset.Now);
                    writer.WriteNumber("Pid"u8, Environment.ProcessId);
                    writer.WriteBoolean("Manual"u8, false);
                    writer.WriteEndObject();
                }
                File.WriteAllBytes(path, buffer.WrittenSpan);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            _info = info;
            _minutes = minutes;
            return true;
        }
    }

    private static async Task WatchForCancellationAsync(string signalPath, CancellationTokenSource maintenanceCancellation, CancellationToken stopToken, int idleThresholdMinutes)
    {
        while (!stopToken.IsCancellationRequested && !maintenanceCancellation.IsCancellationRequested)
        {
            if (File.Exists(signalPath))
            {
                try { File.Delete(signalPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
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

    private static bool WriteStatus(string path, string phase, string step, string stepName, string info, double idleMinutes, int needMinutes, bool manual, DateTimeOffset? stepStarted,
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
        try { File.WriteAllText(path, JsonSerializer.Serialize(payload)); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static void RecordCompletion(DateTimeOffset lastRun, MaintenanceResult result)
    {
        MaintenanceHistoryStore.Append(result);
        var directory = IdleCarePaths.GetWritableStateDirectory();
        var stepDurations = ReadStepDurations(directory);
        var statusPath = Path.Combine(directory, "durum-elle.json");
        RecordCompletedStepDuration(ReadManualStep(statusPath), result.CompletedSteps, stepDurations, DateTimeOffset.Now);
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
        var previous = ReadManualStep(statusPath);
        var now = DateTimeOffset.Now;
        RecordCompletedStepDuration(previous, progress.CompletedSteps, stepDurations, now);
        var started = previous is { } step && step.Name == progress.StepName ? step.Started : now;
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
        var started = ReadManualStep(statusPath, appsOnly: true) is { Name: "Uygulamalar" } step
            ? step.Started : DateTimeOffset.Now;
        WriteStatus(statusPath, "Bakim", "Uygulama güncellemesi", "Uygulamalar", info,
            SystemStatus.GetIdleTime().TotalMinutes, Math.Max(1, settings.BostaDakika), manual: true, started, apps, appsOnly: true);
        AppendLog(info);
    }

    public static void RecordActivityCompletion(MaintenanceSettings settings, string info)
    {
        var directory = IdleCarePaths.GetWritableStateDirectory();
        var statusPath = Path.Combine(directory, "durum-elle.json");
        var stepDurations = ReadStepDurations(directory);
        if (ReadManualStep(statusPath, appsOnly: true) is { Name: "Uygulamalar" } step)
        {
            LearnDuration(stepDurations, step.Name, step.Started, DateTimeOffset.Now);
            if (stepDurations.ContainsKey(step.Name)) WriteStepDurations(directory, stepDurations);
        }
        WriteStatus(statusPath, "Tamamlandi", "", "", info, SystemStatus.GetIdleTime().TotalMinutes,
            Math.Max(1, settings.BostaDakika), manual: true, null, appsOnly: true);
        AppendLog(info);
    }

    private static (string Name, DateTimeOffset Started)? ReadManualStep(string statusPath, bool appsOnly = false)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(statusPath));
            return ParseManualStep(document.RootElement, appsOnly, DateTimeOffset.Now);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (JsonException) { return null; }
    }

    internal static (string Name, DateTimeOffset Started)? ParseManualStep(JsonElement root, bool appsOnly, DateTimeOffset now)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("Pid", out var pid) || pid.ValueKind != JsonValueKind.Number ||
            !pid.TryGetInt32(out var owner) || owner != Environment.ProcessId ||
            !root.TryGetProperty("Phase", out var phase) || phase.ValueKind != JsonValueKind.String || !phase.ValueEquals("Bakim") ||
            !root.TryGetProperty("Manual", out var manual) || manual.ValueKind != JsonValueKind.True ||
            !root.TryGetProperty("AppsOnly", out var mode) || mode.ValueKind != (appsOnly ? JsonValueKind.True : JsonValueKind.False) ||
            !root.TryGetProperty("StepName", out var name) || name.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(name.GetString()) ||
            !root.TryGetProperty("StepStarted", out var started) || started.ValueKind != JsonValueKind.String ||
            !started.TryGetDateTimeOffset(out var value) || value > now) return null;
        return (name.GetString()!, value);
    }

    public static void ClearManualStatus()
    {
        try { File.Delete(Path.Combine(IdleCarePaths.UserStateDirectory, "durum-elle.json")); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static bool WriteProgressState(string directory, DateTimeOffset lastRun, DateTimeOffset lastHeavy, MaintenanceProgress progress, IReadOnlyDictionary<string, double> stepDurations)
    {
        var snapshot = new MaintenanceResult();
        snapshot.LastHeavyMaintenanceAt = lastHeavy;
        snapshot.CompletedSteps.AddRange(progress.CompletedSteps);
        snapshot.SummaryLines.AddRange(progress.UpdateSummary);
        return WriteState(directory, lastRun, snapshot, includeSummary: false, stepDurations: stepDurations);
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

    private static bool WriteState(string directory, DateTimeOffset lastRun, MaintenanceResult result, bool includeSummary = true,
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
        try { File.WriteAllText(Path.Combine(directory, "state.json"), JsonSerializer.Serialize(payload)); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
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
            var exists = File.Exists(path);
            var root = exists ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : new JsonObject();
            if (root is null) return;
            root["StepDurations"] = JsonSerializer.SerializeToNode(stepDurations);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, root.ToJsonString());
                File.Move(temporary, path, overwrite: exists);
            }
            finally { File.Delete(temporary); }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (JsonException) { }
    }

    private static void RecordCompletedStepDuration((string Name, DateTimeOffset Started)? previous,
        IReadOnlyList<string> completedSteps, IDictionary<string, double> durations, DateTimeOffset endedAt)
    {
        if (previous is { } step && completedSteps.Contains(step.Name, StringComparer.Ordinal))
            LearnDuration(durations, step.Name, step.Started, endedAt);
    }

    private static void AppendLog(string message)
    {
        try
        {
            Directory.CreateDirectory(IdleCarePaths.LogDirectory);
            // Keep the current log and one previous segment. Maintenance history has its own store.
            var log = new FileInfo(Path.Combine(IdleCarePaths.LogDirectory, "idlecare.log"));
            if (log.Exists && log.Length >= 1024 * 1024)
                File.Move(log.FullName, log.FullName + ".1", overwrite: true);
            File.AppendAllText(log.FullName, $"{DateTimeOffset.Now:O}  {message}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
