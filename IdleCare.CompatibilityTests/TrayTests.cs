using IdleCare.Desktop;
using System.IO;
using System.Text.Json;
using System.Windows;

internal static class TrayTests
{
    internal static void Run(Action<bool, string> check)
    {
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
