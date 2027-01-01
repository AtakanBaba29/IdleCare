using System.Diagnostics;
using System.Text.Json;
using IdleCare.Desktop;

internal static class TimingRegressionTests
{
    internal static void Run(Action<bool, string> check)
    {
        CheckNextRun(check);
        CheckInactiveProgress(check);
        using var process = Process.GetCurrentProcess();
        var owner = process.StartTime.ToUniversalTime().Ticks;
        var now = DateTimeOffset.Now;
        foreach (var appsOnly in new[] { false, true })
        {
            JsonElement Manual(object workerStart) => JsonSerializer.SerializeToElement(new
            {
                Phase = "Bakim", Manual = true, AppsOnly = appsOnly, Pid = Environment.ProcessId,
                OwnerStart = workerStart, StepName = "Uygulamalar", StepStarted = now, StartedTick = Environment.TickCount64
            });
            check(BackgroundMonitor.ParseManualStep(Manual(owner), appsOnly, now) is not null,
                "manual ETA keeps the current worker's clock, appsOnly=" + appsOnly);
            check(BackgroundMonitor.ParseManualStep(Manual(owner - 1), appsOnly, now) is null &&
                BackgroundMonitor.ParseManualStep(Manual("invalid"), appsOnly, now) is null,
                "reused process IDs cannot import another worker's elapsed time, appsOnly=" + appsOnly);
        }

        var history = new StepHistory();
        history.Learn("Olaylar", 20);
        history.Learn("Olaylar", 20);
        var state = new MonitorStatusReader.State(DateTime.MinValue, DateTime.MinValue, ["Disk"], [], history,
            "Running", Order: ["Disk", "Olaylar", "DefenderGuncelle", "DefenderTarama"]);
        var changed = new MaintenanceSettings { Language = "tr-TR", OlayTaramasi = false, GeriYuklemeNoktasi = false,
            HaftalikAgirIsler = true, EskiBilesenleriTemizle = true };
        foreach (var manual in new[] { false, true })
        {
            var active = new MonitorStatusReader.Status("Bakim", "", "Olaylar", "", 0, 16, now.LocalDateTime,
                now.LocalDateTime, Environment.ProcessId, manual, null, null, StartedTick: 1000);
            var view = MonitorStatusReader.Compose(changed, state, active, null, null, null, 4, now.LocalDateTime, 1000);
            var text = string.Concat(view.SelectMany(line => line.Segments).Select(segment => segment.Text));
            check(text.Contains("1/4 adım") && text.Contains("[>] Olay günlüğü taraması") && !text.Contains("DISM"),
                "active plan survives edits that hide its current step and enable an extra step, manual=" + manual);
            check(text.Contains("~1 dk 57 sn"),
                "ETA includes only the current stage and the actual remaining queue, manual=" + manual);
        }
        changed.GeriYuklemeNoktasi = true;
        var validation = new MonitorStatusReader.Status("Bakim", "", "GeriYukleme", "", 0, 16, now.LocalDateTime,
            now.LocalDateTime, Environment.ProcessId, false, null, null, StartedTick: 1000, ValidatingPlan: true);
        var validating = MonitorStatusReader.Compose(changed, state with { Order = ["Disk", "GeriYukleme"] },
            validation, null, null, null, 4, now.LocalDateTime, 1000);
        var pending = string.Concat(validating.SelectMany(line => line.Segments).Select(segment => segment.Text));
        check(pending.Contains("[ ] Defender hızlı tarama") && pending.Contains("Kalan süre hesaplanamıyor"),
            "a partial validation order cannot hide the remaining queue or imply a reliable ETA");
        var unique = MonitorStatusReader.ApplyOrder(MonitorStatusReader.Steps,
            ["Disk", "Olaylar", "invalid", "Disk"], completePlan: true);
        check(unique.Select(step => step.Name).SequenceEqual(["Disk", "Olaylar"]),
            "unknown and duplicate entries do not inflate the live plan");
    }

    private static void CheckInactiveProgress(Action<bool, string> check)
    {
        var now = DateTime.Now;
        var settings = new MaintenanceSettings { Language = "tr-TR" };
        var state = new MonitorStatusReader.State(DateTime.MinValue, DateTime.MinValue, [], [], new(), "Cancelled");
        var stale = new MonitorStatusReader.Status("Bakim", "Uygulamalar", "Uygulamalar", "Stale transfer", 0, 0,
            now, now, 0, false, null, null);
        string Text(MonitorStatusReader.Status last) => string.Join(" ", MonitorStatusReader.Compose(settings, state,
            null, last, null, null, 4, now, 1234).SelectMany(line => line.Segments).Select(s => s.Text));
        check(!Text(stale).Contains("Stale transfer") && Text(stale).Contains("Bakım iptal edildi"),
            "cancelled scan cannot show progress from a terminated worker");
        var paused = stale with { Phase = "Idle", Info = AutomaticCycle.PausedMessage };
        check(!Text(paused).Contains(AutomaticCycle.PausedMessage),
            "an old idle message cannot promise to continue a cancelled plan");
        check(Text(paused with { Info = "İşlemci kullanımı ölçülüyor." }).Contains("İşlemci kullanımı ölçülüyor."),
            "ordinary waiting reasons are still displayed");
        var saved = new CycleCheckpoint(now, AutomaticCycle.Signature(settings), ["GeriYukleme", "Disk"], null);
        string Banner(int? task, DateTimeOffset? pause = null, CycleCheckpoint? pending = null) =>
            string.Join(" ", MonitorStatusReader.Compose(settings, state with { Outcome = "Paused" }, null,
                paused, null, null, task, now, 1234, pause, pending: pending)
                .SelectMany(line => line.Segments).Select(s => s.Text));
        var resuming = Banner(4, pending: saved);
        check(resuming.Contains("2/") && resuming.Split(AutomaticCycle.PausedMessage).Length == 2,
            "a valid checkpoint displays one resume message with the actual step count");
        check(Banner(4).Contains("Önceki bakım planı kapatıldı.") && !Banner(4).Contains(AutomaticCycle.PausedMessage),
            "expired checkpoints never advertise automatic continuation");
        foreach (var status in new[] { Banner(null, pending: saved), Banner(3, pending: saved), Banner(4, now.AddHours(1), saved) })
            check(status.Contains("Bakım duraklatıldı") && !status.Contains(AutomaticCycle.PausedMessage),
                "a stopped or deferred monitor keeps the checkpoint without promising immediate continuation");
    }

    private static void CheckNextRun(Action<bool, string> check)
    {
        var now = new DateTime(2027, 2, 3, 9, 0, 0, DateTimeKind.Local);
        var settings = new MaintenanceSettings { Language = "tr-TR", BakimAraligiSaat = 24 };
        var state = new MonitorStatusReader.State(now.AddDays(-1), DateTime.MinValue, [], [], new());
        string Schedule(DateTime last, int? task = 4, DateTimeOffset? pause = null)
        {
            var lines = MonitorStatusReader.Compose(settings, state with { LastRun = last },
                null, null, null, null, task, now, 1000, pause);
            return string.Concat(lines.Where(l => l.Segments.Count > 0 && l.Segments[0].Text.StartsWith("Sonraki", StringComparison.Ordinal))
                .SelectMany(l => l.Segments).Select(s => s.Text));
        }
        var due = state.LastRun;
        foreach (int? task in new int?[] { null, 1, 3 })
            check(!Schedule(due, task).Contains("boşta kalınca başlar"),
                "disabled, absent or stopped monitor never promises an automatic run " + task);
        check(Schedule(due, pause: now.AddHours(4)).Contains("13:00") &&
            Schedule(due.AddHours(1), pause: now.AddHours(4)).Contains("13:00"),
            "a longer snooze overrides both due and waiting schedules");
        check(Schedule(due.AddHours(2), pause: now.AddMinutes(30)).Contains("11:00")
            && Schedule(due, pause: now).Contains("boşta kalınca başlar"),
            "a shorter snooze cannot advance maintenance and an expired one does not block it");
        check(Schedule(DateTime.MinValue, pause: now.AddHours(1)).Contains("10:00"),
            "the first maintenance also shows its active deferral");
        check(Schedule(due.AddMilliseconds(300)).Contains("1 sn sonra"),
            "a future maintenance time is never displayed as zero seconds away");
        var unreadable = MonitorStatusReader.Compose(settings, state, null, null, null, null, 4, now, 1000,
            pauseUnreadable: true).SelectMany(l => l.Segments).Select(s => s.Text).ToArray();
        check(unreadable.Contains("Erteleme bilgisi okunamadı.") && !unreadable.Any(s => s.Contains("boşta kalınca başlar")),
            "an unreadable snooze does not advertise a due maintenance run");
    }
}
