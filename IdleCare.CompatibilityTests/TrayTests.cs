using IdleCare.Desktop;
using System.IO;
using System.Text.Json;
using System.Windows;

internal static class TrayTests
{
    internal static void Run(Action<bool, string> check)
    {
        CheckTimes(check);
        CheckStyle(check);
        CheckReplacement(check);
        var idle = new TrayState(true, false, false, null, false);
        var busy = idle with { Busy = true, Visible = true };
        var paused = idle with { PauseUntil = DateTimeOffset.UtcNow.AddHours(1) };
        var stopped = idle with { Monitoring = false };
        var restart = idle with { Restart = true };
        check(idle.Primary == TrayCommand.Show && busy.Primary == TrayCommand.Hide, "tray toggles one existing window");
        check(idle.CanStart && !busy.CanStart && !restart.CanStart, "no duplicate start or start during restart");
        check(idle.CanDefer && !busy.CanDefer && !stopped.CanDefer && !restart.CanDefer, "snooze requires available monitoring");
        check(paused.CanResume && !idle.CanResume, "end deferral only when paused");
        foreach (var (value, expected) in new (string?, string)[] { ("en-GB", "en-US"), ("unsupported", "tr-TR"), (null, "tr-TR") })
        {
            using var saved = JsonDocument.Parse(JsonSerializer.Serialize(new { Language = value }));
            check(SettingsStore.ReadMonitorPlan(saved.RootElement).Language == expected, "tray uses editor language fallback for " + (value ?? "null"));
        }
        check(busy.DeferExit && restart.DeferExit && !idle.DeferExit, "exit waits for work and restart decisions");
        check(TrayCommandLine.Parse(["--tray", "History"]) == TrayCommand.History &&
            TrayCommandLine.Parse(["--tray", "Exit"]) == TrayCommand.Show &&
            TrayCommandLine.Parse(["--tray", "65535"]) == TrayCommand.Show &&
            TrayCommandLine.Parse(["--tray", "Hide"]) == TrayCommand.Show, "cold launch only accepts named UI actions");
        foreach (var lang in new[] { "tr-TR", "en-US", "ru-RU" })
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { Language = lang }));
            check(SettingsStore.ReadMonitorPlan(doc.RootElement).Language == lang, "monitor reads tray language " + lang);
            foreach (var state in new[] { idle, paused, busy, stopped, restart })
            {
                var items = state.Menu().SelectMany(x => x.Children is null ? [x] : x.Children.Prepend(x)).ToArray();
                check(items.Where(i => i.Text.Length > 0).All(i =>
                    lang == "tr-TR" || UiTranslations.Translate(i.Text, lang) != i.Text), "complete tray menu " + lang);
                check(lang == "tr-TR" || UiTranslations.Translate(state.Status, lang) != state.Status,
                    "translated tray tooltip " + lang);
                check(items.Single(i => i.Command == TrayCommand.DeferFourHours).Enabled == state.CanDefer &&
                    items.Single(i => i.Command == TrayCommand.Resume).Enabled == state.CanResume &&
                    items.Single(i => i.Command == TrayCommand.Updates).Enabled == state.CanStart,
                    "tray disables unavailable commands " + lang);
                check(items.Count(i => i.Command == TrayCommand.Exit) == 1 &&
                    items.Any(i => i.Command == state.Primary) &&
                    items.Any(i => i.Command == TrayCommand.Start) == state.CanStart, "tray actions reflect state " + lang);
            }
        }
        check(TrayNative.NotifySize == 976, "Win64 NOTIFYICONDATAW native layout");
        check(TrayNative.UnpackPoint(unchecked((int)0xFFFEFFFF)) == (-1, -2), "signed coordinates on secondary display");
        CheckWorkerResults(check);
        CheckWindowWait(check);
    }

    private static void CheckReplacement(Action<bool, string> check)
    {
        var released = new List<nint>();
        int created = 0;
        nint shown = 123;
        bool Publish(nint icon) { shown = icon; return true; }
        var key = new TrayFrame("tile", "56", false, 16, false);
        using (var slot = new TrayIconSlot(shown, frame => frame.Size == 0 ? 0 : ++created, released.Add))
        {
            check(slot.Apply(key, Publish) && slot.Apply(key, Publish) && created == 1 && shown == 1,
                "repeated tray state does not redraw");
            check(!slot.Apply(key with { Size = 20 }, _ => false) && released.SequenceEqual([(nint)2]) && shown == 1,
                "a failed shell update keeps the previous icon and frees only the candidate");
            check(slot.Apply(key with { Light = true }, Publish) && shown == 3 && released.Contains(1),
                "theme changes replace the visible icon");
            check(!slot.Apply(key with { Size = 0 }, Publish) && shown == 123 && released.Contains(3),
                "a rendering failure restores the application icon");
            check(slot.Apply(key, Publish) && slot.Apply(null, Publish) && shown == 123 && released.Contains(4),
                "switching to classic releases the live icon");
        }
        check(released.Order().SequenceEqual(new nint[] { 1, 2, 3, 4, 123 }), "each native tray handle is released once");
        var sleeping = new TrayIndicator(TrayPhase.Scheduled, "1H", TimeSpan.FromMinutes(93));
        check(sleeping.NextRefresh() is { TotalMinutes: >= 33 and < 34 } &&
            new TrayIndicator(TrayPhase.Waiting, "clock").NextRefresh() == null, "no continuous idle tray polling");
        foreach (var lang in new[] { "tr-TR", "en-US", "ru-RU" })
        {
            var tip = sleeping.Tooltip(lang);
            check(tip.Contains("33") && tip.Length < 128 &&
                (lang == "tr-TR" || !tip.Contains("Sonraki")), "localized tray time " + lang);
        }
    }

    private static void CheckStyle(Action<bool, string> check)
    {
        var dir = Directory.CreateTempSubdirectory("IdleCare-Tray-");
        try
        {
            var store = new SettingsStore(dir.FullName);
            var settings = new MaintenanceSettings { BostaDakika = 33 };
            var fingerprint = AutomaticCycle.Signature(settings);
            foreach (var style in new[] { "ring", "digits", "classic", "tile" })
            {
                settings.TrayIconStyle = style;
                check(AutomaticCycle.Signature(settings) == fingerprint, "cosmetic preference preserves pending maintenance " + style);
                store.SaveAsync(settings).GetAwaiter().GetResult();
                var saved = store.LoadAsync().GetAwaiter().GetResult();
                check(saved.TrayIconStyle == style && saved.BostaDakika == 33 &&
                    store.LoadMonitorAsync().Result.TrayIconStyle == style, "monitor and editor read saved tray style " + style);
            }
            var older = store.LoadAsync().Result;
            var newer = store.LoadAsync().Result;
            newer.TrayIconStyle = "ring";
            store.SaveAsync(newer).GetAwaiter().GetResult();
            older.BostaDakika = 17;
            store.SaveAsync(older).GetAwaiter().GetResult();
            check(older.TrayIconStyle == "ring" && store.LoadMonitorAsync().Result is { TrayIconStyle: "ring", BostaDakika: 17 },
                "an unrelated save from an older editor preserves the latest tray style");
            older.TrayIconStyle = "digits";
            store.SaveAsync(older).GetAwaiter().GetResult();
            check(store.LoadMonitorAsync().Result.TrayIconStyle == "digits", "an explicit tray edit still replaces the saved style");
            foreach (var json in new[] { "{}", """{"TrayIconStyle":"other"}""", """{"TrayIconStyle":null}""" })
            {
                File.WriteAllText(Path.Combine(dir.FullName, "settings.json"), json);
                check(store.LoadAsync().Result.TrayIconStyle == "tile" && store.LoadMonitorAsync().Result.TrayIconStyle == "tile",
                    "legacy and unknown tray styles default to tile");
            }
            foreach (var value in new[] { "7", "false", "[1]", "{\"name\":\"other\"}" })
            {
                var file = Path.Combine(dir.FullName, "settings.json");
                File.WriteAllText(file, "{\"BostaDakika\":33,\"TrayIconStyle\":" + value + ",\"BakimAraligiSaat\":28}");
                var plan = store.LoadMonitorAsync().Result;
                var loaded = store.LoadAsync().Result;
                var expected = new MaintenanceSettings { BostaDakika = 33, BakimAraligiSaat = 28 };
                check(File.Exists(file) && store.LastLoadWarning == null && plan is { TrayIconStyle: "tile", BostaDakika: 33 }
                    && loaded is { TrayIconStyle: "tile", BostaDakika: 33, BakimAraligiSaat: 28 }
                    && AutomaticCycle.Signature(loaded) == AutomaticCycle.Signature(expected),
                    "an invalid icon field never resets the rest of the settings " + value);
            }
        }
        finally { dir.Delete(true); }
        foreach (var style in new[] { "tile", "ring", "digits" })
        foreach (int size in new[] { 16, 20, 24 })
        foreach (bool light in new[] { false, true })
        {
            var outputs = new HashSet<string>();
            foreach (var glyph in new[] { "1H", "24H", "30D", "56", "8", "?", "X", "<1", "clock", "!" })
            {
                var pixels = TrayIconRenderer.Render(style, glyph, glyph == "8", size, light);
                outputs.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels)));
                var handle = TrayNative.CreateTrayIcon(pixels, size);
                if (handle == 0 || !TrayNative.DestroyIcon(handle)) throw new InvalidOperationException("icon ownership");
            }
            check(outputs.Count == 10, $"distinct native tray glyphs {style} {size} light={light}");
        }
        foreach (string lang in new[] { "en-US", "ru-RU" })
            check(new[] { "Tepsi simgesi", "Mavi karo", "Zaman halkası", "Yalın rakam", "Klasik" }
                .All(t => UiTranslations.Translate(t, lang) != t), "tray style localization " + lang);
    }

    private static void CheckTimes(Action<bool, string> check)
    {
        var now = DateTimeOffset.Now;
        var settings = new MaintenanceSettings { LastMaintenanceAt = now.AddHours(-23) };
        TrayIndicator View(bool monitoring = true, MonitorStatusReader.Estimate? active = null,
            DateTimeOffset? pause = null, bool restarting = false) =>
            TrayIndicator.Resolve(settings, monitoring, now, pause, active, restarting);
        check(View().Glyph == "1H" && View(pause: now.AddHours(4)).Glyph == "4H", "tray uses later of schedule and pause");
        check(View(false).Glyph == "X" && View(restarting: true).Glyph == "!", "monitor stopped and restart are distinct");
        check(View(false, new(480, 60, false, 3)) is { Running: true, Glyph: "8" }, "live manual job overrides disabled monitor");
        check(View(active: new(1, 99, false, 3)).NextRefresh() is { TotalSeconds: >= 1 and < 2 },
            "tray rechecks an expiring estimate before its five-second polling interval");
        foreach (var seconds in new[] { 60, 3600 })
            check(View(active: new(seconds, 50, false, 3)).NextRefresh() is { TotalSeconds: >= 1 and < 2 },
                "a live tray unit rolls over on the next whole second at " + seconds);
        check(View(active: new(91, 50, false, 3)).NextRefresh() == TimeSpan.FromSeconds(5),
            "an active estimate away from a unit boundary keeps the normal polling interval");
        foreach (var language in new[] { "tr-TR", "en-US", "ru-RU" })
        {
            var brief = new TrayIndicator(TrayPhase.Scheduled, "<1", TimeSpan.FromMilliseconds(450));
            check(brief.Tooltip(language).Contains(MonitorStatusReader.FormatSpan(TimeSpan.FromSeconds(1), language)),
                "positive sub-second time in the tray tooltip never reads zero " + language);
        }
        check(View(active: new(20, 95, false, 2)).Glyph == "<1" && View(active: new(0, 99, false, 2)).Glyph == "?"
            && View(active: new(60, 41, true, 2)).Glyph == "?", "unreliable or elapsed ETA never shows zero");
        foreach (var (seconds, expected) in new[] { (3360, "56"), (60, "1"), (59, "<1"), (0, "clock"), (-1, "clock") })
        {
            settings.LastMaintenanceAt = now.AddHours(-24).AddSeconds(seconds);
            check(View().Glyph == expected, "tray schedule at " + seconds);
        }
        settings.LastMaintenanceAt = now;
        settings.BakimAraligiSaat = 720;
        check(View().Glyph == "30D", "long tray interval fits three characters");
        settings.LastMaintenanceAt = now.AddMinutes(2);
        check(View().Glyph == "?" && View().NextRefresh() is { TotalSeconds: >= 120 and < 121 } &&
            TrayIndicator.Resolve(settings, true, now.AddMinutes(2), null, null, false).Glyph == "30D",
            "clock rollback schedules a fresh tray lookup as soon as the last run becomes valid");
        settings.LastMaintenanceAt = null;
        check(View().Glyph == "clock", "unscheduled first maintenance waits for idle conditions");
        settings.InvalidMaintenanceTimestamp = true;
        check(View().Glyph == "?", "invalid schedule never implies maintenance is due");
        var history = new StepHistory();
        history.Learn("AgirIsler", 480);
        history.Learn("AgirIsler", 480);
        var state = new MonitorStatusReader.State(DateTime.MinValue, DateTime.MinValue, [], [], history, "Running",
            Order: ["AgirIsler"]);
        var status = new MonitorStatusReader.Status("Bakim", "", "AgirIsler", "", 0, 16, now.LocalDateTime,
            now.LocalDateTime, 1, false, null, null, StartedTick: 1000);
        foreach (var run in new[] { status, status with { Manual = true }, status with { Manual = true, AppsOnly = true,
            StepName = "Uygulamalar", Apps = new(2, 0, 0, now, 120, 360) { HasHistory = true, QueueKnown = true } } })
        {
            var cfg = new MaintenanceSettings();
            var result = MonitorStatusReader.TrayEstimate(cfg, state, run, now.LocalDateTime, 1000);
            var lines = MonitorStatusReader.Compose(cfg, state, run, null, null, null, 4, now.LocalDateTime, 1000);
            check(!result.WaitingForCurrent && result.Seconds == 480 && lines.SelectMany(l => l.Segments)
                .Any(s => s.Text == "~" + MonitorStatusReader.FormatSpan(TimeSpan.FromSeconds(result.Seconds),cfg.Language)),
                "tray and Monitor share remaining time, manual=" + run.Manual + " apps=" + run.AppsOnly);
        }
    }

    // Advance the five-minute deadline without an actual download or wall clock delay.
    private sealed class DeadlineClock : TimeProvider, ITimer
    {
        private Action? _tick;
        private bool _armed;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _tick = () => callback(state);
            Change(dueTime, period);
            return this;
        }
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _armed = dueTime != Timeout.InfiniteTimeSpan;
            return true;
        }
        public void Expire() { if (_armed) _tick!(); }
        public void Dispose() => _armed = false;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    private static void CheckWindowWait(Action<bool, string> check)
    {
        var clock = new DeadlineClock();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5), clock);
        var waiting = MainWindow.FinishUpdateTransfer(deadline);
        clock.Expire();
        check(!waiting.IsCancellationRequested, "a verified download does not expire while the editor is hidden");
        deadline.Cancel();
        check(waiting.IsCancellationRequested, "closing the editor still cancels a pending installer");
        var timeout = new DeadlineClock();
        using var expired = new CancellationTokenSource(TimeSpan.FromMinutes(5), timeout);
        timeout.Expire();
        try { MainWindow.FinishUpdateTransfer(expired); check(false, "expired transfer rejected"); }
        catch (OperationCanceledException) { check(true, "expired transfer rejected"); }
        check(!MainWindow.IsEditorInView(true, WindowState.Minimized) && !MainWindow.IsEditorInView(false, WindowState.Normal),
            "a minimized or hidden editor defers dialogs and can notify immediately");
        check(MainWindow.IsEditorInView(true, WindowState.Normal) && MainWindow.IsEditorInView(true, WindowState.Maximized),
            "a restored editor can present pending dialogs");
    }

    private static void CheckWorkerResults(Action<bool, string> check)
    {
        var folder = Directory.CreateTempSubdirectory("IdleCareWorkerResult-");
        var result = Path.Combine(folder.FullName, "manual-maintenance-result.json");
        var run = Guid.NewGuid();
        var account = WindowsContext.CurrentUserSid();
        const string worker = "--manual-maintenance-worker";
        check(ManualMaintenanceWorker.TryReadRequest([worker, account, run.ToString("N")], out var parsed)
            && parsed == run, "worker receives the editor's exact run identifier");
        check(ManualMaintenanceWorker.TryReadRequest([worker, account], out var legacy) && legacy == Guid.Empty,
            "legacy worker invocation still accepts the same account");
        check(!ManualMaintenanceWorker.TryReadRequest([worker, "invalid", run.ToString("N")], out _) &&
            !ManualMaintenanceWorker.TryReadRequest([worker, account, "invalid"], out _) &&
            !ManualMaintenanceWorker.TryReadRequest([worker, account, Guid.Empty.ToString("N")], out _),
            "a run identifier cannot bypass account checks or silently become legacy");
        void Write(Guid id) => ManualMaintenanceWorker.SaveCompletion(folder.FullName, id,
            new(true, false, "OK", ["test"], 0, "Completed"));
        try
        {
            Write(run);
            using (File.Open(result, FileMode.Open, FileAccess.Read, FileShare.Read))
                check(ManualMaintenanceWorker.TakeCompletion(folder.FullName, run) is { Message: "OK" },
                    "a readable maintenance result survives a temporary deletion lock");
            Write(Guid.NewGuid());
            check(ManualMaintenanceWorker.TakeCompletion(folder.FullName, run) is null && File.Exists(result),
                "a different worker's result is neither shown nor consumed");
            File.WriteAllText(result, """{"Succeeded":true,"Details":[],"Message":"old"}""");
            check(ManualMaintenanceWorker.TakeCompletion(folder.FullName, run) is null,
                "a legacy result cannot confirm a new run");
            Write(run);
            check(ManualMaintenanceWorker.TakeCompletion(folder.FullName, run) is { Outcome: "Completed" }
                && !File.Exists(result), "only the matching worker result is consumed");
        }
        finally { File.Delete(result); File.Delete(result + ".tmp"); folder.Delete(); }
    }
}
