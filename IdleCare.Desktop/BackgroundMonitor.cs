using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IdleCare.Desktop;

public static class BackgroundMonitor
{
    private static readonly Lazy<long> OwnerStart = new(() =>
    {
        using var owner = Process.GetCurrentProcess();
        return owner.StartTime.ToUniversalTime().Ticks;
    });
    private static readonly TimeSpan ErrorRetry = TimeSpan.FromMinutes(1);
    private const string Ready = "Bakım koşulları uygun; bakım başlatılıyor.";

    public static Task RunAsync(CancellationToken cancellationToken) => RunAsync(cancellationToken, null);

    internal static async Task RunAsync(CancellationToken cancellationToken, Func<Task>? prepareNotifications,
        MonitorEfficiency? efficiency = null, CancellationToken stopAfterWork = default, Action<MaintenanceSettings>? setPreferences = null)
    {
        // Exit must wake idle waits without cancelling maintenance, history writes
        // or the restart decision. Only the original token reaches active work.
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopAfterWork);
        var waitToken = waiting.Token;
        var settingsStore = new SettingsStore();
        SystemMonitor? monitor = null;
        var stateDirectory = IdleCarePaths.GetWritableStateDirectory();
        var statusPath = Path.Combine(stateDirectory, "durum.json");
        var pause = new AutomaticMaintenancePause(stateDirectory);
        var cancelPath = Path.Combine(stateDirectory, "cancel.request");
        using var wake = new MonitorWake(stateDirectory);
        var shaders = CacheCleanup.ShaderQueue.ForUser();
        MaintenanceSettings? settings = null;
        DateTimeOffset? pauseUntil = null;
        DateTimeOffset? retryAfter = null;
        var reload = false;
        var reloadBy = DateTimeOffset.MinValue;
        MonitorWake.Inputs? previousInputs = null;
        string? lastGameModeMessage = null;
        string? lastError = null;
        var idleStatus = new IdleStatus(statusPath);

        while (!waitToken.IsCancellationRequested)
        {
            efficiency?.SetWaiting(true);
            TimeSpan delay;
            try
            {
                if (settings is null || reload || DateTimeOffset.UtcNow >= reloadBy)
                {
                    var changed = wake.ConsumeFileChange();
                    var inputs = MonitorWake.Inputs.Read(stateDirectory);
                    shaders.Refresh(Environment.TickCount64);
                    if (settings is null || changed || inputs != previousInputs || wake.Fallback
                        || settingsStore.LastLoadWarning is not null)
                    {
                        settings = await settingsStore.LoadMonitorAsync();
                        setPreferences?.Invoke(settings);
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
                    await wake.WaitAsync(ErrorRetry, waitToken);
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
                    if ((pauseUntil is null || pauseUntil <= now) && !settings.InvalidMaintenanceTimestamp
                        && settings.LastMaintenanceAt is { } last && last <= now
                        && MaintenancePlan.NextRun(last, settings.BakimAraligiSaat) > now)
                    {
                        delay = shaders.Poll(Environment.TickCount64, delay, () =>
                        {
                            var sweep = MaintenanceService.ExecuteWithMaintenanceLock(() =>
                            {
                                if (waitToken.IsCancellationRequested || wake.Pending || MonitorWake.Inputs.Read(stateDirectory) != previousInputs
                                    || pause.ActiveUntil(DateTimeOffset.Now) != null)
                                    throw new InvalidOperationException("Bakım ayarları değişti.");
                                return shaders.Process(settings, DateTimeOffset.UtcNow, cancellationToken);
                            });
                            if (sweep.Removed + sweep.OnClose + sweep.Failed > 0)
                                AppendLog($"Kilitli önbellekler · Silinen: {sweep.Removed}, kapanınca silinecek: {sweep.OnClose}, bekleyen: {sweep.Remaining}, hata: {sweep.Failed}.");
                            return sweep;
                        });
                    }
                }
                else
                {
                    // Only collect CPU and network counters once a run is actually possible.
                    monitor ??= new SystemMonitor();
                    var sample = monitor.GetLoad();
                    lastInfo = LoadReason(settings, sample.CpuPercent, sample.NetworkBytesPerSecond);
                    // With sustained load, check less often and avoid rewriting fluctuating
                    // percentages every few seconds. A settings or power change wakes us early.
                    delay = TimeSpan.FromSeconds(sample.CpuPercent is null || sample.NetworkBytesPerSecond is null ? 5 : 60);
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
                            await wake.WaitAsync(TimeSpan.FromMilliseconds(250), waitToken);
                            previousInputs = null;
                            reload = true;
                            continue;
                        }
                        settings = latest;
                        idleMinutes = idle.TotalMinutes;
                        needMinutes = Math.Max(1, settings.BostaDakika);
                        efficiency?.SetWaiting(false);
                        if (prepareNotifications is not null && settings.KullanilmayanUygulamalariTara)
                            await prepareNotifications();
                        waitToken.ThrowIfCancellationRequested();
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
            if (await wake.WaitAsync(delay, waitToken)) reload = true;
        }
    }

    // Keep the maintenance state machine and its callbacks out of the standby path.
    private static async Task<(string Info, DateTimeOffset? RetryAfter)> RunAutomaticAsync(
        SettingsStore settingsStore, MaintenanceSettings settings, string stateDirectory, string statusPath,
        string cancelPath, double idleMinutes, int needMinutes, CancellationToken cancellationToken)
    {
        if (MaintenanceService.Gate.FileOperationActive)
            return (MaintenanceGate.FileBusy, DateTimeOffset.Now.AddMinutes(1));
        using var maintenanceCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        DateTimeOffset? retryAfter = null;
        var lastInfo = Ready;
        var stepDurations = ReadStepDurations(stateDirectory);
        var tracker = new AutomaticProgress(stateDirectory, settings, stepDurations, DateTimeOffset.Now, Environment.TickCount64);
        WriteStatus(statusPath, "Bakim", "Geri yükleme noktası", "GeriYukleme",
            settings.GeriYuklemeNoktasi ? "Bakım öncesi sistem geri yükleme noktası oluşturuluyor." : "Geri yükleme noktası ayarlardan kapalı; adım atlanıyor.",
            idleMinutes, needMinutes, manual: false, tracker.Started);
        AppendLog("WPF arka plan bakımı başladı.");
        using var cancelWatcherStop = new CancellationTokenSource();
        var cycle = new AutomaticCycle(stateDirectory, stepDurations);
        var cancelWatcher = WatchForCancellationAsync(cancelPath, maintenanceCancellation, cancelWatcherStop.Token, needMinutes, cycle);
        try
        {
            var result = await new MaintenanceService().RunCoreAsync(settings, maintenanceCancellation.Token, progress =>
            {
                tracker.Report(progress, DateTimeOffset.Now, statusPath, idleMinutes, needMinutes);
            }, manual: false, cycle: cycle);
            if (!result.SafetyStopped)
                settings = await settingsStore.SaveMaintenanceStateAsync(
                    DateTimeOffset.Now,
                    result.LastHeavyMaintenanceAt ?? settings.LastHeavyMaintenanceAt);
            tracker.Finish(result.MeasuredSteps, Environment.TickCount64);
            WriteState(stateDirectory, settings.LastMaintenanceAt ?? DateTimeOffset.MinValue, result, stepDurations: stepDurations);
            if (result.SafetyStopped)
            {
                retryAfter = DateTimeOffset.Now.AddMinutes(30);
                lastInfo = result.RestoreMessage;
            }
            else
            {
                WriteStatus(statusPath, result.StatusPhase, "", "", MaintenanceResult.Title(result.Outcome), idleMinutes, needMinutes, manual: false, null);
                await SafeRestartService.HandleIfRequiredAsync(settings, result, maintenanceCancellation.Token);
                // The maintenance itself has finished. Only its optional restart can still be cancelled.
                lastInfo = result.SummaryForLanguage(settings.Language);
            }
            AppendLog(lastInfo);
        }
        catch (OperationCanceledException)
        {
            if (cycle.ExplicitCancel && !cancellationToken.IsCancellationRequested)
            {
                AutomaticCycle.Clear(stateDirectory);
                try { AutomaticCycle.CancelPlan(stateDirectory, settings, DateTimeOffset.Now); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    retryAfter = DateTimeOffset.Now.AddHours(settings.MinimumHoursBetweenRuns);
                    AppendLog("İptal sonrası bekleme süresi kaydedilemedi.");
                }
            }
            lastInfo = cycle.Paused && !cycle.ExplicitCancel ? AutomaticCycle.PausedMessage : "Bakım isteği iptal edildi.";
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
            try { File.Delete(cancelPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            if (settings.Backup.Enabled) TrayBridge.Send(TrayBridge.Window, TrayCommand.Refresh);
        }
        return (lastInfo, retryAfter);
    }

    // One tracker per run. The status file is an output for the UI, never a clock
    // for the process that wrote it. Store ETA history once per completed step.
    internal sealed class AutomaticProgress(string directory, MaintenanceSettings settings,
        StepHistory durations, DateTimeOffset started, long startedTick)
    {
        private readonly string _statePath = Path.Combine(directory, "state.json");
        private string _step = "GeriYukleme";
        private MaintenanceProgress? _saved;
        internal DateTimeOffset Started { get; private set; } = started;

        internal static bool SameSummary(MaintenanceProgress? saved, MaintenanceProgress current) =>
            saved is not null && saved.StepName == current.StepName
            && current.StageOrder.SequenceEqual(saved.StageOrder)
            && current.CompletedSteps.SequenceEqual(saved.CompletedSteps, StringComparer.Ordinal)
            && current.UpdateSummary.SequenceEqual(saved.UpdateSummary, StringComparer.Ordinal);

        internal void Finish(IReadOnlyList<string> completed, long tick)
        {
            // Validation of a resumed plan is not a sample of restore point creation time.
            if (_step.Length != 0 && completed.Contains(_step, StringComparer.Ordinal)
                && _saved?.ValidatingPlan != true)
                durations.Learn(_step, (tick - startedTick) / 1000d);
            _step = string.Empty;
        }

        internal void Report(MaintenanceProgress progress, DateTimeOffset now, string statusPath,
            double idleMinutes, int needMinutes)
        {
            if (progress.StepName != _step)
            {
                Finish(progress.MeasuredSteps, progress.ReportedTick);
                _step = progress.StepName;
                Started = now;
                startedTick = progress.ReportedTick;
            }

            // Live percentages and messages always go to the status file. The summary
            // depends only on completed steps, durations and update summaries.
            WriteStatus(statusPath, "Bakim", progress.StepLabel, _step, progress.Info, idleMinutes,
                needMinutes, manual: false, Started, progress.Apps, progress.WindowsUpdate, startedTick: startedTick,
                validatingPlan: progress.ValidatingPlan);
            if (SameSummary(_saved, progress) && File.Exists(_statePath)) return;
            _saved = WriteProgressState(directory, settings.LastMaintenanceAt ?? DateTimeOffset.MinValue,
                settings.LastHeavyMaintenanceAt ?? DateTimeOffset.MinValue, progress, durations) ? progress : null;
        }
    }

    internal static (TimeSpan Delay, string Reason)? WaitBeforeSampling(MaintenanceSettings settings,
        DateTimeOffset now, TimeSpan idle, DateTimeOffset? pauseUntil, DateTimeOffset? retryAfter,
        MonitorWake? wake = null)
    {
        wake?.WatchBattery(false);
        if (pauseUntil is { } end && end > now)
            return (end - now, AutomaticMaintenancePause.WaitingMessage);
        if (retryAfter is { } retry && retry > now)
            return (retry - now, $"Bakımın yeniden deneneceği zaman: {retry:dd.MM.yyyy HH:mm}");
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

    internal static string LoadReason(MaintenanceSettings settings, double? cpu, double? networkBytesPerSecond)
    {
        if (cpu is null) return "İşlemci kullanımı ölçülüyor.";
        if (cpu > settings.CpuEsigiYuzde) return $"İşlemci kullanımı yüksek (> %{settings.CpuEsigiYuzde}). Otomatik bakım ertelendi.";
        if (networkBytesPerSecond is null) return "Ağ trafiği ölçülüyor.";
        var networkKbs = networkBytesPerSecond.Value / 1024d;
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

    private static async Task WatchForCancellationAsync(string signalPath, CancellationTokenSource maintenanceCancellation, CancellationToken stopToken, int idleThresholdMinutes, AutomaticCycle cycle)
    {
        while (!stopToken.IsCancellationRequested && !maintenanceCancellation.IsCancellationRequested)
        {
            if (File.Exists(signalPath))
            {
                maintenanceCancellation.Cancel();
                return;
            }
            if (SystemStatus.GetIdleTime() < TimeSpan.FromMinutes(idleThresholdMinutes))
            {
                cycle.UserReturned = true;
                AppendLog("Kullanıcı geri döndü; otomatik bakım güvenle durduruluyor.");
                maintenanceCancellation.Cancel();
                return;
            }
            await Task.Delay(TimeSpan.FromSeconds(1), stopToken);
        }
    }

    private static bool WriteStatus(string path, string phase, string step, string stepName, string info, double idleMinutes, int needMinutes, bool manual, DateTimeOffset? stepStarted,
        AppBatchProgress? apps = null, WindowsUpdateProgress? windowsUpdate = null, bool appsOnly = false, long? startedTick = null,
        bool validatingPlan = false)
    {
        var payload = new
        {
            Phase = phase,
            Apps = apps,
            WindowsUpdate = windowsUpdate,
            AppsOnly = appsOnly,
            ValidatingPlan = validatingPlan,
            StartedTick = phase == "Bakim" ? startedTick ?? Environment.TickCount64 : (long?)null,
            UpdatedTick = Environment.TickCount64,
            OwnerStart = OwnerStart.Value,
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
        var written = PublishSnapshot(path, JsonSerializer.Serialize(payload));
        // Completion can arrive before the monitor wakes up to read the new
        // last-run timestamp. A standalone app update never moves that deadline.
        if (written) TrayBridge.NotifyIndicator(settingsChanged: !appsOnly && phase != "Bakim");
        return written;
    }

    private static bool PublishSnapshot(string path, string json)
    {
        // A simultaneous monitor refresh must see either complete snapshot.
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, json);
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public static void RecordCompletion(DateTimeOffset lastRun, MaintenanceResult result)
    {
        var directory = IdleCarePaths.GetWritableStateDirectory();
        var stepDurations = ReadStepDurations(directory);
        var statusPath = Path.Combine(directory, "durum-elle.json");
        RecordCompletedStepDuration(ReadManualStep(statusPath), result.MeasuredSteps, stepDurations, Environment.TickCount64);
        WriteState(directory, lastRun, result, stepDurations: stepDurations);
        WriteStatus(statusPath, result.StatusPhase, "", "", MaintenanceResult.Title(result.Outcome),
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
        RecordCompletedStepDuration(previous, progress.MeasuredSteps, stepDurations, progress.ReportedTick);
        var startedTick = previous?.Name == progress.StepName ? previous.Value.Tick : progress.ReportedTick;
        var started = previous is { } step && step.Name == progress.StepName ? step.Started : now;
        WriteStatus(statusPath, "Bakim", progress.StepLabel, progress.StepName, progress.Info,
            SystemStatus.GetIdleTime().TotalMinutes, Math.Max(1, settings.BostaDakika), manual: true, started, progress.Apps, progress.WindowsUpdate, startedTick: startedTick);
        WriteProgressState(directory, settings.LastMaintenanceAt ?? DateTimeOffset.MinValue, settings.LastHeavyMaintenanceAt ?? DateTimeOffset.MinValue, progress, stepDurations);
        if (!progress.Info.Contains(" · WinGet: %", StringComparison.Ordinal)) AppendLog(progress.Info);
    }

    public static void RecordActivity(MaintenanceSettings settings, string info) => RecordActivity(settings, info, null);

    internal static void RecordActivity(MaintenanceSettings settings, string info, AppBatchProgress? apps)
    {
        var directory = IdleCarePaths.GetWritableStateDirectory();
        var statusPath = Path.Combine(directory, "durum-elle.json");
        var previous = ReadManualStep(statusPath, appsOnly: true);
        var started = previous?.Started ?? DateTimeOffset.Now;
        WriteStatus(statusPath, "Bakim", "Uygulama güncellemesi", "Uygulamalar", info,
            SystemStatus.GetIdleTime().TotalMinutes, Math.Max(1, settings.BostaDakika), manual: true, started, apps, appsOnly: true, startedTick: previous?.Tick);
        AppendLog(info);
    }

    public static void RecordActivityCompletion(MaintenanceSettings settings, string info, string phase = "Tamamlandi")
    {
        var directory = IdleCarePaths.GetWritableStateDirectory();
        var statusPath = Path.Combine(directory, "durum-elle.json");
        var stepDurations = ReadStepDurations(directory);
        if (phase == "Tamamlandi" && ReadManualStep(statusPath, appsOnly: true) is { Name: "Uygulamalar", Tick: { } tick } step)
        {
            stepDurations.Learn(step.Name, (Environment.TickCount64 - tick) / 1000d);
            if (stepDurations.ContainsKey(step.Name)) WriteStepDurations(directory, stepDurations);
        }
        WriteStatus(statusPath, phase, "", "", info, SystemStatus.GetIdleTime().TotalMinutes,
            Math.Max(1, settings.BostaDakika), manual: true, null, appsOnly: true);
        AppendLog(info);
    }

    private static (string Name, DateTimeOffset Started, long? Tick)? ReadManualStep(string statusPath, bool appsOnly = false)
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

    internal static (string Name, DateTimeOffset Started, long? Tick)? ParseManualStep(JsonElement root, bool appsOnly, DateTimeOffset now)
    {
        long? tick = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("StartedTick", out var ticks)
            && ticks.ValueKind == JsonValueKind.Number && ticks.TryGetInt64(out var valueTick)
            && valueTick >= 0 && valueTick <= Environment.TickCount64 ? valueTick : null;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("Pid", out var pid) || pid.ValueKind != JsonValueKind.Number ||
            !pid.TryGetInt32(out var owner) || owner != Environment.ProcessId ||
            (root.TryGetProperty("OwnerStart", out var start) && (start.ValueKind != JsonValueKind.Number ||
                !start.TryGetInt64(out var ownerStart) || ownerStart != OwnerStart.Value)) ||
            !root.TryGetProperty("Phase", out var phase) || phase.ValueKind != JsonValueKind.String || !phase.ValueEquals("Bakim") ||
            !root.TryGetProperty("Manual", out var manual) || manual.ValueKind != JsonValueKind.True ||
            !root.TryGetProperty("AppsOnly", out var mode) || mode.ValueKind != (appsOnly ? JsonValueKind.True : JsonValueKind.False) ||
            !root.TryGetProperty("StepName", out var name) || name.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(name.GetString()) ||
            !root.TryGetProperty("StepStarted", out var started) || started.ValueKind != JsonValueKind.String ||
            !started.TryGetDateTimeOffset(out var value) || (tick is null && value > now)) return null;
        return (name.GetString()!, value, tick);
    }

    public static void ClearManualStatus()
    {
        try { File.Delete(Path.Combine(IdleCarePaths.UserStateDirectory, "durum-elle.json")); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        TrayBridge.NotifyIndicator();
    }

    private static bool WriteProgressState(string directory, DateTimeOffset lastRun, DateTimeOffset lastHeavy, MaintenanceProgress progress, StepHistory stepDurations)
    {
        var snapshot = new MaintenanceResult();
        snapshot.LastHeavyMaintenanceAt = lastHeavy;
        snapshot.CompletedSteps.AddRange(progress.CompletedSteps);
        snapshot.StageOrder = progress.StageOrder;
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
                interruption: result.Cycle?.Paused == true ? "Paused" : cancelled ? "Cancelled" : "Failed");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool WriteState(string directory, DateTimeOffset lastRun, MaintenanceResult result, bool includeSummary = true,
        StepHistory? stepDurations = null, string? interruption = null)
    {
        stepDurations ??= ReadStepDurations(directory);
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
            Outcome = interruption ?? (!includeSummary ? "Running" : result.Outcome),
            UpdatedTick = Environment.TickCount64,
            ReportedAt = DateTimeOffset.Now,
            Cleanup = includeSummary && !result.SafetyStopped ? result.Summary : null,
            CycleStart = lastRun.ToString("O", CultureInfo.InvariantCulture),
            Done = done,
            Order = result.StageOrder,
            Report = result.SkipDetails.Concat(result.Details).Distinct().ToArray(),
            Warnings = Array.Empty<string>(),
            Summary = result.SummaryLines.Count > 0 ? result.SummaryLines : summary,
            StepDurations = stepDurations,
            StepSamples = stepDurations.Samples,
            UnusedPrompts = new Dictionary<string, string>()
        };
        return PublishSnapshot(Path.Combine(directory, "state.json"), JsonSerializer.Serialize(payload));
    }

    private static StepHistory ReadStepDurations(string directory)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "state.json")));
            return StepHistory.Read(document.RootElement);
        }
        catch (IOException) { return new(); }
        catch (UnauthorizedAccessException) { return new(); }
        catch (JsonException) { return new(); }
    }

    private static void WriteStepDurations(string directory, StepHistory stepDurations)
    {
        var path = Path.Combine(directory, "state.json");
        try
        {
            var exists = File.Exists(path);
            var root = exists ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : new JsonObject();
            if (root is null) return;
            root["StepDurations"] = JsonSerializer.SerializeToNode(stepDurations);
            root["StepSamples"] = JsonSerializer.SerializeToNode(stepDurations.Samples);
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

    private static void RecordCompletedStepDuration((string Name, DateTimeOffset Started, long? Tick)? previous,
        IReadOnlyList<string> completedSteps, StepHistory durations, long endedAt)
    {
        if (previous is { Tick: { } tick } step && completedSteps.Contains(step.Name, StringComparer.Ordinal))
            durations.Learn(step.Name, (endedAt - tick) / 1000d);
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
