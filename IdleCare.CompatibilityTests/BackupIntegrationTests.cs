using System.IO;
using System.Text.Json;
using IdleCare.Desktop;

internal static class BackupIntegrationTests
{
    internal static void Run(Action<bool, string> check)
    {
        var settings = JsonSerializer.Deserialize<MaintenanceSettings>("{}")!;
        check(settings.GeriYuklemeNoktasi && !MaintenancePlan.Includes("DosyaYedegi", settings, false)
            && new BackupGuard(settings.Backup).AllowsCleanup(true), "legacy settings retain Standard maintenance");
        check(settings.Backup.Keep == 5 && settings.Backup.Sources.SequenceEqual(
            new[] { "Desktop", "PublicDesktop", "Documents", "Downloads", "Pictures" }), "default backup sources");
        var root = Directory.CreateTempSubdirectory("IdleCare-Guard-");
        try
        {
            var state = root.CreateSubdirectory("state").FullName;
            CheckProtectionSettings(root, check);
            CheckTargetReports(state, check);
            CheckRestoreReservation(check);
            var preferences = root.CreateSubdirectory("settings").FullName;
            var names = new MaintenanceSettings { Backup = new() { Sources =
                [@"\\example.invalid\docs\Folder", @"\\example.invalid\docs\folder", @"\\example.invalid\docs\Folder"] } };
            File.WriteAllText(Path.Combine(preferences, "settings.json"), JsonSerializer.Serialize(names));
            var stored = new SettingsStore(preferences).LoadAsync().GetAwaiter().GetResult();
            check(stored.Backup.Sources.SequenceEqual(names.Backup.Sources.Take(2)),
                "settings retain case-sensitive source names and remove exact duplicates");
            var source = root.CreateSubdirectory("İndirilenler").FullName;
            var target = root.CreateSubdirectory("target").FullName;
            check(CleanupScope.InDownloads(source, source) && CleanupScope.InDownloads(Path.Combine(source, "cache"), source + "\\")
                && !CleanupScope.InDownloads(source + "2", source) && !CleanupScope.InDownloads(root.FullName, source),
                "generic cleanup respects redirected Downloads and its children without matching siblings");
            var options = settings.Backup = new() { Enabled = true, Sources = [source], Target = BackupWindows.StoreTarget(target) };
            settings.IndirilenlerGun = 1;
            settings.IndirilenlerGeriDonusumeGonder = false;
            var roundTrip = JsonSerializer.Deserialize<MaintenanceSettings>(JsonSerializer.Serialize(settings))!;
            check(MaintenancePlan.Includes("DosyaYedegi", roundTrip, true) && roundTrip.Backup.Target == options.Target
                && roundTrip.GeriYuklemeNoktasi, "Full persists the target identity alongside system protection");
            var cost = new Dictionary<string, double> { ["DosyaYedegi"] = 800, ["Indirilenler"] = 2, ["Temp"] = 1 };
            check(AutomaticCycle.Order(["Temp", "DosyaYedegi", "Indirilenler"], cost)[0] == "DosyaYedegi",
                "backup precedes faster cleanup stages");
            var pass = new AutomaticCycle(state, cost) { UserReturned = true };
            pass.Begin(settings);
            var result = new MaintenanceResult { Cycle = pass };
            result.CompletedSteps.AddRange(["GeriYukleme", "DosyaYedegi", "Disk"]);
            pass.Pause(result);
            var follow = new AutomaticCycle(state, cost);
            follow.Begin(settings);
            var pending = follow.Prepare(settings, new MaintenanceResult(), ["DosyaYedegi", "Disk", "Indirilenler"], default);
            check(follow.Resuming && pending.SequenceEqual(new[] { "DosyaYedegi", "Indirilenler" }),
                "resume rechecks backups and reuses completed diagnostics");

            var old = DateTime.UtcNow.AddDays(-9);
            string Seed(string name, string value)
            {
                var path = Path.Combine(source, name);
                File.WriteAllText(path, value);
                File.SetCreationTimeUtc(path, old);
                File.SetLastWriteTimeUtc(path, old);
                return path;
            }
            var original = Seed("unchanged.txt", "copy");
            var changed = Seed("changed.txt", "seed");
            var broken = Seed("broken.txt", "safe");
            var report = FileBackupStore.RunCore(options, default, null,
                new(state, BackupWindows.FreeBytes, BackupWindows.Classify, (_, _) => throw new IOException()));
            var snapshot = report.Snapshot!;
            var guard = new BackupGuard(options, state);
            check(!guard.AllowsCleanup(false) && !guard.AllowsCleanup(true), "Full defaults to blocking both cleanups");
            guard.Accept(report);
            check(report.Success && guard.AllowsCleanup(false) && !guard.AllowsCleanup(true),
                "opting out of Downloads prevents cleaning Downloads");
            // Simulate the shell Downloads token only after copying the test folder.
            // Never pass this token to a backup scan, even on failure.
            options.Sources.Add("Downloads");
            check(guard.AllowsCleanup(true), "verified copy authorizes the selected download scope");
            try { guard.AllowsCleanup(true, new CancellationToken(true)); check(false, "cancelled backup recheck authorized cleanup"); }
            catch (OperationCanceledException) { check(true, "backup verification respects cleanup cancellation"); }
            var failure = report with { LastSuccess = null, Failed = ["locked"], Snapshot = null };
            BackupCoordinator.Record(options, report, state);
            BackupCoordinator.Record(options, failure, state);
            var last = BackupCoordinator.ReadReport(options, state);
            check(last?.LastSuccess == snapshot.Created && last.Failed.Count == 1 && last.Snapshot == null,
                "failed run preserves prior success time and cannot reuse an old cleanup authorization");
            foreach (var incomplete in new[] { failure, report with { Cloud = ["offline"] },
                report with { Snapshot = snapshot with { Complete = false } } })
            {
                guard.Accept(incomplete);
                check(!guard.AllowsCleanup(true) && !guard.AllowsCleanup(false) && !guard.MatchesDownload(original, default),
                    "incomplete or failed backups block both cleanups");
            }
            guard.Accept(report);
            var entry = snapshot.Files.Single(f => f.OriginalPath == original);
            var restore = Path.Combine(root.FullName, "restore.txt");
            File.WriteAllText(restore, "keep");
            var batch = new FileBackupStore.RestoreSession(options, snapshot.Id, state);
            foreach (var version in snapshot.Files)
            {
                var copy = Path.Combine(root.FullName, "batch", Path.GetFileName(version.OriginalPath));
                batch.Restore(version, copy, false, default);
                check(File.ReadAllText(copy) == File.ReadAllText(version.OriginalPath), "restored verified batch item");
            }
            try { batch.Restore(entry with { OriginalPath = "changed" }, restore, true, default); check(false, "injected item accepted"); }
            catch (InvalidDataException) { check(File.ReadAllText(restore) == "keep", "batch rejects entries outside the selected version"); }
            try
            {
                FileBackupStore.RestoreCore(options, snapshot, entry, restore, true, default, state,
                    _ => throw new UnauthorizedAccessException("simulated write block"));
                check(false, "denied restore must fail");
            }
            catch (UnauthorizedAccessException)
            {
                check(File.ReadAllText(restore) == "keep" && !root.EnumerateFiles("*.part").Any(),
                    "denied restore leaves original and removes its own temporary data");
            }
            var vault = Path.Combine(target, FileBackupStore.FolderName, WindowsContext.CurrentUserSid());
            check(!CleanupScope.CanScan(vault) && CleanupScope.InBackupStore(Path.Combine(vault, "nested")),
                "generic cleanup excludes backup data");
            var manifest = Path.Combine(vault, snapshot.Id + ".json");
            CheckLegacyReceipts(root, manifest, options, snapshot, entry, check);
            File.Move(manifest, manifest + ".offline");
            check(!guard.AllowsCleanup(false) && !guard.AllowsCleanup(true), "missing manifest revokes cleanup permission");
            File.Move(manifest + ".offline", manifest);
            CheckRecovery(root, manifest, snapshot, entry, check);
            var damaged = Path.Combine(vault, snapshot.Files.Single(f => f.OriginalPath == broken).Blob);
            File.WriteAllText(damaged, "bad!");
            File.SetLastWriteTimeUtc(damaged, old.AddDays(1));
            check(!guard.AllowsCleanup(false) && !guard.AllowsCleanup(true),
                "a same-size backup edit after publication blocks both cleanups");
            check(!CleanupEngine.CleanDownloads(settings, source, result, default, guard) &&
                result.DeletedFiles == 0 && File.Exists(original) && !pass.DownloadsChanged,
                "damaged backup prevents even the unchanged originals from being deleted");
            check(!guard.MatchesDownload(broken, default), "individual cleanup also rejects a corrupted copy");
            File.WriteAllText(damaged, "safe");
            check(guard.AllowsCleanup(true), "a timestamp change alone does not block verified content");
            Seed("changed.txt", "edit");
            Seed("broken.txt", "also edited");
            var fresh = Seed("new.txt", "new!");
            CleanupEngine.CleanDownloads(settings, source, result, default, guard);
            check(pass.DownloadsChanged, "the first verified deletion is recorded even before the stage completes");
            check(!File.Exists(original) && result.DeletedFiles == 1 && File.Exists(fresh) &&
                File.Exists(changed) && File.Exists(broken) && result.SkippedFiles == 3,
                "only unchanged verified downloads removed, including same-size and timestamp checks");
            var alternative = Path.Combine(source, "unchanged (2).txt");
            check(SharedDesktopRestore.Allowed(source, original, original, true)
                && SharedDesktopRestore.Allowed(source, original, alternative, false)
                && !SharedDesktopRestore.Allowed(source, original, alternative, true)
                && !SharedDesktopRestore.Allowed(source, original, restore, true)
                && !SharedDesktopRestore.Allowed(source, original, original + ":stream", true)
                && !SharedDesktopRestore.Allowed(source, original, Path.Combine(source, "..", "restore.txt"), true),
                "privileged restore limited to original shared desktop path or a new numbered copy");
            foreach (var lang in new[] { "en-US", "ru-RU" })
                foreach (var notice in new[] { BackupCoordinator.FailedNote, BackupCoordinator.AccessNote, BackupCoordinator.RestoreNote,
                    BackupCoordinator.RetentionNote, MaintenanceGate.FileBusy })
                    check(UiTranslations.Translate(notice, lang) != notice, "localized backup warning " + lang);
        }
        finally { root.Delete(recursive: true); }
    }

    private static void CheckProtectionSettings(DirectoryInfo root, Action<bool, string> check)
    {
        foreach (var (name, json, block) in new (string, string, bool)[]
        {
            ("legacy", """{"IndirilenlerGun":7}""", false),
            ("no-mode", """{"Backup":{"Sources":["Downloads"],"Target":"X:\\data","Keep":5}}""", true),
            ("no-folders", """{"Backup":{"Enabled":true,"Target":"X:\\data","Keep":5}}""", true),
            ("no-keep", """{"Backup":{"Enabled":true,"Target":"X:\\data","Sources":["Desktop"]}}""", true),
            ("bad-count", """{"Backup":{"Enabled":true,"Sources":["Desktop"],"Target":"X:\\data","Keep":0}}""", true),
            ("empty-target", """{"Backup":{"Enabled":true,"Sources":["Desktop"],"Target":" ","Keep":5}}""", true),
            ("empty-folders", """{"Backup":{"Enabled":true,"Sources":[],"Target":"X:\\data","Keep":5}}""", true),
            ("standard", """{"Backup":{"Enabled":false,"Sources":[],"Target":"","Keep":5}}""", false)
        })
        {
            var dir = root.CreateSubdirectory(name).FullName;
            var file = Path.Combine(dir, "settings.json");
            File.WriteAllText(file, json);
            var store = new SettingsStore(dir);
            var settings = store.LoadAsync().GetAwaiter().GetResult();
            check((store.LastLoadWarning != null) == block && File.Exists(file + ".needs-review") == block &&
                (block ? Directory.EnumerateFiles(dir).Any(p => File.ReadAllText(p) == json) : !settings.Backup.Enabled),
                "backup settings protect incomplete policies and support old profiles " + name);
        }
    }

    private static void CheckRestoreReservation(Action<bool, string> check)
    {
        var name = "IdleCare.BackupTest." + Guid.NewGuid().ToString("N");
        var editor = new MaintenanceGate(name, () => false, () => false);
        var monitor = new MaintenanceGate(name, () => false, () => false);
        using (var reservation = editor.ReserveFiles())
        {
            check(monitor.FileOperationActive && editor.Run(() => true, fileOperation: true),
                "file worker keeps exclusive access while a batch is reserved");
            try
            {
                using var duplicate = monitor.ReserveFiles();
                check(false, "another restore must wait");
            }
            catch (MaintenanceBlockedException ex)
            {
                check(ex.Message == MaintenanceGate.FileBusy, "a second restore waits for the entire batch");
            }
            bool blocked = Task.Run(() =>
            {
                try { return monitor.Run(() => false); }
                catch (MaintenanceBlockedException) { return true; }
            }).GetAwaiter().GetResult();
            check(blocked, "maintenance waits between files and during restore prompts");
        }
        check(!monitor.FileOperationActive && monitor.Run(() => true), "maintenance resumes after the file reservation ends");
    }

    private static void CheckTargetReports(string state, Action<bool, string> check)
    {
        var a = new BackupOptions { Target = @"\\server.invalid\share\Folder" };
        var b = new BackupOptions { Target = @"\\server.invalid\share\folder" };
        var now = DateTimeOffset.UtcNow;
        BackupCoordinator.Record(a, new(now, now, ["first"], [], [], 1, 0), state);
        check(BackupCoordinator.ReadReport(b, state) == null, "case-distinct targets have independent reports");
        BackupCoordinator.Record(b, new(now, null, ["second"], [], [], 0, 0), state);
        check(BackupCoordinator.ReadReport(b, state)?.LastSuccess == null &&
            BackupCoordinator.ReadReport(a, state)?.Failed.Single() == "first", "target success and failures never leak between folders");
    }

    private static void CheckLegacyReceipts(DirectoryInfo root, string manifest, BackupOptions options,
        BackupSnapshot snapshot, BackupEntry entry, Action<bool, string> check)
    {
        var oldState = root.CreateSubdirectory("legacy-receipts").FullName;
        var oldId = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(options.Target.ToUpperInvariant())));
        var oldIndex = Directory.CreateDirectory(Path.Combine(oldState, "BackupReceipts", oldId)).FullName;
        File.WriteAllBytes(Path.Combine(oldIndex, snapshot.Id + ".sha256"),
            System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(manifest)));
        var restored = Path.Combine(oldState, "from-legacy.txt");
        var version = FileBackupStore.ListCore(options, oldState).Single();
        FileBackupStore.RestoreCore(options, version, entry, restored, false, default, oldState);
        check(File.ReadAllText(restored) == "copy", "legacy receipts still open a verified version in the selected vault");
    }

    private static void CheckRecovery(DirectoryInfo root, string manifest, BackupSnapshot snapshot, BackupEntry entry,
        Action<bool, string> check)
    {
        // Transfer only the dated manifest and one data file. No profile state, SID, or receipt.
        var media = root.CreateSubdirectory("transfer").FullName;
        var path = Path.Combine(media, Path.GetFileName(manifest));
        File.Copy(manifest, path);
        File.Copy(Path.Combine(Path.GetDirectoryName(manifest)!, entry.Blob), Path.Combine(media, entry.Blob));
        var recovery = new FileBackupStore.RecoverySet(path, root.FullName);
        var destination = recovery.Destination(entry);
        recovery.Recover(entry, default);
        check(File.ReadAllText(destination) == "copy" && Path.GetDirectoryName(recovery.Folder) == root.FullName &&
            destination.StartsWith(recovery.Folder + "\\", StringComparison.Ordinal),
            "recovery without local receipts goes to a new subfolder");
        File.WriteAllText(destination, "keep");
        try { recovery.Recover(entry, default); check(false, "portable recovery must not overwrite"); }
        catch (IOException) { check(File.ReadAllText(destination) == "keep", "portable recovery cannot overwrite a file"); }
        var another = snapshot.Files.First(f => f.Blob != entry.Blob);
        try { recovery.Recover(another, default); check(false, "portable recovery rejects missing data"); }
        catch (IOException) { check(!File.Exists(recovery.Destination(another)), "missing data creates no restored file"); }
        foreach (var invalid in new[] { entry with { Blob = @"..\other" }, entry with { OriginalPath = @"C:\dir\..\secret" },
            entry with { OriginalPath = @"C:\stream:ads" }, entry with { OriginalPath = @"C:\NUL.txt" } })
        {
            File.WriteAllText(path, JsonSerializer.Serialize(snapshot with { Files = [invalid] }));
            try { _ = new FileBackupStore.RecoverySet(path, root.FullName); check(false, "unsafe manifest accepted"); }
            catch (Exception error) when (error is IOException or InvalidDataException)
            { check(true, "unsafe recovery file or data location rejected"); }
        }
    }
}
