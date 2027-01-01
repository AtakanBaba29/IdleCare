using System.IO;
using IdleCare.Desktop;
using static IdleCare.Desktop.FileBackupStore;

internal static class FileBackupStoreTests
{
    internal static void Run(Action<bool, string> check)
    {
        // All input, output, receipt and restore paths live under this new, private directory.
        var sandbox = Directory.CreateTempSubdirectory("IdleCare-BackupTests-");
        try
        {
            var source = sandbox.CreateSubdirectory("Masaüstü").FullName;
            var target = sandbox.CreateSubdirectory("USB").FullName;
            var state = sandbox.CreateSubdirectory("state").FullName;
            var vault = Path.Combine(target, FolderName, WindowsContext.CurrentUserSid());
            var first = Path.Combine(source, "kısayol.lnk");
            var sub = Directory.CreateDirectory(Path.Combine(source, string.Join('\\', Enumerable.Repeat("şğüçİ_123456789", 19))));
            var second = Path.Combine(sub.FullName, "klasör_ışık.txt");
            File.WriteAllText(first, "shortcut");
            File.WriteAllText(second, "orijinal");
            var options = new BackupOptions { Enabled = true, Sources = [source, sub.FullName], Target = target, Keep = 2 };
            var io = new BackupIO(state, BackupWindows.FreeBytes, BackupWindows.Classify,
                (_, _) => throw new IOException("snapshot unavailable"));
            CheckPublication(sandbox, io, check);
            CheckMixedIndexes(sandbox, io, check);
            string ResolveTestFolder(string key) => key == "Downloads" ? source : throw new DirectoryNotFoundException();
            check(BackupWindows.SourceKey(source + "\\", ResolveTestFolder) == "Downloads" &&
                BackupWindows.SourceKey(sub.FullName, ResolveTestFolder) == sub.FullName,
                "re-adding redirected Downloads restores the shell identity without changing custom sources");
            BackupReport Execute(BackupIO? custom = null, CancellationToken token = default) =>
                RunCore(options, token, null, custom ?? io);
            List<BackupSnapshot> Versions() => ListCore(options, state);
            static bool Throws(Action action)
            {
                try { action(); return false; }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return true; }
            }
            var original = Execute();
            check(original.Success && original.Copied == 2 && original.Snapshot!.Files.Count == 2 && second.Length > 260,
                "long Turkish paths and shortcuts are preserved once under overlapping sources: " + string.Join(", ", original.Failed));
            var before = Versions().Single();
            var entry = before.Files.Single(f => f.OriginalPath == second);
            var restored = Path.Combine(sandbox.FullName, "restore", "ışıltı", "ö.txt");
            void Recover(bool overwrite) => RestoreCore(options, before, entry, restored, overwrite, default, state);
            Recover(false);
            check(File.ReadAllText(restored) == "orijinal" && File.GetLastWriteTimeUtc(restored) == File.GetLastWriteTimeUtc(second),
                "restoration verifies content and keeps the source modification time");
            File.WriteAllText(restored, "existing");
            check(Throws(() => Recover(false)) && File.ReadAllText(restored) == "existing",
                "a restore conflict leaves the existing file untouched");
            Recover(true);
            check(File.ReadAllText(restored) == "orijinal", "explicit overwrite restores the verified selection");
            var conflict = Path.Combine(sandbox.FullName, new string('ş', 246) + "📁abc.txt");
            File.WriteAllText(conflict, "keep");
            var alternative = BackupRestoreWindow.UnusedPath(conflict, default);
            check(Path.GetFileName(alternative).Length <= 255 && alternative.EndsWith(" (2).txt") &&
                !Path.GetFileName(alternative).Contains('\uD83D'),
                "long conflict names reserve room for the counter without splitting a surrogate pair");
            RestoreCore(options, before, entry, alternative, false, default, state);
            var nextCopy = BackupRestoreWindow.UnusedPath(conflict, default);
            check(File.ReadAllText(conflict) == "keep" && File.ReadAllText(alternative) == "orijinal" &&
                nextCopy.EndsWith(" (3).txt"), "long conflict copies preserve the original and previous copies");
            var folderConflict = sandbox.CreateSubdirectory("çakışma.txt").FullName;
            var child = Path.Combine(folderConflict, "kalacak.txt");
            File.WriteAllText(child, "keep");
            var asCopy = BackupRestoreWindow.UnusedPath(folderConflict, default);
            check(BackupRestoreWindow.ConflictAt(folderConflict) == BackupRestoreWindow.Conflict.Folder &&
                BackupRestoreWindow.ConflictAt(child) == BackupRestoreWindow.Conflict.File &&
                BackupRestoreWindow.ConflictAt(asCopy) == BackupRestoreWindow.Conflict.None,
                "restore distinguishes a folder conflict from a file and a free path");
            RestoreCore(options, before, entry, asCopy, false, default, state);
            check(File.ReadAllText(child) == "keep" && File.ReadAllText(asCopy) == "orijinal",
                "folder conflict recovery leaves the folder and its children intact");

            var stamp = File.GetLastWriteTimeUtc(second);
            File.WriteAllText(second, "modified");
            File.SetLastWriteTimeUtc(second, stamp);
            var changed = Execute();
            check(changed.Success && changed.Copied == 1 && changed.Reused == 1 && Versions().Count == 2,
                "changed bytes with identical size and timestamp get a new version");
            var oldBlob = Path.Combine(vault, entry.Blob);
            check(File.ReadAllText(oldBlob) == "orijinal", "replacing a source preserves the historical version");
            var foreign = Path.Combine(vault, Guid.NewGuid().ToString("N") + ".blob");
            File.WriteAllText(foreign, "unrelated");
            var unchanged = Execute();
            check(unchanged.Success && unchanged.Copied == 0 && unchanged.Reused == 2 &&
                Versions().Count == 2 && !File.Exists(oldBlob) && File.ReadAllText(foreign) == "unrelated",
                "retention removes only owned, unreferenced data after two complete versions");

            // An actual exclusive lock forces fallback. Never create VSS snapshots in the test process.
            var mock = Path.Combine(sandbox.FullName, "mock-shadow");
            File.Copy(first, mock);
            using (File.Open(first, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var locked = Execute();
                check(!locked.Success && locked.Failed.Any(f => f.Contains(first)), "locked files are reported if no snapshot is available");
                int reads = 0;
                var fromShadow = Execute(io with { Locked = (p, _) => { reads++; return File.OpenRead(mock); } });
                check(fromShadow.Success && reads > 0, "an exclusive lock can use snapshot data when provided");
            }
            options.Keep = 1;
            var last = Versions().First(v => v.Complete);
            options.Sources = [sandbox.CreateSubdirectory("empty").FullName];
            var empty = Execute();
            check(!empty.Success && empty.Snapshot == null && Versions().Any(v => v.Id == last.Id),
                "an empty source cannot replace the last usable version with a retention limit of one");
            options.Sources = [source];
            var onlyLinks = Execute(io with
            {
                Classify = path => path == first || path == second ? BackupEntryKind.Link : BackupWindows.Classify(path)
            });
            check(!onlyLinks.Success && onlyLinks.Links.Count == 2 && Versions().Any(v => v.Id == last.Id),
                "link-only folders cannot retire a complete backup");
            var deniedSource = Execute(io with
            {
                Classify = path => path == first ? throw new UnauthorizedAccessException() : BackupWindows.Classify(path)
            });
            check(!deniedSource.Success && deniedSource.Failed.Any(f => f.Contains(first) && f.Contains("okuma izni") &&
                !f.Contains(BackupCoordinator.AccessNote)), "source access denial is not reported as a destination write failure");
            var partial = Execute(io with
            {
                Classify = path => path == first ? BackupEntryKind.Cloud : BackupWindows.Classify(path)
            });
            check(!partial.Success && partial.Cloud.SequenceEqual([first]) && partial.Failed.Count == 0 &&
                partial.Snapshot?.Files.Any(f => f.OriginalPath == first) == false && Versions().Any(v => v.Id == last.Id),
                "cloud-only data is reported separately and the last complete version is pinned");
            var fakeLink = Execute(io with
            {
                Classify = path => path == first ? BackupEntryKind.Link : BackupWindows.Classify(path)
            });
            check(fakeLink.Links.SequenceEqual([first]) && fakeLink.Snapshot?.Files.All(f => f.OriginalPath != first) == true,
                "a link is recorded without being opened");
            var full = Execute(io with { FreeBytes = _ => 0 });
            check(!full.Success && full.Failed.Count > 0 && full.FailedFileCount == 2 && full.Snapshot is null,
                "insufficient free space prevents publishing a snapshot");
            File.WriteAllText(first, "changed shortcut");
            var snapshotCalls = 0;
            var targetLocked = Execute(io with
            {
                DuringCopy = _ => throw new IOException("destination locked", unchecked((int)0x80070021)),
                Locked = (_, _) => { snapshotCalls++; return File.OpenRead(mock); }
            });
            check(!targetLocked.Success && snapshotCalls == 0 && targetLocked.Failed.Any(f => f.Contains("destination locked")),
                "a destination lock during transfer never triggers VSS");
            var deniedTarget = Execute(io with { DuringCopy = _ => throw new UnauthorizedAccessException() });
            check(!deniedTarget.Success && deniedTarget.Failed.Any(f => f.Contains(BackupCoordinator.AccessNote)),
                "destination write failure keeps controlled folder access guidance");
            var lost = Execute(io with { DuringCopy = _ => throw new IOException("device removed") });
            check(!lost.Success && lost.Failed.Any(f => f.Contains("device removed")) &&
                !Directory.EnumerateFiles(vault, "*.part").Any() && Versions().Any(v => v.Complete),
                "device removal during transfer cannot publish a success or delete the last good snapshot");
            using var cancelled = new CancellationTokenSource();
            try { Execute(io with { DuringCopy = _ => cancelled.Cancel() }, cancelled.Token); check(false, "backup cancelled"); }
            catch (OperationCanceledException) { check(!Directory.EnumerateFiles(vault, "*.part").Any(), "cancelled copy removes its temporary file"); }

            File.Copy(first, mock, true);
            using (var range = File.Open(first, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                range.Lock(0, 1);
                using (var reader = BackupWindows.OpenLocal(first))
                    check(reader.CanRead, "byte-range lock allows opening the live file");
                var fromShadow = Execute(io with { Locked = (_, _) => { snapshotCalls++; return File.OpenRead(mock); } });
                check(fromShadow.Success && snapshotCalls == 2 && !Directory.EnumerateFiles(vault, "*.part").Any(),
                    "source byte-range read lock retries both hash and copy from snapshot data");
            }
            var good = Execute().Snapshot!;
            var chosen = good.Files.First(f => f.OriginalPath == first);
            var originalDestination = File.ReadAllText(restored);
            var blob = Path.Combine(vault, chosen.Blob);
            check(MatchesCopy(options, chosen, default, state), "matching bytes pass the final cleanup guard");
            File.WriteAllBytes(blob, new byte[chosen.Size]);
            check(!MatchesCopy(options, chosen, default, state), "corrupt destination bytes prevent download cleanup");
            check(Throws(() => RestoreCore(options, good, chosen, restored, true, default, state))
                && File.ReadAllText(restored) == originalDestination, "SHA mismatch cannot overwrite an existing destination");
            var repaired = Execute();
            check(repaired.Success && repaired.Copied == 1, "a corrupt reused object is replaced by verified data");
            check(Throws(() => RestoreCore(options, repaired.Snapshot!, repaired.Snapshot!.Files.First(), blob,
                true, default, state)), "the backup store itself cannot become a restore destination");
            var trash = sandbox.CreateSubdirectory("$Recycle.Bin").FullName;
            options.Target = trash;
            check(!Execute().Success && !Directory.Exists(Path.Combine(trash, FolderName)), "reject targets inside recycle bins");
            options.Target = target;
            var forged = repaired.Snapshot!.Files.First() with { Blob = @"..\not-a-blob" };
            check(Throws(() => RestoreCore(options, repaired.Snapshot!, forged, restored, true, default, state)),
                "a forged entry cannot access arbitrary paths");
            var damagedManifest = Path.Combine(vault, repaired.Snapshot.Id + ".json");
            File.AppendAllText(damagedManifest, " ");
            check(Throws(() => Versions()), "an altered manifest cannot authorize a restore");
            var replacement = Execute();
            check(replacement.RetentionPaused && replacement.Success,
                "missing validation of older versions explicitly pauses retention without blocking the new backup");
            check(replacement.Success && replacement.Reused == 0 && File.Exists(damagedManifest) &&
                Versions().Single().Id == replacement.Snapshot?.Id && File.ReadAllText(foreign) == "unrelated",
                "a corrupt last manifest permits a fresh backup without reuse or deleting unknown data");
            File.Delete(Path.Combine(vault, replacement.Snapshot!.Id + ".json"));
            check(Throws(() => Versions()), "missing and invalid manifests cannot authorize a restore");
            var rebuilt = Execute();
            check(rebuilt.Success && rebuilt.Reused == 0 && Versions().Single().Id == rebuilt.Snapshot?.Id,
                "an orphaned receipt cannot block later backups");
            options.Target = source;
            check(!Execute().Success && !Directory.Exists(Path.Combine(source, FolderName)), "an overlapping destination is rejected before writing");
        }
        finally
        {
            // Only the private tree created by this test. No actual links or user file paths.
            sandbox.Delete(recursive: true);
        }
    }

    private static void CheckMixedIndexes(DirectoryInfo sandbox, BackupIO io, Action<bool, string> check)
    {
        var source = sandbox.CreateSubdirectory("migration-in").FullName;
        var target = sandbox.CreateSubdirectory("migration-out").FullName;
        var options = new BackupOptions { Enabled = true, Sources = [source], Target = target, Keep = 1 };
        var original = Path.Combine(source, "file.txt");
        File.WriteAllText(original, "first");
        var old = RunCore(options, default, null, io).Snapshot!;
        var root = Path.Combine(target, FolderName, WindowsContext.CurrentUserSid());
        var receipts = Path.Combine(io.State, "BackupReceipts");
        var legacy = Directory.CreateDirectory(Path.Combine(receipts, BackupCoordinator.TargetKey(target, legacy: true)));
        var proof = old.Id + ".sha256";
        File.Move(Path.Combine(receipts, BackupCoordinator.TargetKey(target), proof), Path.Combine(legacy.FullName, proof));

        // Another index may still reference the exact same blob through a different path spelling.
        var other = old with { Id = old.Id[..23] + "-" + Guid.NewGuid().ToString("N") };
        var foreign = Path.Combine(root, other.Id + ".json");
        File.WriteAllText(foreign, System.Text.Json.JsonSerializer.Serialize(other));
        File.WriteAllText(original, "changed");
        var report = RunCore(options, default, null, io);
        check(report.Success && report.RetentionPaused && File.Exists(foreign) &&
            File.Exists(Path.Combine(root, old.Files.Single().Blob)) && ListCore(options, io.State).Count == 2,
            "a mixed legacy index preserves shared data until all versions are accounted for");
        File.Delete(foreign);
        var next = RunCore(options, default, null, io);
        check(next.Success && !next.RetentionPaused && next.Reused == 1 &&
            ListCore(options, io.State).Single().Id == next.Snapshot!.Id,
            "normal retention resumes after a mixed vault can be fully verified");
    }

    private static void CheckPublication(DirectoryInfo sandbox, BackupIO io, Action<bool, string> check)
    {
        var source = sandbox.CreateSubdirectory("case").FullName;
        var other = sandbox.CreateSubdirectory("CASE").FullName;
        var target = sandbox.CreateSubdirectory("publication").FullName;
        var options = new BackupOptions { Enabled = true, Sources = [source, other], Target = target, Keep = 1 };
        var a = Path.Combine(source, "a.txt");
        var b = Path.Combine(source, "b.txt");
        File.WriteAllText(a, "one");
        File.WriteAllText(b, "two");
        // On case-insensitive Windows volumes these are two spellings of one
        // test path. On case-sensitive shares they can be independent sources.
        var alias = Path.Combine(other, "a.txt");
        if (!File.Exists(alias)) File.WriteAllText(alias, "one");
        var paths = RunCore(options, default, null, io).Snapshot!;
        check(paths.Files.Any(f => f.OriginalPath == a) && paths.Files.Any(f => f.OriginalPath == alias),
            "case-distinct source paths are both recorded, even when they share content");

        options.Sources = [source];
        var previous = RunCore(options, default, null, io).Snapshot!;
        var vault = Path.Combine(target, FolderName, WindowsContext.CurrentUserSid());
        var unchanged = Path.Combine(vault, previous.Files.Single(f => f.OriginalPath == b).Blob);
        var offline = unchanged + ".offline";
        File.Move(unchanged, offline);
        check(!Available(options, previous, io.State), "missing backup data blocks cleanup despite a valid manifest");
        File.WriteAllText(unchanged, "x");
        check(!Available(options, previous, io.State), "truncated backup data blocks cleanup despite a valid manifest");
        File.Move(offline, unchanged, true);
        File.WriteAllText(a, "new one");
        var lost = RunCore(options, default, null, io with { DuringCopy = _ => File.Move(unchanged, offline) });
        check(!lost.Success && lost.Snapshot == null && ListCore(options, io.State).Single().Id == previous.Id,
            "losing a reused blob during another copy cannot retire the preceding version");
        File.Move(offline, unchanged);
        var changed = RunCore(options, default, null, io with { DuringCopy = _ =>
        {
            File.Move(unchanged, offline);
            File.WriteAllText(unchanged, "bad");
            File.SetLastWriteTimeUtc(unchanged, DateTime.UtcNow.AddDays(-3));
        } });
        check(!changed.Success && changed.Snapshot == null && ListCore(options, io.State).Single().Id == previous.Id,
            "modified metadata triggers another hash check before publishing a reused blob");
        File.Move(offline, unchanged, true);
        File.WriteAllText(b, "new two");
        string? first = null;
        var interrupted = RunCore(options, default, null, io with { DuringCopy = path =>
        {
            first ??= path;
            if (path != first) File.Delete(first);
        } });
        check(!interrupted.Success && interrupted.Snapshot == null && ListCore(options, io.State).Single().Id == previous.Id &&
            Available(options, previous, io.State) && !Directory.EnumerateFiles(vault, "*.part").Any(),
            "losing a newly copied blob leaves the existing complete backup and no partial metadata");
    }
}
