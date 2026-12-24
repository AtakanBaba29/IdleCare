using System.IO;
using IdleCare.Desktop;

internal static class CacheTests
{
    internal static void Run(Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("IdleCare-cache-tests-");
        var cache = root.CreateSubdirectory("DXCache");
        var log = root.CreateSubdirectory("logs");
        var settings = new MaintenanceSettings { DirectXShaderOnbellegiTemizle = true, EkUygulamaOnbellegiTemizle = true };
        var paths = new List<string>();
        string Create(string name, string data = "data")
        {
            var path = Path.Combine(name.EndsWith(".log") ? log.FullName : cache.FullName, name);
            File.WriteAllText(path, data);
            paths.Add(path);
            return path;
        }

        void Running(MaintenanceResult run) =>
            CleanupEngine.CleanAppFolder(cache.FullName, true, true, settings, run, CancellationToken.None);
        void Finish(MaintenanceResult run) => run.Caches.Retry(run, CancellationToken.None, true);
        try
        {
            check(CleanupScope.SkipAppFolder(Path.Combine(root.FullName, "Microsoft", "Windows", "WebCache"), settings)
                && !CleanupScope.SkipAppFolder(Path.Combine(root.FullName, "Example", "WebCache"), settings),
                "Windows web database is never treated as an ordinary cache folder");
            check(WindowsWebCache.IsContent(1, "https://example.org/item")
                && !WindowsWebCache.IsContent(0x100001, "https://example.org/item")
                && !WindowsWebCache.IsContent(0x200001, "https://example.org/item")
                && !WindowsWebCache.IsContent(5, "https://example.org/item")
                && !WindowsWebCache.IsContent(1, "cookie:example") && !WindowsWebCache.IsContent(1, "file:///C:/example"),
                "web cache includes only regular HTTP content and excludes cookies, history, local and pinned items");
            var simulated = WindowsWebCache.Process([("clear", 21), ("later", 42), ("gone", 16), ("error", 12)],
                key => key switch { "clear" => 0, "later" => 5, "gone" => 2, _ => 120 }, CancellationToken.None);
            check(simulated == (1, 21L, 1, 1), "web cache deferrals and errors never inflate freed bytes");
            var optOut = Create("ignore.nvph");
            var optedOut = new MaintenanceResult();
            CleanupEngine.CleanAppFolder(cache.FullName, true, true, new MaintenanceSettings { DirectXShaderOnbellegiTemizle = false },
                optedOut, CancellationToken.None);
            CleanupEngine.CleanAppFolder(cache.FullName, true, true, new MaintenanceSettings { EkUygulamaOnbellegiTemizle = false },
                optedOut, CancellationToken.None);
            check(File.Exists(optOut), "application cache and DirectX preferences still apply while running");
            File.Delete(optOut);
            var reader = Create("shader.nvph");
            var free = Create("unused.cache");
            var db = Create("state.db");
            var index = Create("index");
            var session = Create("Current Session");
            var logFile = Create("current.log");
            var result = new MaintenanceResult();
            using (var shared = File.Open(reader, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                Running(result);
                CleanupEngine.CleanAppFolder(log.FullName, false, true, settings, result, CancellationToken.None);
                Finish(result);
                check(!File.Exists(free) && result.DeletedFiles == 1 && result.ReclaimedBytes == 4, "running app releases independent cache entries");
                check(shared.ReadByte() == 'd' && result.Caches.OnCloseCount == 1 && result.SkippedFiles == 0, "reader continues after Windows accepts shared delete");
                check(File.Exists(db) && File.Exists(index) && File.Exists(session) && File.Exists(logFile), "live database, index, session and logs preserved");
            }
            check(!File.Exists(reader), "shared cache removed on last close without stopping app");
            var locked = Create("held.nvph");
            var late = new MaintenanceResult();
            using (var exclusive = File.Open(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Running(late);
                late.Caches.RecordSummary(late, 0, 0);
                check(late.Caches.PendingCount == 1 && exclusive.CanWrite && late.SkippedFiles == 0, "exclusive lock deferred until next maintenance boundary");
                CleanupEngine.CleanTarget(new("NVIDIA", cache.FullName, DateTime.MinValue) { Cache = true }, late, CancellationToken.None);
                check(late.Caches.PendingCount == 1 && File.Exists(db), "DXCache scanned once across two classifiers");
            }
            Finish(late);
            check(!File.Exists(locked) && late.DeletedFiles == 1 && late.ReclaimedBytes == 4 && late.SkippedFiles == 0
                && late.SummaryLines.Single().Contains("1 dosya"), "later unlock reclaimed and counted once");
            var held = Create("update.cache");
            var stillLocked = new MaintenanceResult();
            using (var writer = File.Open(held, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                Running(stillLocked);
                Finish(stillLocked);
                check(stillLocked.SkippedFiles == 1 && stillLocked.DeletedFiles == 0 && stillLocked.Caches.OnCloseCount == 0, "active writer never removed even with delete sharing");
                writer.WriteByte(12);
            }
            check(File.ReadAllBytes(held)[0] == 12, "writer still usable");
            File.Delete(held);

            var changed = Create("changed.cache");
            var replaced = Create("original.nvph");
            var swap = Create("replacement.tmp");
            var protectedFiles = new MaintenanceResult();
            using (File.Open(changed, FileMode.Open, FileAccess.Write, FileShare.None))
            using (File.Open(replaced, FileMode.Open, FileAccess.Write, FileShare.None))
                Running(protectedFiles);
            check(protectedFiles.Caches.PendingCount == 2, "two time-limited locks in retry queue");
            File.AppendAllText(changed, "changed");
            var lastWrite = File.GetLastWriteTimeUtc(replaced);
            var created = File.GetCreationTimeUtc(replaced);
            File.Move(swap, replaced, true);
            File.SetCreationTimeUtc(replaced, created);
            File.SetLastWriteTimeUtc(replaced, lastWrite);
            bool cancelled = false;
            try { protectedFiles.Caches.Retry(protectedFiles, new CancellationToken(true), true); }
            catch (OperationCanceledException) { cancelled = true; }
            check(cancelled && protectedFiles.Caches.PendingCount == 2, "cancel interrupts retries");
            Finish(protectedFiles);
            check(File.Exists(changed) && File.Exists(replaced) && protectedFiles.DeletedFiles == 0,
                "modified file and replacement with identical lengths and timestamps protected");
        }
        finally
        {
            foreach (var path in paths) File.Delete(path);
            cache.Delete();
            log.Delete();
            root.Delete();
        }
    }
}
