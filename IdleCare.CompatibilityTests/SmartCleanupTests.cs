using IdleCare.Desktop;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

internal static class SmartCleanupTests
{
    internal static void Run(Action<bool, string> check)
    {
        check(JsonSerializer.SerializeToElement(new MaintenanceSettings()).TryGetProperty("AkilliOnbellek", out var setting)
            && setting.GetBoolean(), "adaptive cache setting is on by default");
        CachePolicyChecks(check);
        VersionChecks(check);
        SettingsChecks(check);
        StageChecks(check);
        RetryChecks(check);
        var result = new MaintenanceResult { ReclaimedBytes = 100, DeletedFiles = 1 };
        check(result.Summary.Contains("Silinen boyut") && !result.Summary.Contains("alan açıldı"),
            "logical file size is not measured free space");
        var before = new Dictionary<string, long> { ["c"] = 100, ["d"] = 200 };
        var after = new Dictionary<string, long> { ["c"] = 200, ["d"] = 50 };
        check(DiskSpaceSnapshot.Delta(before, after) == -50 && DiskSpaceSnapshot.Delta(after, before) == 50,
            "net disk difference includes writes and other drives");
        check(DiskSpaceSnapshot.Delta(null, after) is null && DiskSpaceSnapshot.Delta(before, new() { ["c"] = 200 }) is null &&
            DiskSpaceSnapshot.Delta(before, new() { ["c"] = 200, ["e"] = 50 }) is null, "missing or replaced drives do not fake a gain");
        check(DiskSpaceSnapshot.Delta(before, before) == 0 && DiskSpaceSnapshot.Format(0) != "—", "zero is a measured value");
        check(DiskSpaceSnapshot.Capture() is { Count: > 0 }, "Windows local fixed disk reading available");
        result.NetBytes = -50;
        check(result.SummaryForLanguage("en-US").StartsWith("Files deleted")
            && result.SummaryForLanguage("ru-RU").StartsWith("Удалено файлов"), "file count label uses active language");
        foreach (var language in new[] { "tr-TR", "en-US", "ru-RU" })
            check(result.SummaryForLanguage(language).Contains("−50") && result.SummaryForLanguage(language).Contains("100"),
                "signed net and deleted size shown in " + language);
        var now = DateTimeOffset.Now;
        var old = JsonSerializer.Deserialize<MaintenanceHistoryEntry>("""{"Summary":"old","Details":[],"Status":"Tamamlandı"}""")! with { At = now };
        var recent = old with { NetBytes = -50, ReclaimedBytes = 100 };
        var report = MaintenanceReport.Create([old, recent, old with { NetBytes = 12 }, old with { At = now.AddDays(-31), NetBytes = 12 }], now);
        check(old.NetDisplay == "—" && report is { NetBytes: -38, NetSessions: 2, Bytes: 100 },
            "old and expired history does not inflate measured sessions");
        check(MaintenanceReport.Create([old], now).NetBytes is null && DiskSpaceSnapshot.Format(long.MinValue).StartsWith("−"),
            "unmeasured history stays unknown and invalid extreme values cannot crash display");
    }

    internal static void CheckControls(MainWindow window, Action<bool, string> check)
    {
        static IEnumerable<DependencyObject> Controls(DependencyObject parent)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            {
                yield return child;
                foreach (var next in Controls(child)) yield return next;
            }
        }
        window.BuildSettingsEditor();
        var memory = Controls(window.CleaningSettingsPanel).OfType<CheckBox>().Where(c =>
            MemoryCleanup.Options.Append("RamTemizle").Select(MainWindow.SettingLabel).Contains(c.Content?.ToString())).ToList();
        var main = memory.Single(x => x.Content?.ToString() == MainWindow.SettingLabel("RamTemizle"));
        check(memory.Count == 9 && memory.Except([main]).All(c => !c.IsEnabled), "eight WPF RAM options disabled until explicitly enabled");
        main.IsChecked = true;
        check(memory.All(c => c.IsEnabled), "RAM master switch enables all choices");
        memory.Single(c => c.Content?.ToString() == MainWindow.SettingLabel("RamBekleme")).IsChecked = true;
        check(!memory.Single(c => c.Content?.ToString() == MainWindow.SettingLabel("RamDusuk")).IsEnabled,
            "all priorities disables redundant low priority choice");
        main.IsChecked = false;
        window.BuildDiagnosticsPanel();
        var actions = Controls(window.DiagnosticsPanel).OfType<Button>().Select(c => c.Content?.ToString()).ToList();
        check(actions.Contains("Sürücü Sağlığını Tara") && !actions.Contains("Yönetici izniyle ölç") &&
            actions.Contains("Windows Pil Raporunu Aç"), "one WPF disk scan and Windows battery report actions");
        check(actions.Contains("Sistem Koruması’nı Aç"), "diagnostics provides a way to inspect restore settings");
        check(actions.Count(label => label == "Sistemi Geri Yükle") == 1,
            "diagnostics provides one System Restore wizard button");
        // Exercise both WPF click handlers without starting a Windows recovery process.
        var busy = true;
        var launchProtected = false;
        var gateName = @"Local\IdleCare.Test." + Guid.NewGuid().ToString("N");
        bool restartPending = false, wizardOpen = false;
        var gate = new MaintenanceGate(gateName, () => restartPending, () => wizardOpen);
        var requests = new List<System.Diagnostics.ProcessStartInfo>();
        int? error = null;
        var recovery = window.CreateRecoverySection(() => busy, info =>
        {
            requests.Add(info);
            if (error is int code) throw new System.ComponentModel.Win32Exception(code);
            if (info.FileName.EndsWith("rstrui.exe", StringComparison.OrdinalIgnoreCase))
            {
                launchProtected = Task.Run(() =>
                {
                    using var mutex = new Mutex(false, gateName);
                    if (!mutex.WaitOne(0)) return true;
                    mutex.ReleaseMutex();
                    return false;
                }).GetAwaiter().GetResult();
            }
            return new System.Diagnostics.Process();
        }, gate);
        var buttons = Controls(recovery).OfType<Button>().ToDictionary(b => b.Content.ToString()!);
        var message = Controls(recovery).OfType<TextBlock>().Last();
        void ClickRecovery(string label) => buttons[label].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string Local(string text) => UiTranslations.Translate(text, new MaintenanceSettings().Language);
        ClickRecovery("Sistemi Geri Yükle");
        check(requests.Count == 0 && message.Text == Local("Bakım veya yeniden başlatma tamamlandığında tekrar deneyin."),
            "restore button waits during maintenance or restart");
        busy = false;
        ClickRecovery("Sistemi Geri Yükle");
        check(requests.Count == 1 && requests[0].FileName == Path.Combine(Environment.SystemDirectory, "rstrui.exe") &&
            requests[0].UseShellExecute && requests[0].Arguments == "" && requests[0].ArgumentList.Count == 0 &&
            message.Text == Local("Geri yükleme noktasını Windows sihirbazında seçin. Onaylamadan önce çalışmalarınızı kaydedin."),
            "restore button opens only the Windows wizard without selecting or applying a point");
        check(launchProtected, "maintenance cannot race the restore wizard launch");
        wizardOpen = true;
        ClickRecovery("Sistemi Geri Yükle");
        check(requests.Count == 1 && message.Text == Local(MaintenanceGate.RestoreBusy),
            "another click cannot start a duplicate while the wizard is open");
        var maintenanceStarted = false;
        try { gate.Run(() => maintenanceStarted = true); }
        catch (MaintenanceBlockedException ex) when (ex.Message == MaintenanceGate.RestoreBusy) { }
        check(!maintenanceStarted, "maintenance cannot start while the wizard is open");
        check(gate.Run(() => true, allowDuringRestore: true), "stopping monitoring remains possible during recovery");
        var denied = new MaintenanceGate(gateName, () => false, () => throw new System.ComponentModel.Win32Exception(5));
        check(denied.RestoreBlockReason() == MaintenanceGate.RestoreUnknown, "unavailable wizard status prevents an unsafe start");
        ClickRecovery("Sistem Koruması’nı Aç");
        check(requests.Count == 2 && requests[1].FileName == Path.Combine(Environment.SystemDirectory, "SystemPropertiesProtection.exe"),
            "recovery tools keep System Protection separate");
        wizardOpen = false;
        restartPending = true;
        ClickRecovery("Sistemi Geri Yükle");
        check(requests.Count == 2 && message.Text == Local("Yeniden başlatma bekleniyor."),
            "recovery lock rechecks restart after the UI check");
        restartPending = false;
        check(gate.Run(() => true), "recovery lock released when wizard closes");
        error = 1223;
        ClickRecovery("Sistemi Geri Yükle");
        check(message.Text == Local("Yönetici onayı iptal edildi."), "restore button handles cancelled UAC");
        check(Task.Run(() => gate.Run(() => true)).GetAwaiter().GetResult(), "recovery lock released after cancelled UAC");
        error = 2;
        ClickRecovery("Sistemi Geri Yükle");
        check(message.Text == Local("Sistem Geri Yükleme sihirbazı açılamadı.") + " (0x00000002)",
            "missing restore wizard shows the Windows error code");
        foreach (var language in new[] { "en-US", "ru-RU" })
            check(new[] { "Sistemi Geri Yükle", "Windows Sistem Geri Yükleme", "Sistem Geri Yükleme sihirbazı açılamadı." }
                .All(key => UiTranslations.Translate(key, language) != key), "restore button localized in " + language);
        var drives = Controls(window.DiagnosticsPanel).OfType<DataGrid>().Single();
        foreach (var language in new[] { "en-US", "ru-RU", "tr-TR", "en-US" })
        {
            window.LocalizeDataGridHeaders(drives, language);
            var temperature = drives.Columns[3];
            var heading = new TextBlock { Text = temperature.Header.ToString(), FontWeight = FontWeights.SemiBold,
                FontSize = 13, Padding = new Thickness(8, 5, 8, 5) };
            heading.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            check(!temperature.Width.IsAbsolute || temperature.Width.Value >= heading.DesiredSize.Width,
                "temperature heading fits the drive table in " + language);
            var errors = language switch { "tr-TR" => "Hatalar", "ru-RU" => "Ошибки", _ => "Errors" };
            check(drives.Columns[5].Header.ToString() == errors, "drive error column switches cleanly to " + language);
        }
        window.BuildCleanupHistoryPanel();
        check(Controls(window.CleaningSettingsPanel).OfType<CheckBox>().Any(c => c.Content?.ToString() == "Akıllı önbellek temizliği"),
            "WPF adaptive cleanup setting is in cleaning");
        var history = Controls(window.CleanupHistoryPanel).OfType<DataGrid>().Single();
        var columns = history.Columns.Select(c => c.Header.ToString()).ToArray();
        check(columns.Contains("Silinen boyut") && columns.Contains("Net değişim"), "WPF history has both storage metrics");
        var owner = new Window();
        new System.Windows.Interop.WindowInteropHelper(owner).EnsureHandle();
        var skipped = new InstalledAppEntry { Id = "Vendor.App", Source = "winget", Available = "5.2", SkipVersion = true };
        var unknown = new InstalledAppEntry { Id = "Other.App", Source = "msstore", Available = "Latest" };
        foreach (var language in new[] { "tr-TR", "en-US", "ru-RU" })
        {
            string T(string text) => UiTranslations.Translate(text, language);
            var ok = new AppUpdateOutcome(DateTimeOffset.Now, "A", "Alpha", "1", "2", "Updated", "", "winget");
            var uncertain = ok with { Id = "Z", Name = "Zulu", Status = "Unverified", Detail = "0xDEMO" };
            var results = new UpdateResultsWindow(owner, [ok, uncertain], language);
            var selected = Controls(results).OfType<DataGrid>().Single().SelectedItem as UpdateResultRow;
            check(selected?.Outcome == uncertain &&
                Controls(results).OfType<Button>().Single(b => Equals(b.Content, T("Hata Ayrıntısını Kopyala"))).IsEnabled &&
                Controls(results).OfType<TextBox>().Any(box => box.Text.Contains("0xDEMO")),
                "unverified update details and copy button immediately available " + language);
            results.Close();
            var preview = new UpdatePreviewWindow(owner, [skipped, unknown], string.Join("\n", Enumerable.Repeat("Warning", 20)),
                language, (_, _, _, _) => Task.FromResult(""));
            var grid = Controls(preview).OfType<DataGrid>().Single();
            var layout = (FrameworkElement)preview.Content;
            layout.Measure(new Size(400, 300));
            layout.Arrange(new Rect(0, 0, 400, 300));
            layout.UpdateLayout();
            check(grid.ActualHeight >= 90, "compact preview keeps rows visible " + language + " " + grid.ActualHeight);
            layout.Measure(new Size(950, 495));
            layout.Arrange(new Rect(0, 0, 950, 495));
            layout.UpdateLayout();
            var skipColumn = grid.Columns[1];
            check(skipColumn.GetCellContent(grid.Items[0]) is { IsEnabled: true }
                && skipColumn.GetCellContent(grid.Items[1]) is { IsEnabled: false },
                "WPF disables skip for unknown targets only " + language);
            var save = Controls(preview).OfType<Button>().Single(b => b.Content.ToString() == T("Atlamaları Kaydet"));
            check(grid.Columns[1].Header.ToString() == T("Bu sürümü atla") && !save.IsEnabled
                && preview.SelectedPackageIds.Single().Id == unknown.Id, "WPF version preview " + language);
            var copy = (InstalledAppEntry)grid.Items[0];
            copy.SkipVersion = false;
            check(save.IsEnabled && preview.VersionChanges.Single() == copy && !copy.Update && skipped.SkipVersion,
                "WPF undo is isolated and does not opt into an update " + language);
            copy.SkipVersion = true;
            check(!save.IsEnabled && preview.VersionChanges.Count == 0, "WPF restores initial choice " + language);
            check(language == "tr-TR" || new[] { "Bu sürümü atla", "Atlamaları Kaydet", "Akıllı önbellek temizliği",
                "Silinen boyut", "Net değişim" }.All(key => T(key) != key), "translated controls " + language);
            preview.Close();
        }
        owner.Close();
    }

    private static void SettingsChecks(Action<bool, string> check)
    {
        var temp = Directory.CreateTempSubdirectory("IdleCareSettings");
        try
        {
            var first = new SettingsStore(temp.FullName);
            var second = new SettingsStore(temp.FullName);
            var stale = second.LoadAsync().GetAwaiter().GetResult();
            var chosenLanguage = stale.Language == "ru-RU" ? "tr-TR" : "ru-RU";
            first.SaveLanguageAsync(chosenLanguage).GetAwaiter().GetResult();
            var row = new InstalledAppEntry { Id = "Vendor.App", Source = "winget", Available = "5.2", SkipVersion = true };
            first.SaveVersionPreferences([row]);
            stale.BostaDakika = 19;
            second.SaveAsync(stale).GetAwaiter().GetResult();
            var latest = first.LoadAsync().GetAwaiter().GetResult();
            check(latest.Language == chosenLanguage && stale.Language == chosenLanguage && latest.BostaDakika == 19,
                "an unrelated settings save preserves a newer language choice");
            stale.Language = "en-US";
            second.SaveAsync(stale).GetAwaiter().GetResult();
            check(first.LoadAsync().GetAwaiter().GetResult().Language == "en-US", "a deliberate language edit takes effect");
            check(latest.AtlananSurumler.Count == 1 && stale.AtlananSurumler.Count == 1 && latest.BostaDakika == 19,
                "stale editor preserves a skip in saved settings and execution snapshot");
            row.SkipVersion = false;
            first.SaveVersionPreferences([row]);
            second.SaveAsync(stale).GetAwaiter().GetResult();
            check(stale.AtlananSurumler.Count == 0 && first.LoadAsync().GetAwaiter().GetResult().AtlananSurumler.Count == 0,
                "stale editor cannot restore a release after undo");
            row.SkipVersion = true;
            second.SaveAsync(stale, [row]).GetAwaiter().GetResult();
            check(stale.AtlananSurumler.Count == 1 && first.LoadAsync().GetAwaiter().GetResult().AtlananSurumler.Count == 1,
                "update and save uses the same merged preferences");
            second.SaveAsync(stale, resetVersions: true).GetAwaiter().GetResult();
            check(first.LoadAsync().GetAwaiter().GetResult().AtlananSurumler.Count == 0, "intentional reset clears skips");

            var path = Path.Combine(temp.FullName, "settings.json");
            File.WriteAllText(path, """{"WindowsGuncelle":"Kapalı","SurucuGuncelle":"unrecognized"}""");
            var invalid = first.LoadAsync().GetAwaiter().GetResult();
            check(!MaintenancePlan.Includes("WinUpdate", invalid, false)
                && !MaintenancePlan.Includes("Suruculer", invalid, false),
                "disabled or unknown update modes cannot authorize automatic installs");
            File.WriteAllText(path, """{"WindowsGuncelle":" KUR ","SurucuGuncelle":"LİSTELE"}""");
            var explicitModes = first.LoadAsync().GetAwaiter().GetResult();
            check(explicitModes is { WindowsGuncelle: "kur", SurucuGuncelle: "listele" },
                "Turkish uppercase list mode stays read-only");
            File.WriteAllText(path, """{"WindowsGuncelle":null}""");
            var missing = first.LoadAsync().GetAwaiter().GetResult();
            check(missing is { WindowsGuncelle: "kapali", SurucuGuncelle: "kur" },
                "invalid null mode disables only the affected source, absent preferences use the profile default");

            var writer = new SettingsStore(temp.FullName);
            var reader = new SettingsStore(temp.FullName);
            var model = new MaintenanceSettings { BostaDakika = 15 };
            writer.SaveAsync(model).GetAwaiter().GetResult();
            var writes = Task.Run(() =>
            {
                for (int i = 0; i < 20; i++)
                {
                    model.BostaDakika = 15 + i;
                    writer.SaveAsync(model).GetAwaiter().GetResult();
                }
            });
            var consistent = true;
            for (int i = 0; i < 40; i++)
            {
                var snapshot = (i % 2 == 0 ? reader.LoadMonitorAsync() : reader.LoadAsync()).GetAwaiter().GetResult();
                consistent &= snapshot.BostaDakika is >= 15 and <= 34 && reader.LastLoadWarning == null;
            }
            writes.GetAwaiter().GetResult();
            check(consistent && reader.LoadAsync().GetAwaiter().GetResult().BostaDakika == 34,
                "concurrent monitor and settings reads permit replacement and see complete snapshots");

            File.WriteAllText(path, "{invalid");
            reader.LoadMonitorAsync().GetAwaiter().GetResult();
            var backups = Directory.GetFiles(temp.FullName, "settings.json.corrupt-*.bak");
            check(reader.LastLoadWarning != null && backups.Length == 1 && File.ReadAllText(backups[0]) == "{invalid"
                && File.Exists(path + ".needs-review"), "malformed settings are preserved and block automatic maintenance");
            reader.SaveAsync(model).GetAwaiter().GetResult();
            check(reader.AcknowledgeSettingsReview() && reader.LoadMonitorAsync().GetAwaiter().GetResult().BostaDakika == 34
                && reader.LastLoadWarning == null, "reviewed settings are readable by the monitor after recovery");
        }
        finally { temp.Delete(true); }
    }

    private static void StageChecks(Action<bool, string> check)
    {
        var temp = Directory.CreateTempSubdirectory("IdleCareStage");
        try
        {
            var time = DateTimeOffset.UtcNow;
            var path = temp.FullName;
            CachePolicy Policy(int day) => CachePolicy.Load(path, false, time.AddDays(day));
            for (int day = 0; day < 2; day++)
            {
                var policy = Policy(day);
                policy.Record(path, 20 << 20);
                policy.Save();
            }
            foreach (var scenario in new[] { "cancelled", "failed", "incomplete", "completed" })
            {
                using var cancellation = new CancellationTokenSource();
                var result = new MaintenanceResult { AdaptiveCache = Policy(2) };
                var stages = new Dictionary<string, Action>
                {
                    ["Temp"] = () =>
                    {
                        result.AdaptiveCache.Record(path, 20 << 20);
                        if (scenario != "incomplete") result.CompletedSteps.Add("Temp");
                    },
                    ["Next"] = () =>
                    {
                        if (scenario == "cancelled") cancellation.Cancel();
                        if (scenario == "failed") result.SummaryLines.Add("Next|E|Failed");
                        result.CompletedSteps.Add("Next");
                    }
                };
                try { CleanupEngine.ExecuteStages(stages.Keys, stages, result, cancellation.Token); }
                catch (OperationCanceledException) when (scenario == "cancelled") { }
                check(Policy(3).ShouldDefer(path) == (scenario == "completed"), "defer cache only after valid run " + scenario);
            }
        }
        finally { temp.Delete(true); }
    }

    private static void RetryChecks(Action<bool, string> check)
    {
        var temp = Directory.CreateTempSubdirectory("IdleCareRetry");
        try
        {
            var folder = temp.CreateSubdirectory("browser").FullName;
            using (var large = File.Create(Path.Combine(folder, "large"))) large.SetLength(15 << 20);
            using var locked = new FileStream(Path.Combine(folder, "busy"), FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            var result = new MaintenanceResult { AdaptiveCache = CachePolicy.Load(temp.FullName, false, DateTimeOffset.UtcNow) };
            var target = new CleanupEngine.Target("browser", folder, DateTime.MinValue) { Adaptive = true };
            var task = Task.Run(() => CleanupEngine.CleanTarget(target, result, CancellationToken.None));
            var retrying = SpinWait.SpinUntil(() => result.SharingRetryBatches > 0 || task.IsCompleted, 3000);
            locked.SetLength(32);
            task.GetAwaiter().GetResult();
            result.AdaptiveCache.Save();
            check(retrying && result.SharingRetryBatches == 1 && result.DeletedFiles == 1
                && !File.Exists(Path.Combine(temp.FullName, "cache-activity.json")), "changed retry never trains a partial browser cache");
        }
        finally { temp.Delete(true); }
    }

    private static void VersionChecks(Action<bool, string> check)
    {
        var settings = JsonSerializer.Deserialize<MaintenanceSettings>(
            """{"AtlananSurumler":[{"Id":"Vendor.App","Source":"winget","Version":"5.2"}]}""")!;
        var candidate = new WingetUpgradeEntry("Vendor.App", "Demo", "5.1", "5.2", "winget");
        check(!SystemMaintenanceSteps.Eligible(settings, candidate), "skip exact package release in maintenance");
        check(!SystemMaintenanceSteps.Eligible(settings, candidate with { Id = "vendor.app", Source = "WinGet" })
            && SystemMaintenanceSteps.EligibleForPreview(settings, candidate), "skipped target remains visible for undo");
        check(SystemMaintenanceSteps.Eligible(settings, candidate with { Available = "5.3" })
            && SystemMaintenanceSteps.Eligible(settings, candidate with { Available = "5.20" })
            && SystemMaintenanceSteps.Eligible(settings, candidate with { Id = "Other.App" })
            && SystemMaintenanceSteps.Eligible(settings, candidate with { Source = "other" }),
            "rescan allows only different releases, packages or sources");
        foreach (var label in new[] { "Latest", "Unknown", "", "5.2…", "1.0...", "<5.2", "—" })
        {
            var unknown = new InstalledAppEntry { Id = candidate.Id, Source = "winget", Available = label, SkipVersion = true };
            check(!unknown.CanSkipVersion && !unknown.SkipVersion && unknown.Update, "no skip for placeholder " + label);
        }
        var row = new InstalledAppEntry { Id = candidate.Id, Source = "winget", Available = "5.3", SkipVersion = true };
        check(!row.Update && row.SkipVersion, "skipping deselects the update");
        VersionSkips.Apply(settings, [row]);
        var saved = JsonSerializer.Deserialize<MaintenanceSettings>(JsonSerializer.Serialize(settings, SettingsStore.JsonOptions))!;
        check(saved.AtlananSurumler.Count == 1 && SystemMaintenanceSteps.Eligible(saved, candidate)
            && !SystemMaintenanceSteps.Eligible(saved, candidate with { Available = "5.3" }), "skip replacement survives storage");
        var stale = new InstalledAppEntry { Id = candidate.Id, Source = "winget", Available = "5.2" };
        VersionSkips.Apply(saved, [stale]);
        check(saved.AtlananSurumler.Count == 1, "stale undo cannot clear another release");
        row.Update = true;
        VersionSkips.Apply(saved, [row]);
        check(!row.SkipVersion && saved.AtlananSurumler.Count == 0
            && SystemMaintenanceSteps.Eligible(saved, candidate with { Available = "5.3" }), "updating undoes the skip");
        saved.UygulamaHaricListesi.Add(candidate.Id);
        check(!SystemMaintenanceSteps.EligibleForPreview(saved, candidate)
            && !SystemMaintenanceSteps.Eligible(saved, candidate), "permanent exclusions are preserved");
    }

    private static void CachePolicyChecks(Action<bool, string> check)
    {
        const long mib = 1024 * 1024;
        var root = Directory.CreateTempSubdirectory("IdleCareSmart");
        try
        {
            var cache = root.CreateSubdirectory("DXCache").FullName;
            var entry = Path.Combine(cache, "test.cache");
            var time = DateTimeOffset.UtcNow;
            CachePolicy At(double day, bool manual = false) => CachePolicy.Load(root.FullName, manual, time.AddDays(day));
            void Learn(double day, string path, long bytes)
            {
                var tracker = At(day);
                tracker.Record(path, bytes);
                tracker.Save();
            }
            Learn(0, cache, 20 * mib);
            Learn(2, cache, 15 * mib);
            check(!At(2).ShouldDefer(cache), "one rapid refill still cleans");
            Learn(4, cache, 15 * mib);
            check(At(4).ShouldDefer(cache + Path.DirectorySeparatorChar) && At(10).ShouldDefer(cache.ToUpperInvariant()),
                "two refills at 75 percent and 48 hours defer the same folder");
            check(!At(5, true).ShouldDefer(cache) && !At(11).ShouldDefer(cache) && !At(3).ShouldDefer(cache),
                "manual cleanup, seven-day expiry and clock rollback override cache hold");
            foreach (var test in new[] { ("small", 9 * mib, 9 * mib, 1.0), ("slow", 20 * mib, 20 * mib, 2.1),
                         ("low", 20 * mib, 14 * mib, 1.0) })
            {
                var path = Path.Combine(root.FullName, test.Item1);
                Learn(4, path, test.Item2);
                Learn(4 + test.Item4, path, test.Item3);
                Learn(4 + test.Item4 * 2, path, test.Item3);
                check(!At(9).ShouldDefer(path), "no cache hold for " + test.Item1);
            }
            var json = Directory.GetFiles(root.FullName, "*.json").Single();
            check(!File.ReadAllText(json).Contains("DXCache", StringComparison.OrdinalIgnoreCase), "cache state omits folder names");
            var target = new CleanupEngine.Target("Test", cache, DateTime.MinValue) { Cache = true };
            File.WriteAllText(entry, "sample");
            var automatic = new MaintenanceResult { AdaptiveCache = At(9) };
            CleanupEngine.CleanTarget(target, automatic, CancellationToken.None);
            check(File.Exists(entry) && automatic.DeletedFiles == 0 && automatic.Details.Any(line => line.Contains("ertelendi")),
                "scheduled cache cleanup defers without counting bytes");
            var manual = new MaintenanceResult { AdaptiveCache = At(9, true) };
            CleanupEngine.CleanTarget(target, manual, CancellationToken.None);
            check(!File.Exists(entry) && manual.DeletedFiles == 1, "manual maintenance cleans a deferred cache");
            File.WriteAllText(entry, "sample");
            CleanupEngine.CleanTarget(target, new MaintenanceResult(), CancellationToken.None);
            check(!File.Exists(entry), "disabled policy keeps original behavior");
            File.WriteAllText(json, "{broken");
            check(!At(9).ShouldDefer(cache), "corrupt adaptive data does not stop cleanup");
            for (var i = 0; i < 3; i++)
            {
                using (var file = File.Create(entry)) file.SetLength(10 * mib);
                var run = new MaintenanceResult { AdaptiveCache = At(10 + i) };
                CleanupEngine.CleanTarget(target, run, CancellationToken.None);
                run.AdaptiveCache.Save();
            }
            check(At(13).ShouldDefer(cache), "actual successful cache deletion updates policy");
            File.WriteAllText(entry, "preserve");
            var cancelled = new MaintenanceResult { AdaptiveCache = At(21) };
            try { CleanupEngine.CleanTarget(target, cancelled, new CancellationToken(true)); }
            catch (OperationCanceledException) { }
            check(File.Exists(entry) && cancelled.DeletedFiles == 0, "cancelled cache cleanup leaves files alone");
            var many = At(22);
            for (int i = 0; i < 350; i++) many.Record(Path.Combine(root.FullName, i.ToString()), 30 * mib);
            many.Save();
            using var records = JsonDocument.Parse(File.ReadAllText(json));
            check(records.RootElement.EnumerateObject().Count() == 256, "cache history is bounded");
        }
        finally { root.Delete(true); }
    }
}
