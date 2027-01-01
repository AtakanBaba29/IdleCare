using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace IdleCare.Desktop;

public sealed record MonitorSegment(string Text, string Tone = "Gray", bool Bold = false);
internal enum MonitorGroup { Status, Schedule, Banner, Notes, Details, Events }

public sealed record MonitorLine(IReadOnlyList<MonitorSegment> Segments, bool IsBlank = false)
{
    internal MonitorGroup Group { get; init; }
    internal double? IdleProgress { get; init; }
    public static MonitorLine Text(string text, string tone = "Gray", bool bold = false) => new([new MonitorSegment(text, tone, bold)]);
    public static MonitorLine Pair(string label, string value, string valueTone = "White") => new([new MonitorSegment(label, "Gray"), new MonitorSegment(value, valueTone)]);
    public static MonitorLine Blank() => new([], true);
}

public static class MonitorStatusReader
{
    internal sealed record Step(string Name, string Short, int ExpectedSeconds);
    internal sealed record State(DateTime LastRun, DateTime LastHeavy, List<string> Done, List<string> Summary, Dictionary<string, double> StepDurations,
        string? Outcome = null, string? Cleanup = null, string[]? Order = null, long? UpdatedTick = null, DateTime? ReportedAt = null);
    internal sealed record Status(string? Phase, string? Step, string? StepName, string? Info, double IdleMin, int NeedMin, DateTime? StepStarted, DateTime? Updated, int Pid, bool Manual, DateTime? Until, string? RestartPhase,
        AppBatchProgress? Apps = null, WindowsUpdateProgress? WindowsUpdate = null, bool AppsOnly = false,
        long? StartedTick = null, long? UpdatedTick = null, long? OwnerStart = null, bool ValidatingPlan = false);
    private static readonly object CacheLock = new();
    private static long? _scheduledTaskStateCachedAt;
    private static int? _scheduledTaskStateCache;
    private static long? _recentEventsCachedAt;
    private static string[] _recentEventsCache = [];
    private static readonly TimeSpan ScheduledTaskCacheDuration = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan RecentEventsCacheDuration = TimeSpan.FromSeconds(10);

    internal static readonly Step[] Steps =
    [
        new("GeriYukleme", "Geri yükleme noktası", 25), new("DosyaYedegi", "Dosya yedeği", 60),
        new("Temp", "Geçici dosyalar", 5),
        new("Indirilenler", "İndirilenler temizliği", 3), new("Onbellek", "Önbellekler (DNS/Store)", 10),
        new("Disk", "Disk ve sistem sağlığı", 5), new("Olaylar", "Olay günlüğü taraması", 3),
        new("WinUpdate", "Windows güncellemeleri", 45), new("Suruculer", "Sürücü güncellemeleri", 30),
        new("Uygulamalar", "Uygulama güncellemeleri", 70), new("Kullanilmayanlar", "Kullanılmayan uygulamalar", 6),
        new("DefenderGuncelle", "Defender tanımları", 12), new("DefenderTarama", "Defender hızlı tarama", 85),
        new("Ram", "RAM temizliği", 5),
        new("AgirIsler", "Bileşen temizliği (DISM)", 150)
    ];

    public static IReadOnlyList<MonitorLine> Build(
        MaintenanceSettings settings,
        bool localMaintenanceRunning = false,
        string? localMaintenanceMessage = null,
        string? localStepName = null,
        DateTime? localStepStartedAt = null,
        bool applicationUpdateOnly = false)
    {
        var now = DateTime.Now;
        var state = CurrentState(settings);
        var background = ReadStatus("durum.json");
        var manual = ReadStatus("durum-elle.json");
        var restart = ReadStatus("restart.json");
        var task = GetCachedScheduledTaskState();
        var active = ActiveStatus(manual, background);
        if (localMaintenanceRunning && active is null)
        {
            active = new Status("Bakim", localMaintenanceMessage ?? "C# bakım adımı çalışıyor", localStepName ?? "Local", localMaintenanceMessage, -1, 0,
                localStepStartedAt ?? now, now, Environment.ProcessId, true, null, null, AppsOnly: applicationUpdateOnly);
        }
        var appResult = manual is { AppsOnly: true, Phase: "Tamamlandi" or "Failed" or "Cancelled" or "Warnings" or "RestartRequired" } ? manual : null;
        DateTimeOffset? pause = null;
        var pauseUnreadable = false;
        if (task == 4 && (active == null || active.AppsOnly))
        {
            var deferral = new AutomaticMaintenancePause(IdleCarePaths.UserStateDirectory);
            try { pause = deferral.ActiveUntil(now); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { pauseUnreadable = true; }
        }
        var pending = active == null && state.Outcome == "Paused"
            ? AutomaticCycle.Pending(IdleCarePaths.UserStateDirectory, settings) : null;
        var lines = Compose(settings, state, active, background, appResult, IsLiveRestart(restart) ? restart : null,
            task, now, Environment.TickCount64, pause, pauseUnreadable, pending);
        foreach (var entry in ReadRecentEvents())
            lines.Add(MonitorLine.Text(entry, "Gray") with { Group = MonitorGroup.Events });
        return lines;
    }

    private static State CurrentState(MaintenanceSettings settings)
    {
        var state = ReadState();
        if (settings.LastMaintenanceAt is { } lastMaintenance && lastMaintenance.LocalDateTime > state.LastRun)
            state = state with { LastRun = lastMaintenance.LocalDateTime, Done = [], Summary = [], Outcome = null, Cleanup = null };
        return state;
    }

    private static Status? ActiveStatus(Status? manual, Status? background) =>
        IsLiveMaintenance(manual) ? manual : IsLiveMaintenance(background) ? background : null;

    // Do not build the console, query Task Scheduler or read event logs on a tray refresh.
    internal static Estimate? ReadTrayEstimate(Func<MaintenanceSettings> activeSettings)
    {
        var active = ActiveStatus(ReadStatus("durum-elle.json"), ReadStatus("durum.json"));
        if (active == null) return null;
        var settings = activeSettings();
        return TrayEstimate(settings, CurrentState(settings), active, DateTime.Now, Environment.TickCount64);
    }

    internal static Estimate TrayEstimate(MaintenanceSettings settings, State state, Status active, DateTime now, long tick)
    {
        var (steps, done) = CurrentSteps(settings, state, active, now);
        return EstimateRemaining(active, steps, done, state.StepDurations, now, tick);
    }

    private static (Step[] Steps, List<string> Done) CurrentSteps(MaintenanceSettings settings, State state,
        Status? active, DateTime now)
    {
        var applicationUpdateOnly = active?.AppsOnly == true;
        var done = applicationUpdateOnly ? new List<string>() : state.Done;
        var lastHeavy = settings.LastHeavyMaintenanceAt ?? (state.LastHeavy == DateTime.MinValue
            ? (DateTimeOffset?)null : new DateTimeOffset(state.LastHeavy));
        var manualRun = !applicationUpdateOnly && active?.Manual == true;
        var heavyDue = done.Contains("AgirIsler") || MaintenancePlan.HeavyDue(settings, manualRun, new DateTimeOffset(now), lastHeavy);
        var steps = applicationUpdateOnly
            ? Steps.Where(step => step.Name == "Uygulamalar").ToArray()
            : Steps.Where(step => MaintenancePlan.Includes(step.Name, settings, heavyDue)).ToArray();
        if (active is { AppsOnly: false } && state is { Outcome: "Running", Order.Length: > 0 })
        {
            // Before plan validation finishes, Order only lists reused work and the restore check.
            // Once the engine reports the real queue, settings edited mid-run apply to the next run.
            if (!active.ValidatingPlan && active.StepName is { } current && current != "GeriYukleme"
                && state.Order.Contains(current) && Steps.Any(step => step.Name == current))
                steps = ApplyOrder(Steps, state.Order, completePlan: true);
            else if (!active.Manual)
                steps = ApplyOrder(steps, state.Order);
        }
        done = steps.Where(step => done.Contains(step.Name)).Select(step => step.Name).ToList();
        return (steps, done);
    }

    internal static List<MonitorLine> Compose(MaintenanceSettings settings, State state, Status? active,
        Status? background, Status? appResult, Status? restart, int? task, DateTime now, long tick,
        DateTimeOffset? pauseUntil = null, bool pauseUnreadable = false, CycleCheckpoint? pending = null)
    {
        var applicationUpdateOnly = active?.AppsOnly == true;
        var (steps, done) = CurrentSteps(settings, state, active, now);
        var localNow = new DateTimeOffset(now);
        var restartActive = restart is not null;
        // Persisted uptimes are comparable only within the current Windows session.
        // Check the date of terminal snapshots before using uptime to order two recent results.
        bool Recent(long? stamp, DateTime? written) => written.HasValue && Math.Abs((now - written.Value).TotalSeconds) <= 30
            && Elapsed(stamp, tick, written, now) is >= 0 and <= 30;
        var reported = state.ReportedAt ?? state.LastRun;
        var recentState = active is null && !restartActive && Recent(state.UpdatedTick, reported);
        var recentApp = active is null && !restartActive && appResult is not null
            && Recent(appResult.UpdatedTick, appResult.Updated)
            && (!recentState || (appResult.UpdatedTick.HasValue && state.UpdatedTick.HasValue
                && appResult.UpdatedTick != state.UpdatedTick
                ? appResult.UpdatedTick > state.UpdatedTick : appResult.Updated >= reported));
        var recentCompletion = recentState && state.Outcome == "Completed" && state.UpdatedTick.HasValue;
        var lines = new List<MonitorLine>();
        var outcome = state.Outcome ?? LegacyOutcome(state);
        if (outcome == "Completed" && state.UpdatedTick is null && LegacyOutcome(state) is "Warnings" or "Failed" or "SafetyStopped")
            outcome = LegacyOutcome(state);
        if (active is null && !recentApp && outcome == "Paused")
        {
            if (pending != null)
            {
                var completed = steps.Count(step => pending.Completed.Contains(step.Name));
                var message = task == 4 && !pauseUnreadable && !(pauseUntil > localNow)
                    ? AutomaticCycle.PausedMessage : "Bakım duraklatıldı";
                lines.Add(MonitorLine.Text($"{completed}/{steps.Length}  ·  " + message, "Cyan") with { Group = MonitorGroup.Banner });
                outcome = null; // The progress banner already describes this interruption.
            }
            else outcome = "PlanClosed";
        }

        if (task is null)
            lines.Add(MonitorLine.Pair("Arka plan    : ", "KURULU DEĞİL  (otomatik izleme görevi bulunamadı)", "Red"));
        else if (task == 4)
            lines.Add(MonitorLine.Pair("Arka plan    : ", "● Çalışıyor, bilgisayarı izliyor", "Green"));
        else
            lines.Add(MonitorLine.Pair("Arka plan    : ", $"ÇALIŞMIYOR (görev durumu: {task})", "Red"));

        if (active is not null)
        {
            var kind = active.Manual ? "elle başlatıldı" : "otomatik başlatıldı";
            lines.Add(MonitorLine.Pair("Durum        : ", $"▶ BAKIM ÇALIŞIYOR ({kind})", "Green"));
            var estimate = EstimateRemaining(active, steps, done, state.StepDurations, now, tick);
            if (active.Apps is { } apps)
            {
                lines.Add(new MonitorLine([
                    new("İşlenen", "Gray"), new(" " + AppBatchProgress.Ratio(apps.Processed, apps.Total, settings.Language), "Cyan", true),
                    new("   ·   ", "DarkGray"), new("Güncellenen", "Gray"),
                    new(" " + AppBatchProgress.Ratio(apps.Updated, apps.Total, settings.Language), "Green", true)
                ]));
            }
            if (active.StepName == "DosyaYedegi" && !string.IsNullOrWhiteSpace(active.Info))
                lines.Add(new MonitorLine([new("Dosya yedeği"), new("   ·   "), new(active.Info, "Cyan")]));
            else if ((active.StepName == "Uygulamalar" || active.Info?.StartsWith("Windows Update · ") == true) && !string.IsNullOrWhiteSpace(active.Info))
                lines.Add(MonitorLine.Pair(active.StepName == "Uygulamalar" ? "Uygulamalar  : " : "Windows Update: ", active.Info, "Cyan"));
            if (!applicationUpdateOnly)
                lines.Add(new MonitorLine([new("Tahmini ilerleme: ", "Gray"), new('[' + GetBar(estimate.Percent / 100d, 24) + ']', "Cyan"), new($" %{estimate.Percent}  ({estimate.Processed}/{steps.Length} adım)", "White")]));
            var etaSegments = new List<MonitorSegment> { new("Kalan Süre   : ", "Gray") };
            if (estimate.WaitingForCurrent)
            {
                etaSegments.Add(new("İşlem sürüyor · Kalan süre hesaplanamıyor", "Yellow"));
            }
            else
            {
                var duration = FormatSpan(TimeSpan.FromSeconds(estimate.Seconds), settings.Language);
                etaSegments.Add(new("~" + duration, "Yellow"));
                etaSegments.Add(new($"   (Tahmini bitiş: {now.AddSeconds(estimate.Seconds):dd.MM HH:mm})", "Gray"));
            }
            lines.Add(new MonitorLine(etaSegments));
            if (!string.IsNullOrWhiteSpace(active.Step)) lines.Add(MonitorLine.Pair("Aktif Adım   : ", active.Step, "White"));
        }
        else
        {
            if (recentApp && appResult is not null)
            {
                lines.Add(MonitorLine.Text(MaintenanceResult.Title(appResult.Phase, appsOnly: true),
                    ResultTone(appResult.Phase), true) with { Group = MonitorGroup.Banner });
                if (appResult.Phase == "Tamamlandi") lines.Add(ZeroEta(settings.Language));
                if (!string.IsNullOrWhiteSpace(appResult.Info)) lines.Add(MonitorLine.Text(appResult.Info, "Cyan"));
            }
            else
            {
                // Only the current checkpoint can promise a resume. A dead
                // worker's last progress record is not an idle status.
                var info = background is { Phase: "Idle" } ? background.Info : null;
                if (task == 4 && !string.IsNullOrWhiteSpace(info) && info != AutomaticMaintenancePause.WaitingMessage
                    && info != state.Cleanup
                    && !(state.Cleanup != null && info.Contains('•') && info == UiTranslations.Translate(state.Cleanup, settings.Language))
                    && info != AutomaticCycle.PausedMessage
                    && info != MaintenancePlan.InvalidLastRun
                    && !info.StartsWith("Bakım aralığı bekleniyor", StringComparison.Ordinal))
                    lines.Add(MonitorLine.Pair("Durum        : ", info, "Gray"));
                if (task == 4 && background is { Phase: "Idle", NeedMin: > 0, IdleMin: >= 0 })
                {
                    // Idle records are event-driven. Reading Windows here also resets the bar on user input.
                    var idle = Math.Min(SystemStatus.GetIdleTime().TotalMinutes, background.NeedMin);
                    lines.Add(MonitorLine.Pair("Hareketsiz   : ", $"{idle:N1} / {background.NeedMin} dk", "Gray")
                        with { IdleProgress = idle / background.NeedMin });
                }
            }
        }

        if (restartActive)
        {
            if (restart is { RestartPhase: "RestartCountdown", Until: { } until })
            {
                lines.Add(MonitorLine.Pair("Yeniden başlatma: ", RestartCountdown(until - now, settings.Language), "Yellow"));
            }
            else lines.Add(MonitorLine.Pair("Yeniden başlatma: ", "güncelleme istedi; bilgisayarın boşta kalması bekleniyor (iptal edilebilir)", "Yellow"));
        }

        DateTimeOffset? due = null;
        if (settings.InvalidMaintenanceTimestamp || state.LastRun > now ||
            (task == 4 && background?.Info == MaintenancePlan.InvalidLastRun))
            lines.Add(MonitorLine.Text(MaintenancePlan.InvalidLastRun, "Yellow"));
        else if (state.LastRun > DateTime.MinValue)
        {
            var last = new DateTimeOffset(state.LastRun.ToUniversalTime());
            if (MaintenancePlan.NextRun(last, settings.BakimAraligiSaat) is { } next)
            {
                lines.Add(MonitorLine.Pair("Son bakım    : ", $"{state.LastRun:dd.MM.yyyy HH:mm}   ({FormatSpan(localNow - last, settings.Language)} önce)", "White"));
                due = next;
            }
            else lines.Add(MonitorLine.Text(MaintenancePlan.InvalidLastRun, "Yellow"));
        }
        else
        {
            lines.Add(MonitorLine.Pair("Son bakım    : ", "henüz tamamlanmadı", "Yellow"));
            if (pauseUntil > localNow) due = localNow;
        }
        if (task == 4 && (active is null || applicationUpdateOnly))
        {
            if (pauseUnreadable)
                lines.Add(MonitorLine.Text("Erteleme bilgisi okunamadı.", "Yellow"));
            else if (due is { } scheduled)
            {
                var next = MaintenancePlan.ApplyDeferral(scheduled, localNow, pauseUntil);
                var text = next > localNow
                    ? $"en erken {next:dd.MM.yyyy HH:mm}   ({FormatCountdown(next - localNow, settings.Language)} sonra)"
                    : "zamanı geldi, bilgisayar boşta kalınca başlar";
                lines.Add(MonitorLine.Pair("Sonraki      : ", text, next > localNow ? "White" : "Yellow"));
            }
        }

        if (active is null)
        {
            for (int index = 0; index < lines.Count; index++)
                if (lines[index].Group != MonitorGroup.Banner) lines[index] = lines[index] with { Group = MonitorGroup.Schedule };
        }
        else
        {
            lines.Add(MonitorLine.Blank());
            lines.Add(MonitorLine.Text("Adımlar", "Cyan", true));
            var activeIndex = ActiveIndex(steps, active.StepName);
            for (var i = 0; i < steps.Length; i++)
            {
                var step = steps[i];
                if (activeIndex == i)
                {
                    var seconds = Elapsed(active.StartedTick, tick, active.StepStarted, now);
                    var elapsed = seconds >= 1 ? "  (" + FormatSpan(TimeSpan.FromSeconds(seconds), settings.Language) + ")" : "";
                    lines.Add(new([new("  [>] ", "Cyan", true), new(step.Short, "White", true), new(elapsed, "Yellow")]));
                }
                else if (i < activeIndex && !done.Contains(step.Name)) lines.Add(new([new("  [!] ", "Yellow", true), new(step.Short, "Gray")]));
                else if (i < activeIndex || (activeIndex < 0 && done.Contains(step.Name))) lines.Add(new([new("  [x] ", "Green", true), new(step.Short, "Gray")]));
                else lines.Add(new([new("  [ ] ", "DarkGray"), new(step.Short, "DarkGray")]));
            }
        }

        if (!applicationUpdateOnly && !recentApp && (active is null || outcome == "Running"))
            AddResults(lines, state, restartActive ? "RestartRequired" : outcome, active is not null, recentCompletion, settings.Language);
        return lines;
    }

    private static string GetBar(double value, int width)
    {
        var blocks = (int)Math.Round(Math.Clamp(value, 0, 1) * width);
        return new string('=', blocks) + new string('-', width - blocks);
    }

    internal static string RestartCountdown(TimeSpan remaining, string language)
    {
        var seconds = Math.Max(0, Math.Ceiling(remaining.TotalSeconds));
        var duration = FormatSpan(TimeSpan.FromSeconds(seconds), language);
        return duration + " " + UiTranslations.Translate("kaldı (İzleme'den iptal edilebilir)", language);
    }

    internal static string FormatCountdown(TimeSpan remaining, string language) =>
        FormatSpan(remaining.TotalSeconds is > 0 and < 1 ? TimeSpan.FromSeconds(1) : remaining, language);

    internal static string FormatSpan(TimeSpan span, string language)
    {
        if (span.TotalSeconds < 0) span = TimeSpan.Zero;
        if (language == "ru-RU")
        {
            if (span.TotalHours >= 1) return $"{(int)Math.Floor(span.TotalHours)} ч {span.Minutes} мин";
            if (span.TotalMinutes >= 1) return $"{(int)Math.Floor(span.TotalMinutes)} мин {span.Seconds} с";
            return $"{(int)span.TotalSeconds} с";
        }
        if (language is "en-GB" or "en-US")
        {
            if (span.TotalHours >= 1) return $"{(int)Math.Floor(span.TotalHours)} hr {span.Minutes} min";
            if (span.TotalMinutes >= 1) return $"{(int)Math.Floor(span.TotalMinutes)} min {span.Seconds} sec";
            return $"{(int)span.TotalSeconds} sec";
        }
        if (span.TotalHours >= 1) return $"{(int)Math.Floor(span.TotalHours)} sa {span.Minutes} dk";
        if (span.TotalMinutes >= 1) return $"{(int)Math.Floor(span.TotalMinutes)} dk {span.Seconds} sn";
        return $"{(int)span.TotalSeconds} sn";
    }

    internal sealed record Estimate(int Seconds, int Percent, bool WaitingForCurrent, int Processed);

    internal static Step[] ApplyOrder(Step[] steps, string[] order, bool completePlan = false)
    {
        var known = steps.ToDictionary(step => step.Name);
        var ordered = order.Where(known.ContainsKey).Distinct().Select(id => known[id]);
        return completePlan ? ordered.ToArray() : ordered.Concat(steps.Where(step => !order.Contains(step.Name))).ToArray();
    }

    private static int ActiveIndex(IReadOnlyList<Step> steps, string? name)
    {
        for (int i = 0; i < steps.Count; i++)
            if (steps[i].Name == name) return i;
        return -1;
    }

    // TickCount64 is shared by the desktop and worker processes. Old snapshots only have a wall time.
    private static double Elapsed(long? startTick, long nowTick, DateTime? started, DateTime now)
    {
        if (startTick is { } tick) return tick >= 0 && tick <= nowTick ? (nowTick - tick) / 1000d : -1;
        return started.HasValue ? (now - started.Value).TotalSeconds : -1;
    }

    internal static Estimate EstimateRemaining(Status active, IReadOnlyList<Step> steps, IReadOnlyCollection<string> done,
        IReadOnlyDictionary<string, double> durations, DateTime now, long? nowTick = null)
    {
        var tick = nowTick ?? Environment.TickCount64;
        var total = 0d;
        var completed = 0d;
        var remaining = 0d;
        var activeIndex = ActiveIndex(steps, active.StepName);
        var waiting = activeIndex < 0;
        int processed = 0;
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            var expected = GetExpectedSeconds(step, durations);
            total += expected;
            // The engine moves forward even if a stage throws. Do not schedule its
            // time again or treat a stale snapshot as proof the current stage finished.
            if (i < activeIndex || (activeIndex < 0 && done.Contains(step.Name)))
            {
                processed++;
                completed += expected;
                continue;
            }
            if (step.Name != active.StepName)
            {
                remaining += expected;
                continue;
            }

            var elapsed = Elapsed(active.StartedTick, tick, active.StepStarted, now);
            var budget = expected;
            var learned = !active.ValidatingPlan && durations is StepHistory history && history.CanEstimate(step.Name);
            var fraction = learned ? Math.Clamp(elapsed / expected, 0, 0.95) : 0;
            if (step.Name == "Uygulamalar")
            {
                // Time estimates may change with the queue. Only finished packages move the counter.
                if (active.Apps is { } apps)
                {
                    waiting = apps.Started is null || !apps.QueueKnown;
                    remaining += apps.QueuedSeconds;
                    elapsed = Elapsed(apps.StartedTick, tick, apps.Started?.LocalDateTime, now);
                    budget = apps.CurrentSeconds;
                    fraction = (double)apps.Processed / apps.Total;
                    if (apps.Sample is { } sample)
                    {
                        var age = (tick - sample.Tick) / 1000d;
                        waiting |= age is < 0 or >= 30 || sample.Percent == 100;
                        if (sample.RemainingSeconds is { } projection)
                        {
                            elapsed = age;
                            budget = projection;
                        }
                        else waiting |= !apps.HasHistory;
                    }
                    else waiting |= !apps.HasHistory;
                }
                else
                {
                    waiting = true;
                    fraction = 0;
                }
            }
            else if (step.Name is "WinUpdate" or "Suruculer")
            {
                fraction = 0;
                if (active.WindowsUpdate is { } phase)
                {
                    // Scaling the two phases independently keeps installation from resetting the bar.
                    var share = phase.Percent / 100d;
                    fraction = ((phase.Installing ? 1 : 0) + share) / 2;
                    if (!phase.Installing) remaining += expected / 2;
                    elapsed = Elapsed(phase.SampleTick ?? active.UpdatedTick, tick, active.Updated ?? phase.Started.LocalDateTime, now);
                    budget = (phase.ProjectedSeconds ?? expected / 2) * (1 - share);
                    waiting = elapsed >= 30 || (phase.ProjectedSeconds is null && !learned);
                }
                else waiting = true;
            }
            else waiting = !learned;
            completed += expected * fraction;
            if (elapsed >= 0 && elapsed < budget) remaining += budget - elapsed;
            else waiting = true;
        }
        var percent = total > 0 ? Math.Clamp((int)Math.Floor(100 * completed / total), 0, 99) : 0;
        return new((int)Math.Ceiling(Math.Clamp(remaining, 0, 86400)), percent, waiting || remaining <= 0, processed);
    }

    private static double GetExpectedSeconds(Step step, IReadOnlyDictionary<string, double> durations)
        => durations.TryGetValue(step.Name, out var historic) && historic is >= 3 and <= 86400
            ? historic
            : step.ExpectedSeconds;

    private static State ReadState()
    {
        var root = ReadJson("state.json");
        if (root is null) return new(DateTime.MinValue, DateTime.MinValue, [], [], new(StringComparer.Ordinal));
        var done = GetArray(root.Value, "Done").Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).Where(item => item.Length > 0).ToList();
        var summary = GetArray(root.Value, "Summary").Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).Where(item => item.Length > 0).ToList();
        var durations = StepHistory.Read(root.Value);
        var order = GetArray(root.Value, "Order").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Take(32).ToArray();
        return new(ReadDate(root.Value, "LastRun") ?? DateTime.MinValue, ReadDate(root.Value, "LastHeavy") ?? DateTime.MinValue,
            done, summary, durations, GetString(root.Value, "Outcome"), GetString(root.Value, "Cleanup"), order,
            GetTick(root.Value, "UpdatedTick"), ReadDate(root.Value, "ReportedAt"));
    }

    private static Status? ReadStatus(string name) => ReadJson(name) is { } root ? ParseStatus(root) : null;

    internal static Status ParseStatus(JsonElement root)
    {
        var apps = ReadProgress<AppBatchProgress>(root, "Apps");
        var windows = ReadProgress<WindowsUpdateProgress>(root, "WindowsUpdate");
        return new(
            GetString(root, "Phase"), GetString(root, "Step"), GetString(root, "StepName"), GetString(root, "Info"),
            GetDouble(root, "IdleMin", -1), GetInt(root, "NeedMin"), ReadDate(root, "StepStarted"), ReadDate(root, "Updated"),
            GetInt(root, "Pid"), GetBool(root, "Manual"), ReadDate(root, "Until"), GetString(root, "Phase"),
            apps is { IsValid: true } ? apps : null,
            windows is { Percent: >= 0 and <= 100, ProjectedSeconds: null or (>= 0 and <= 86400) }
                && windows.Started != default ? windows : null,
            GetBool(root, "AppsOnly"), GetTick(root, "StartedTick"), GetTick(root, "UpdatedTick"), GetTick(root, "OwnerStart"), GetBool(root, "ValidatingPlan"));
    }

    private static T? ReadProgress<T>(JsonElement root, string name) where T : class
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Object) return null;
        try { return value.Deserialize<T>(); }
        catch (JsonException) { return null; }
    }

    private static JsonElement? ReadJson(string name)
    {
        foreach (var path in IdleCarePaths.FindStateFiles(name))
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var document = JsonDocument.Parse(file);
                if (document.RootElement.ValueKind == JsonValueKind.Object) return document.RootElement.Clone();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (JsonException) { }
        }
        return null;
    }

    private static bool IsLiveMaintenance(Status? status) => status is { Phase: "Bakim" } && HasLiveOwner(status);

    private static bool IsLiveRestart(Status? status) =>
        status is { RestartPhase: "RestartWaiting" or "RestartCountdown" } && HasLiveOwner(status);

    private static bool HasLiveOwner(Status status)
    {
        if (status.Pid <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(status.Pid);
            // A PID can be assigned to another process after the original worker exits.
            if (!IsWorkerName(process.ProcessName) || process.HasExited) return false;
            if (status.OwnerStart is { } owner) return process.StartTime.ToUniversalTime().Ticks == owner;
            return status.Updated is not { } written || process.StartTime.ToUniversalTime() <= written.ToUniversalTime();
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    internal static bool IsWorkerName(string name) =>
        string.Equals(name, "IdleCare", StringComparison.OrdinalIgnoreCase) ||
        (System.Reflection.Assembly.GetEntryAssembly() == typeof(MonitorStatusReader).Assembly &&
         string.Equals(name, Path.GetFileNameWithoutExtension(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase));

    public static int? GetScheduledTaskState()
    {
        object? service = null;
        try
        {
            var serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType is null) return null;
            service = Activator.CreateInstance(serviceType);
            serviceType.InvokeMember("Connect", System.Reflection.BindingFlags.InvokeMethod, null, service, null);
            var folder = serviceType.InvokeMember("GetFolder", System.Reflection.BindingFlags.InvokeMethod, null, service, ["\\"]);
            if (folder is null) return null;
            var task = folder.GetType().InvokeMember("GetTask", System.Reflection.BindingFlags.InvokeMethod, null, folder, ["IdleCare"]);
            if (task is null) return null;
            return Convert.ToInt32(task.GetType().InvokeMember("State", System.Reflection.BindingFlags.GetProperty, null, task, null), CultureInfo.InvariantCulture);
        }
        catch { return null; }
        finally { if (service is not null && Marshal.IsComObject(service)) Marshal.ReleaseComObject(service); }
    }

    internal static bool CacheFresh(long? cachedAt, long now, TimeSpan lifetime) =>
        cachedAt is >= 0 && cachedAt.Value <= now && now - cachedAt.Value < lifetime.TotalMilliseconds;

    public static int? GetCachedScheduledTaskState()
    {
        lock (CacheLock)
        {
            var now = Environment.TickCount64;
            if (!CacheFresh(_scheduledTaskStateCachedAt, now, ScheduledTaskCacheDuration))
            {
                _scheduledTaskStateCache = GetScheduledTaskState();
                _scheduledTaskStateCachedAt = now;
            }
            return _scheduledTaskStateCache;
        }
    }

    public static void InvalidateScheduledTaskStateCache()
    {
        lock (CacheLock) _scheduledTaskStateCachedAt = null;
    }

    public static bool IsMaintenanceRunning() => IsLiveMaintenance(ReadStatus("durum-elle.json")) || IsLiveMaintenance(ReadStatus("durum.json"));
    public static bool IsManualMaintenanceRunning() => IsLiveMaintenance(ReadStatus("durum-elle.json"));

    public static string? GetManualMaintenanceProgress()
    {
        var status = ReadStatus("durum-elle.json");
        if (!IsLiveMaintenance(status)) return null;
        return string.IsNullOrWhiteSpace(status!.Info) ? status.Step : status.Info;
    }

    public static bool IsRestartPending() => IsRestartPending(out _);

    internal static bool IsRestartPending(out bool countingDown)
    {
        var restart = ReadStatus("restart.json");
        var pending = IsLiveRestart(restart);
        countingDown = pending && restart?.RestartPhase == "RestartCountdown";
        return pending;
    }

    // Before 4.5.6 only a finished run cleared Done and wrote a full summary.
    private static string? LegacyOutcome(State state)
    {
        if (state.Summary.Any(s => s.StartsWith("GeriYukleme|W|", StringComparison.Ordinal)
            && s.Contains("bakım güvenlik için durduruldu", StringComparison.Ordinal))) return "SafetyStopped";
        if (state.Done.Count > 0) return "Running";
        if (state.Summary.Any(s => MaintenanceResult.SummaryLevel(s) == 'E')) return "Failed";
        if (state.Summary.Any(s => MaintenanceResult.SummaryLevel(s) == 'W')) return "Warnings";
        return state.LastRun > DateTime.MinValue && state.Summary.Count > 0 ? "Unknown" : null;
    }

    private static string ResultTone(string? outcome) => outcome switch
    {
        "Completed" or "Tamamlandi" => "Green",
        "Failed" => "Red",
        _ => "Yellow"
    };

    private static MonitorLine ZeroEta(string language) =>
        MonitorLine.Pair("Kalan Süre   : ", FormatSpan(TimeSpan.Zero, language), "Green") with { Group = MonitorGroup.Banner };

    private static void AddResults(List<MonitorLine> lines, State state, string? outcome, bool active, bool recent, string language)
    {
        var items = state.Summary.Select(line => line.Split('|', 3))
            .Where(parts => parts.Length == 3 && !string.IsNullOrWhiteSpace(parts[2]))
            .Select(parts => (Key: parts[0], Level: parts[1], Text: parts[2]))
            .DistinctBy(item => (item.Level, item.Text)).ToList();

        if (!active && outcome is not null)
        {
            lines.Add(MonitorLine.Text(MaintenanceResult.Title(outcome), ResultTone(outcome), true) with { Group = MonitorGroup.Banner });
            var cleanup = state.Cleanup ?? items.FirstOrDefault(i => i.Key == "Temp" && i.Level == "S").Text;
            if (!string.IsNullOrWhiteSpace(cleanup))
                lines.Add(MonitorLine.Text(cleanup, "White") with { Group = MonitorGroup.Banner });
            if (recent && outcome == "Completed")
                lines.Add(ZeroEta(language));
        }

        foreach (var item in items)
        {
            var apps = item.Key == "Uygulamalar";
            var note = item.Level is "W" or "E";
            var description = ResultDescription(item.Text);
            var informational = item.Level == "W" && (item.Text == "Windows yeniden başlatma bekliyor."
                || (item.Key == "Olaylar" && item.Text.StartsWith("Son 24 saatte", StringComparison.Ordinal)));
            var (marker, tone) = item.Level switch
            {
                "E" => ("!   ", "Red"),
                "W" when informational => ("●   ", "Cyan"),
                "W" => ("!   ", "Yellow"),
                "S" => ("✓   ", "Green"),
                _ => ("•   ", "Gray")
            };
            var segments = new List<MonitorSegment> { new(marker, tone, true) };
            if (apps)
            {
                segments.Add(new("Uygulama güncellemeleri", "White", true));
                segments.Add(new("   ·   ", "Gray"));
            }
            segments.Add(new(description, "White"));
            lines.Add(new MonitorLine(segments) { Group = note || apps || active ? MonitorGroup.Notes : MonitorGroup.Details });
        }
    }

    internal static string ResultDescription(string message) =>
        message.StartsWith("WinGet: An error occurred trying to start process ", StringComparison.OrdinalIgnoreCase)
            && message.Contains(@"\Microsoft\WindowsApps\winget.exe", StringComparison.OrdinalIgnoreCase)
            ? WinGetLauncher.Denied :
        message == "DISM sağlık taraması başarısız veya depo onarım gerektiriyor; temizlik atlandı."
            ? "Bileşen deposunun sağlığı doğrulanamadı. DISM temizliği atlandı."
            : message;

    private static IEnumerable<string> ReadRecentEvents()
    {
        lock (CacheLock)
        {
            var now = Environment.TickCount64;
            if (CacheFresh(_recentEventsCachedAt, now, RecentEventsCacheDuration)) return _recentEventsCache;
            var path = Path.Combine(IdleCarePaths.LogDirectory, "idlecare.log");
            try { _recentEventsCache = ReadEventTail(path); }
            catch (IOException) { _recentEventsCache = []; }
            catch (UnauthorizedAccessException) { _recentEventsCache = []; }
            _recentEventsCachedAt = now;
            return _recentEventsCache;
        }
    }

    private static string[] ReadEventTail(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var end = stream.Length;
        for (long window = 8192; ; window *= 2)
        {
            var start = Math.Max(0, end - window);
            stream.Position = start;
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, true, 4096, leaveOpen: true);
            if (start > 0) reader.ReadLine(); // The first line may start before this block.
            var events = new Queue<string>(5);
            while (reader.ReadLine() is { } line)
            {
                if (!IsTimestampedEvent(line)) continue;
                if (events.Count == 5) events.Dequeue();
                events.Enqueue(line);
            }
            if (start == 0 || events.Count == 5) return events.ToArray();
        }
    }

    private static bool IsTimestampedEvent(string line)
    {
        var separator = line.IndexOf(' ');
        if (separator <= 0) return false;
        var stamp = line.AsSpan(0, separator);
        return TimeOnly.TryParseExact(stamp, "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
            DateTimeOffset.TryParseExact(stamp, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    }

    private static IEnumerable<JsonElement> GetArray(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : [];
    private static string? GetString(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static long? GetTick(JsonElement root, string name) => root.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var tick) ? tick : null;
    private static int GetInt(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : 0;
    private static double GetDouble(JsonElement root, string name, double fallback = 0) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : fallback;
    private static bool GetBool(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    private static DateTime? ReadDate(JsonElement root, string name)
    {
        if (!DateTimeOffset.TryParse(GetString(root, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date)
            || date == DateTimeOffset.MinValue) return null;
        return date.LocalDateTime;
    }
}
