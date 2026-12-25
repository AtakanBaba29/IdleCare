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
        window.BuildCleaningSettings();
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
            var preview = new UpdatePreviewWindow(owner, [skipped, unknown], "", language, (_, _, _, _) => Task.FromResult(""));
            var grid = Controls(preview).OfType<DataGrid>().Single();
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
