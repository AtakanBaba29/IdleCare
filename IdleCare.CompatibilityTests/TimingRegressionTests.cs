using System.Diagnostics;
using System.Text.Json;
using IdleCare.Desktop;

internal static class TimingRegressionTests
{
    internal static void Run(Action<bool, string> check)
    {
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
}
