using IdleCare.Desktop;
using System.IO;

internal static class EtaTests
{
    internal static void Run(Action<bool, string> check)
    {
        var ttl = TimeSpan.FromSeconds(10);
        check(!MonitorStatusReader.CacheFresh(50000, 30000, ttl) && !MonitorStatusReader.CacheFresh(null, 0, ttl),
            "a cache timestamp from the future cannot freeze monitoring");
        check(MonitorStatusReader.CacheFresh(1000, 10999, ttl) && !MonitorStatusReader.CacheFresh(1000, 11000, ttl),
            "monitoring refresh uses elapsed milliseconds at the boundary");
        var samples = new List<int>();
        void CheckOutput(string first, string next, int[] expected, string label)
        {
            var text = first.PadLeft(2048) + next;
            samples.Clear();
            using var reader = new StringReader(text);
            var captured = SystemMaintenanceSteps.ReadProgressOutputAsync(reader, samples.Add).GetAwaiter().GetResult();
            check(captured == text && samples.SequenceEqual(expected), label);
        }
        CheckOutput("40% 100 %", " checking files", [40, 100], "a buffer boundary after 100 % must not generate a false 0 %");
        CheckOutput("20% 1.025 ", "% complete", [20], "a decimal fragment never becomes integer progress");
        CheckOutput("1% 10", "0 %   5% 5%", [1, 100, 5], "split completion and the next phase are each read once");
        var now = DateTimeOffset.Now;
        var active = new MonitorStatusReader.Status("Bakim", "", "AgirIsler", "", 0, 16,
            now.LocalDateTime, now.LocalDateTime, Environment.ProcessId, false, null, null);
        var noHistory = new Dictionary<string, double>();
        MonitorStatusReader.Step[] dism = [new("AgirIsler", "", 150)];
        var cold = MonitorStatusReader.EstimateRemaining(active, dism, [], noHistory, now.LocalDateTime);
        check(cold.WaitingForCurrent, "DISM with no observations has no reliable countdown");
        var history = new StepHistory();
        history.Learn("AgirIsler", 20);
        var timed = active with { StartedTick = 1000 };
        MonitorStatusReader.Estimate At(long tick, int hours = 0) =>
            MonitorStatusReader.EstimateRemaining(timed, dism, [], history, now.LocalDateTime.AddHours(hours), tick);
        check(At(1000).WaitingForCurrent, "one sample is insufficient");
        history.Learn("AgirIsler", 20);
        check(At(1000) is { Seconds: 20, WaitingForCurrent: false }, "reliable 20 second history");
        check(At(11000, 3).Seconds == 10 && At(11000, -3).Seconds == 10, "wall clock jumps do not affect ETA");
        check(At(21000).WaitingForCurrent && At(24000).WaitingForCurrent, "expiry never means completion");
        var resumed = active with { StartedTick = 501000 };
        check(MonitorStatusReader.EstimateRemaining(resumed, dism, [], history, now.LocalDateTime, 502000).Seconds == 19,
            "paused interval excluded from resumed work");

        var stale = active with { StepName = "WinUpdate", WindowsUpdate = new(false, 25, now, 240) };
        var disconnected = MonitorStatusReader.EstimateRemaining(stale, [new("WinUpdate", "", 90)], [],
            noHistory, now.LocalDateTime.AddSeconds(31));
        check(disconnected.WaitingForCurrent, "stale Windows progress cannot keep a running ETA");

        var finished = active with { StepName = "Uygulamalar", Apps = new(1, 1, 1, null, 0, 0) };
        var verifying = MonitorStatusReader.EstimateRemaining(finished, [new("Uygulamalar", "", 70), .. dism], [],
            noHistory, now.LocalDateTime);
        check(verifying.WaitingForCurrent, "finished package counters do not finish the worker");
        var package = finished with { Apps = new(2, 0, 0, now, 30, 40), AppsOnly = true };
        check(MonitorStatusReader.EstimateRemaining(package, [new("Uygulamalar", "", 70)], [], noHistory,
            now.LocalDateTime).WaitingForCurrent, "new package without history must not show hard-coded time");
        var windows = stale with { WindowsUpdate = new(false, 50, now, 60, 1000) };
        MonitorStatusReader.Estimate Wu(MonitorStatusReader.Status status, long tick) =>
            MonitorStatusReader.EstimateRemaining(status, [new("WinUpdate", "", 60)], [], noHistory, now.LocalDateTime.AddHours(-2), tick);
        check(Wu(windows, 11000) is { Seconds: 50, WaitingForCurrent: false }, "download plus install using original observation");
        check(Wu(windows with { UpdatedTick = 34000 }, 35000).WaitingForCurrent, "duplicate message does not refresh sample");
        check(Wu(windows with { WindowsUpdate = new(false, 100, now, 60, 35000) }, 35000).WaitingForCurrent,
            "a finished download cannot declare installation complete");
        check(Wu(windows with { WindowsUpdate = new(true, 10, now, 100, 36000) }, 37000) is { Seconds: 89, WaitingForCurrent: false },
            "fresh installation phase recovers with a longer ETA");
        var previous = new AppUpdateOutcome(now, "demo", "demo", "1", "2", "Updated", "", StoreAppUpdates.Source)
            { DurationSeconds = 40 };
        var batch = new AppBatchTracker([new("A", "A", "1", "2", "winget"), new("B", "B", "1", "2", StoreAppUpdates.Source)],
            0, [previous, previous]);
        MonitorStatusReader.Estimate App(long ms) => MonitorStatusReader.EstimateRemaining(package with { Apps = batch.Snapshot },
            [new("Uygulamalar", "", 70)], [], noHistory, now.LocalDateTime.AddHours(4), ms);
        batch.Begin("winget", 1000);
        check(batch.ReportPercent(10, 11000) && App(11000) is { Seconds: 130, WaitingForCurrent: false },
            "WinGet rate and remaining Store queue combined");
        check(!batch.ReportPercent(10, 39000) && App(42000).WaitingForCurrent, "repeated package percentage expires");
        check(batch.ReportPercent(25, 43000) && !App(43000).WaitingForCurrent, "fresh package sample restores ETA");
        batch.ReportPercent(100, 45000);
        check(App(45000).WaitingForCurrent && batch.Snapshot.Processed == 0, "100 percent transfer waits for verification");
        batch.Finish(previous with { Source = "winget" });
        check(batch.Snapshot is { Processed: 1, Total: 2 } && App(46000).WaitingForCurrent, "queue remains active after one package");
        batch.Begin(StoreAppUpdates.Source, 47000);
        check(App(52000) is { Seconds: 35, WaitingForCurrent: false }, "Store estimate uses successful Store observations only");
        check(App(88000).WaitingForCurrent, "overrun of last Store package is unresolved");
        batch.Finish(previous);
        check(batch.Snapshot.Updated == 2 && App(90000).WaitingForCurrent, "last package awaits engine result");
        var retry = new AppBatchTracker([new("A", "A", "1", "2", "winget")], 0,
            [previous with { Source = "winget" }, previous with { Source = "winget" }]);
        retry.Begin("winget", 1000);
        retry.ReportPercent(35, 11000);
        retry.BeginAttempt(retry: true);
        check(retry.Snapshot is { Sample: null, HasHistory: false, Processed: 0 },
            "transient retry cannot reuse timing from the failed attempt");
        var fromWinget = previous with { Source = "winget", DurationSeconds = 10 };
        var fromEpic = previous with { Source = EpicPreviewUpdates.Source, DurationSeconds = 160 };
        WingetUpgradeEntry[] mixedOffers = [new("A", "A", "1", "2", "winget"),
            new("B", "B", "1", "2", EpicPreviewUpdates.Source)];
        var partial = new AppBatchTracker(mixedOffers, 0, [fromWinget, fromWinget]);
        partial.Begin("winget", 1000);
        check(partial.Snapshot is { HasHistory: true, QueueKnown: false },
            "WinGet timings cannot make an unknown Epic queue look measured");
        var mixedSources = new AppBatchTracker(mixedOffers, 0, [fromWinget, fromEpic, fromWinget, fromEpic]);
        mixedSources.Begin("WinGet", 1000);
        check(mixedSources.Snapshot is { CurrentSeconds: 10, QueuedSeconds: 160, QueueKnown: true },
            "ETA separates Epic and WinGet observations even when package sources vary in case");
        mixedSources.Finish(fromWinget);
        mixedSources.Begin(EpicPreviewUpdates.Source, 2000);
        check(mixedSources.Snapshot is { CurrentSeconds: 160, QueuedSeconds: 0, Processed: 1, Total: 2 },
            "last queued package uses its own source history");
        var state = new MonitorStatusReader.State(now.LocalDateTime, DateTime.MinValue, [], [], history,
            "Completed", UpdatedTick: 1000);
        string View(MonitorStatusReader.State snapshot, MonitorStatusReader.Status? running = null,
            MonitorStatusReader.Status? appResult = null, long tick = 22000)
        {
            var lines = MonitorStatusReader.Compose(new MaintenanceSettings { Language = "tr-TR", HaftalikAgirIsler = true,
                EskiBilesenleriTemizle = true }, snapshot, running, null, appResult, null,
                4, now.LocalDateTime, tick);
            // Schedule lines include "0 sn önce" for a run that just ended.
            return string.Join(" ", lines.Where(line => line.Group is MonitorGroup.Status or MonitorGroup.Banner)
                .SelectMany(line => line.Segments).Select(s => s.Text));
        }
        foreach (var scenario in new[] { timed, timed with { Manual = true }, package })
        {
            var live = View(state, scenario);
            check(live.Contains("İşlem sürüyor · Kalan süre hesaplanamıyor") && !live.Contains("Tahmini bitiş")
                && !live.Contains("Bakım tamamlandı"), "live overrun hides stale completion, manual=" + scenario.Manual + ", apps=" + scenario.AppsOnly);
        }
        foreach (var manual in new[] { false, true })
        {
            var ready = timed with { Manual = manual };
            check(View(state, ready, tick: 1000).Contains("~20 sn") && View(state, ready, tick: 20999).Contains("~1 sn"),
                "positive ETA up to last millisecond, manual=" + manual);
        }
        var installing = package with { Manual = true, Apps = new(2, 0, 0, now, 20, 40) {
            HasHistory = true, QueueKnown = true, StartedTick = 1000 } };
        check(View(state, installing, tick: 11000).Contains("~50 sn"), "application-only counts current and queued packages with no other stages");
        check(View(state, installing, tick: 21000).Contains("Kalan süre hesaplanamıyor"),
            "expired installer cannot count down the next package");
        var early = View(state, tick: 2000);
        check(early.Contains("Bakım tamamlandı") && early.Contains("0 sn"), "real completion immediately replaces countdown");
        foreach (var outcome in new[] { "Cancelled", "Failed", "SafetyStopped", "RestartRequired", "Warnings" })
        {
            var screen = View(state with { Outcome = outcome });
            check(!screen.Contains("Bakım tamamlandı") && !screen.Contains("0 sn"), "no zero ETA for " + outcome);
        }
        var ended = package with { Phase = "Failed", UpdatedTick = 20000, Apps = null };
        var failed = View(state, appResult: ended);
        var tied = state with { UpdatedTick = ended.UpdatedTick, ReportedAt = now.LocalDateTime };
        check(View(tied, appResult: ended with { Updated = now.LocalDateTime.AddMilliseconds(-3) }).Contains("Bakım tamamlandı"),
            "results that tie on uptime show the later maintenance result");
        check(View(tied with { ReportedAt = now.LocalDateTime.AddMilliseconds(-3) },
            appResult: ended with { Updated = now.LocalDateTime }).Contains("Uygulama güncellemesi başarısız"),
            "results that tie on uptime show the later app result");
        check(failed.Contains("Uygulama güncellemesi başarısız") && !failed.Contains("Bakım tamamlandı"), "app error supersedes old success");
        check(View(state, appResult: ended with { Phase = "Cancelled" }).Contains("Uygulama güncellemesi iptal edildi"),
            "app cancellation preserved");
        check(View(state, appResult: ended with { Phase = "RestartRequired" }).Contains("Yeniden başlatma bekleniyor"),
            "app restart required has its own result");
        check(View(state, appResult: ended with { Phase = "Tamamlandi" }).Contains("Uygulama güncelleme adımı tamamlandı"),
            "app success renders independently");
        check(new MaintenanceResult { RebootRequired = true }.Outcome == "RestartRequired",
            "engine restart requirement is not completion");
        var broken = new MaintenanceResult();
        broken.AppUpdateResults.Add(previous with { Status = "Failed" });
        check(broken.Outcome == "Failed", "unsuccessful batch is not marked successful");
        var retried = new MaintenanceResult();
        retried.AppUpdateResults.Add(previous);
        var other = previous with { Id = "other", Status = "RestartRequired" };
        check(retried.OutcomeWithPrevious([other, previous with { Status = "Failed" }]) == "RestartRequired",
            "successful retry does not erase another package restart");
        check(retried.OutcomeWithPrevious([other with { Status = "Unverified" }]) == "Warnings",
            "successful retry does not verify an unrelated package");
        check(retried.OutcomeWithPrevious([previous with { Status = "Failed" }]) == "Completed",
            "successful retry supersedes failure for same package");
        using var old = System.Text.Json.JsonDocument.Parse("""{"StepDurations":{"AgirIsler":15}}""");
        var legacy = StepHistory.Read(old.RootElement);
        check(!legacy.CanEstimate("AgirIsler"), "older average is one observation");
        legacy.Learn("AgirIsler", 20);
        check(legacy.CanEstimate("AgirIsler"), "second observation enables approximate time");
        var staleSummary = state with { Outcome = null, Summary = ["Agir|W|DISM"] };
        check(!View(staleSummary).Contains("Bakım tamamlandı"), "legacy warnings do not imply engine success");
        check(!View(staleSummary with { Outcome = "Completed", UpdatedTick = null }).Contains("Bakım tamamlandı"),
            "old app wrote Completed even on DISM warnings");
        var previousBoot = state with { UpdatedTick = 8000000, LastRun = now.LocalDateTime.AddDays(-1) };
        check(View(previousBoot, appResult: ended).Contains("Uygulama güncellemesi başarısız"),
            "previous boot uptime cannot hide current app failure");
        check(!View(state with { LastRun = now.LocalDateTime.AddDays(-1) }).Contains("0 sn"),
            "matching uptime from another boot is not a recent result");
        check(!View(state with { UpdatedTick = 21000 }, appResult: ended).Contains("Uygulama güncellemesi başarısız"),
            "newer full maintenance result takes priority");
        foreach (var language in new[] { "en-US", "ru-RU" })
        {
            const string unknown = "İşlem sürüyor · Kalan süre hesaplanamıyor";
            check(UiTranslations.Translate(unknown, language) != unknown, "translated live ETA " + language);
        }
        var incomplete = new MaintenanceResult();
        incomplete.SummaryLines.Add("Agir|W|DISM");
        incomplete.CompleteStep("AgirIsler", 0);
        var pending = new MaintenanceResult { RestartPending = true };
        check(pending.Outcome == "RestartRequired" && !pending.RebootRequired, "restart indication grants no restart action");
        check(incomplete.Outcome == "Warnings", "DISM warning cannot announce success");
        check(!incomplete.MeasuredSteps.Contains("AgirIsler"), "failed DISM duration excluded from history");
        var trusted = new StepHistory();
        trusted.Learn("GeriYukleme", 20);
        trusted.Learn("GeriYukleme", 20);
        var temp = Directory.CreateTempSubdirectory("IdleCareEta");
        try
        {
            var file = Path.Combine(temp.FullName, "durum.json");
            var worker = new BackgroundMonitor.AutomaticProgress(temp.FullName, new MaintenanceSettings(), trusted, now, 1000);
            worker.Report(new("GeriYukleme", "Plan", "", []) { ValidatingPlan = true, ReportedTick = 1000 },
                now, file, 16, 16);
            using var current = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            check(current.RootElement.TryGetProperty("ValidatingPlan", out var flag) && flag.GetBoolean(),
                "resume validation is distinct from timed restore");
            var validating = MonitorStatusReader.ParseStatus(current.RootElement);
            check(MonitorStatusReader.EstimateRemaining(validating, [new("GeriYukleme", "Plan", 20)], [], trusted,
                now.LocalDateTime, 2000).WaitingForCurrent, "validation cannot use the restore point history");
            worker.Report(new("WinUpdate", "Windows", "", ["GeriYukleme"]) {
                WindowsUpdate = new(true, 10, now, 100, 12000), ReportedTick = 12000, StageOrder = ["GeriYukleme", "WinUpdate"]
            }, now.AddHours(-2), file, 16, 16);
            using var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            var status = saved.RootElement;
            var parsed = MonitorStatusReader.ParseStatus(status);
            check(Wu(parsed, 13000) is { Seconds: 89, WaitingForCurrent: false },
                "live Windows phase survives worker to monitor round trip");
            check(status.GetProperty("StartedTick").GetInt64() == 12000
                && status.GetProperty("WindowsUpdate").GetProperty("SampleTick").GetInt64() == 12000
                && trusted.Samples["GeriYukleme"] == 2, "worker writes monotonic phase without learning validation time");
            using var data = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(temp.FullName, "state.json")));
            check(StepHistory.Read(data.RootElement).CanEstimate("GeriYukleme") &&
                data.RootElement.GetProperty("Order")[1].GetString() == "WinUpdate", "order and timing persist in live state");
        }
        finally { temp.Delete(true); }
        CheckWpf(check, state, timed, package, now.LocalDateTime);
    }

    private static void CheckWpf(Action<bool, string> check, MonitorStatusReader.State state,
        MonitorStatusReader.Status active, MonitorStatusReader.Status package, DateTime now)
    {
        // Build the actual controls without showing the window or starting the maintenance worker.
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                var version = typeof(App).Assembly.GetName().Version!.ToString(3);
                foreach (var (language, title, about) in new[] { ("tr-TR", "Sürüm", "Hakkında"),
                    ("en-US", "Version", "About"), ("ru-RU", "Версия", "О программе") })
                {
                    window.RenderVersion(language);
                    check(window.VersionText.Text == $"{title} {version}" &&
                        window.AboutLink.Inlines.OfType<System.Windows.Documents.Run>().Single().Text == $"IdleCare {version} · {about}",
                        "header and About match the built application version " + language);
                }
                window.RenderVersion(new MaintenanceSettings().Language);
                GamingSettingsTests.CheckControls(window, check);
                PrivacyTests.CheckControls(window, check);
                SmartCleanupTests.CheckControls(window, check);
                BackupUiTests.CheckControls(window, check);
                window.BuildSettingsEditor();
                window.ApplySettingsToUi();
                var picker = window.TrayStylePicker;
                foreach (var style in new[] { "digits", "ring", "classic", "tile" })
                {
                    picker.SelectedValue = style;
                    check(picker.Items.Count == 4 && window.TryReadSettingsFromUi(out var draft) &&
                        draft.TrayIconStyle == style, "WPF tray style selection " + style);
                }
                picker.SelectedValue = "ring";
                window.ApplySettingsToUi();
                check(Equals(picker.SelectedValue, "tile"), "restoring defaults resets tray picker");
                var settings = new MaintenanceSettings();
                string T(string text) => UiTranslations.Translate(text, settings.Language);
                static string Text(System.Windows.Controls.Panel panel) => string.Join(" ",
                    panel.Children.OfType<System.Windows.Controls.TextBlock>().SelectMany(t => t.Inlines.OfType<System.Windows.Documents.Run>()).Select(r => r.Text));
                foreach (var run in new[] { active, active with { Manual = true }, package with { Manual = true } })
                {
                    window.RenderMonitoring(MonitorStatusReader.Compose(settings, state, run, null, null,
                        null, 4, now, 22000));
                    check(Text(window.LivePanel).Contains(T("İşlem sürüyor · Kalan süre hesaplanamıyor"))
                        && window.OutcomePanel.Children.Count == 0, "WPF running without stale banner " + run.Manual + "/" + run.AppsOnly);
                }
                window.RenderMonitoring(MonitorStatusReader.Compose(settings, state, null, null, null,
                    null, 4, now, 23000));
                check(Text(window.OutcomePanel).Contains(T("Bakım tamamlandı")) && Text(window.OutcomePanel).Contains(MonitorStatusReader.FormatSpan(TimeSpan.Zero, settings.Language))
                    && window.LivePanel.Children.Count == 0, "WPF final result replaces ETA immediately");
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new InvalidOperationException("WPF ETA smoke check", error);
    }
}
