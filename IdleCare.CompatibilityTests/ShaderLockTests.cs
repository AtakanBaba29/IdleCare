using System.IO;
using IdleCare.Desktop;

internal static class ShaderLockTests
{
    internal static void Run(Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("IdleCare-shader-");
        var local = root.CreateSubdirectory("Local");
        var nvidia = local.CreateSubdirectory(@"NVIDIA\DXCache");
        var shader = local.CreateSubdirectory(@"Demo\EBWebView\ShaderCache");
        var files = new[] { "index", "data_0", "data_1", "data_2", "data_3" }
            .Select(name => Path.Combine(shader.FullName, name)).ToArray();
        var settings = new MaintenanceSettings { DirectXShaderOnbellegiTemizle = true, EkUygulamaOnbellegiTemizle = true };
        var gpu = Path.Combine(nvidia.FullName, "0123456789abcdef.nvph");
        var queue = new CacheCleanup.ShaderQueue(root.FullName, local.FullName, Path.Combine(root.FullName, "LocalLow"));
        var queueFile = Path.Combine(root.FullName, CacheCleanup.ShaderQueue.FileName);
        MaintenanceResult RunFolder(DirectoryInfo dir)
        {
            var result = new MaintenanceResult();
            result.Caches.FollowUp = queue;
            CleanupEngine.CleanAppFolder(dir.FullName, true, true, settings, result, CancellationToken.None);
            result.Caches.Retry(result, CancellationToken.None, true);
            return result;
        }
        try
        {
            var explorer = local.CreateSubdirectory(@"Microsoft\Windows\Explorer");
            var thumb = Path.Combine(explorer.FullName, "thumbcache_96.db");
            var onlyThumbs = new MaintenanceSettings { KucukResimOnbellegiTemizle = true, DirectXShaderOnbellegiTemizle = false };
            try
            {
                void Thumbnail(MaintenanceResult result)
                {
                    result.Caches.FollowUp = queue;
                    CleanupEngine.CleanTarget(new("Explorer", explorer.FullName, DateTime.MinValue, ["thumbcache_*.db"]) { Cache = true }, result, default);
                    result.Caches.Retry(result, default, true);
                }
                File.WriteAllText(thumb, "cache");
                using (var gate = File.Open(thumb, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var locked = new MaintenanceResult();
                    Thumbnail(locked);
                    check(locked.SkippedFiles == 0 && locked.ReclaimedBytes == 0 && File.Exists(queueFile),
                        "exclusive thumbnail is queued without claiming space");
                }
                check(queue.Process(onlyThumbs, DateTimeOffset.UtcNow, default).Removed == 1 && !File.Exists(thumb),
                    "thumbnail queue is independent of shader settings");
                File.WriteAllText(thumb, "cache");
                using (var gate = File.Open(thumb, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                {
                    var sharedResult = new MaintenanceResult();
                    Thumbnail(sharedResult);
                    check(sharedResult.Caches.OnCloseCount == 1 && sharedResult.DeletedFiles == 0 && gate.ReadByte() == 'c',
                        "Explorer can keep reading a delete-shared cache until close");
                }
                check(!File.Exists(thumb), "shared thumbnail removed on final close");
            }
            finally
            {
                File.Delete(thumb);
                explorer.Delete(); explorer.Parent!.Delete(); explorer.Parent.Parent!.Delete();
            }
            File.WriteAllText(gpu, "shader");
            File.SetAttributes(gpu, FileAttributes.ReadOnly);
            try
            {
                var cleaned = RunFolder(nvidia);
                check(cleaned.DeletedFiles == 1 && !File.Exists(gpu), "Windows removes disposable read-only NVIDIA shader by handle");
            }
            finally { if (File.Exists(gpu)) File.SetAttributes(gpu, FileAttributes.Normal); }
            File.WriteAllText(gpu, "shader");
            File.SetAttributes(gpu, FileAttributes.ReadOnly);
            try
            {
                using (var open = File.Open(gpu, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var held = RunFolder(nvidia);
                    check(held.SkippedFiles == 0 && held.DeletedFiles == 0 && File.Exists(queueFile),
                        "a shared read-only shader waits for exclusive access");
                }
                check(queue.Process(settings, DateTimeOffset.UtcNow, default).Removed == 1 && !File.Exists(gpu),
                    "read-only shader cleaned after release");
            }
            finally { if (File.Exists(gpu)) File.SetAttributes(gpu, FileAttributes.Normal); }

            foreach (var path in files) File.WriteAllText(path, "data");
            File.SetAttributes(files[2], FileAttributes.ReadOnly);
            try
            {
                using (var open = File.Open(files[4], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var held = RunFolder(shader);
                    check(held.SkippedFiles == 0 && files.All(File.Exists) && File.Exists(queueFile),
                        "a read-only WebView group waits intact while one block is shared");
                }
                check(queue.Process(settings, DateTimeOffset.UtcNow, default).Removed == 5 && files.All(f => !File.Exists(f)),
                    "read-only WebView group reclaimed as a set after release");
            }
            finally { if (File.Exists(files[2])) File.SetAttributes(files[2], FileAttributes.Normal); }

            File.WriteAllText(gpu, "shader");
            using (var shared = File.Open(gpu, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                var r = RunFolder(nvidia);
                check(r.Caches.OnCloseCount == 1 && r.SkippedFiles == 0 && r.ReclaimedBytes == 0 && shared.ReadByte() == 's',
                    "shared NVIDIA shader remains readable and is not counted as reclaimed");
            }
            check(!File.Exists(gpu), "shared writable shader released on last close");
            foreach (var path in files) File.WriteAllText(path, "data");
            using (var gate = File.Open(files[4], FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var r = RunFolder(shader);
                check(r.DeletedFiles == 0 && files.All(File.Exists) && r.Caches.OnCloseCount == 0,
                    "one exclusive WebView shader lock preserves the whole set");
                check(File.Exists(queueFile) && r.SkippedFiles == 0 && r.SummaryLines.Any(s => s.Contains("yeniden denenecek")),
                    "deferred shader group is not misreported as five failures");
            }
            var after = queue.Process(settings, DateTimeOffset.UtcNow, CancellationToken.None);
            check(after.Removed == 5 && !File.Exists(queueFile) && files.All(f => !File.Exists(f)),
                "exclusive WebView shader group reclaimed after maintenance");
            foreach (var path in files) File.WriteAllText(path, "data");
            var handles = files.Select(file => File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete)).ToArray();
            try
            {
                var r = RunFolder(shader);
                check(r.Caches.OnCloseCount == 5 && r.DeletedFiles == 0 && r.ReclaimedBytes == 0 && handles.All(h => h.ReadByte() == 'd'),
                    "WebView shader set stays readable while deletion awaits handle close");
            }
            finally { foreach (var handle in handles) handle.Dispose(); }
            check(files.All(path => !File.Exists(path)), "all five WebView shader files removed after close");
            foreach (var path in files) File.WriteAllText(path, "data");
            using (var mapped = File.Open(files[4], FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            using (var map = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(mapped, null, 0,
                System.IO.MemoryMappedFiles.MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, true))
            using (var view = map.CreateViewAccessor())
            {
                var r = RunFolder(shader);
                check(view.ReadByte(0) == 'd' && r.SkippedFiles == 0 && r.DeletedFiles == 0
                    && (r.Caches.OnCloseCount == 5 || (File.Exists(queueFile) && files.All(File.Exists))),
                    "mapped shader blocks are deferred together: " + string.Join(", ", r.SkipDetails));
            }
            queue.Process(settings, DateTimeOffset.UtcNow, CancellationToken.None);
            check(files.All(f => !File.Exists(f)), "mapped shader reclaimed only after Windows releases its view");
            foreach (var path in files) File.WriteAllText(path, "data");
            using (File.Open(files[3], FileMode.Open, FileAccess.ReadWrite, FileShare.None)) RunFolder(shader);
            File.AppendAllText(files[2], "edit");
            queue.Process(settings, DateTimeOffset.UtcNow, CancellationToken.None);
            check(files.All(File.Exists) && !File.Exists(queueFile), "a changed block invalidates the entire queued shader set");
            foreach (var path in files) File.Delete(path);
            File.WriteAllText(files[0], "index");
            var partial = RunFolder(shader);
            check(partial.DeletedFiles == 0 && File.Exists(files[0]), "unrecognized WebView layout is left alone");
            File.Delete(files[0]);
            File.WriteAllText(gpu, "shader");
            using (var locked = File.Open(gpu, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var r = RunFolder(nvidia);
                var written = File.GetLastWriteTimeUtc(queueFile);
                var waiting = queue.Process(settings, DateTimeOffset.UtcNow, CancellationToken.None);
                check(waiting.Remaining == 1 && r.SkippedFiles == 0 && r.DeletedFiles == 0 && locked.ReadByte() == 's'
                    && File.GetLastWriteTimeUtc(queueFile) == written, "exclusive NVIDIA lock retained without rewriting queue");
                check(!File.ReadAllText(queueFile).Contains(root.FullName.Split('\\').Last()), "queue omits absolute profile paths");
            }
            var reopened = new CacheCleanup.ShaderQueue(root.FullName, local.FullName, Path.Combine(root.FullName, "LocalLow"));
            check(reopened.Process(settings, DateTimeOffset.UtcNow, CancellationToken.None).Removed == 1
                && !File.Exists(gpu) && !File.Exists(queueFile), "new monitor instance resumes an unlocked NVIDIA shader exactly once");
            void QueueOne()
            {
                File.WriteAllText(gpu, "shader");
                using (File.Open(gpu, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) RunFolder(nvidia);
            }
            QueueOne();
            File.AppendAllText(gpu, "new");
            queue.Process(settings, DateTimeOffset.UtcNow, CancellationToken.None);
            check(File.Exists(gpu) && !File.Exists(queueFile), "changed shader never deleted later");
            QueueOne();
            settings.DirectXShaderOnbellegiTemizle = false;
            queue.Process(settings, DateTimeOffset.UtcNow, CancellationToken.None);
            check(File.Exists(gpu) && !File.Exists(queueFile), "shader setting turned off cancels deferred cleanup");
            settings.DirectXShaderOnbellegiTemizle = true;
            QueueOne();
            queue.Process(settings, DateTimeOffset.UtcNow.AddDays(2), CancellationToken.None);
            check(File.Exists(gpu) && !File.Exists(queueFile), "expired shader queue discarded");
            QueueOne();
            var cancelled = false;
            try { queue.Process(settings, DateTimeOffset.UtcNow, new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            check(cancelled && File.Exists(gpu) && File.Exists(queueFile), "cancel stops deferred cleanup");
            File.WriteAllText(queueFile, "{bad");
            queue.Process(settings, DateTimeOffset.UtcNow, CancellationToken.None);
            check(File.Exists(gpu) && !File.Exists(queueFile), "corrupt shader queue cannot delete files");
            var ticks = 10000L;
            var normal = TimeSpan.FromHours(3);
            int calls = 0;
            CacheCleanup.ShaderQueue.Sweep Background()
            {
                calls++;
                return queue.Process(settings, DateTimeOffset.UtcNow, CancellationToken.None);
            }
            queue.Refresh(ticks);
            check(queue.Poll(ticks, normal, Background) == normal && calls == 0, "empty queue never shortens monitor sleep");
            QueueOne();
            using (File.Open(gpu, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                queue.Refresh(ticks);
                var next = queue.Poll(ticks, normal, Background);
                check(calls == 1 && next == TimeSpan.FromMinutes(1), "monitor tries the queue once on discovery");
                queue.Refresh(ticks + 1);
                check(queue.Poll(ticks + 1, normal, Background) < next && calls == 1, "unrelated wake does not rescan locks");
                check(queue.Poll(ticks + 60000, normal, Background) == TimeSpan.FromMinutes(5) && calls == 2,
                    "locked queue backs off without constant retries");
            }
            check(queue.Poll(ticks + 360000, normal, Background) == normal && calls == 3 && !File.Exists(gpu),
                "monitor reclaims unlocked shader and restores normal wait");
            QueueOne();
            var original = File.ReadAllText(queueFile);
            File.WriteAllText(queueFile, original.Replace("NVIDIA", "..", StringComparison.Ordinal));
            queue.Process(settings, DateTimeOffset.UtcNow, CancellationToken.None);
            check(File.Exists(gpu) && !File.Exists(queueFile), "relative paths outside shader scopes are rejected");
            QueueOne();
            var swapped = Path.Combine(nvidia.FullName, "new.tmp");
            File.WriteAllText(swapped, "shader");
            var lastWrite = File.GetLastWriteTimeUtc(gpu);
            var creation = File.GetCreationTimeUtc(gpu);
            File.Move(swapped, gpu, true);
            File.SetCreationTimeUtc(gpu, creation);
            File.SetLastWriteTimeUtc(gpu, lastWrite);
            queue.Process(settings, DateTimeOffset.UtcNow, CancellationToken.None);
            check(File.Exists(gpu) && !File.Exists(queueFile), "queued deletion verifies file identity even when size and times match");
            var low = root.CreateSubdirectory(@"LocalLow\NVIDIA\DXCache");
            var shaderLow = Path.Combine(low.FullName, "abcdef1234567890.nvph");
            try
            {
                File.WriteAllText(shaderLow, "data");
                using (File.Open(shaderLow, FileMode.Open, FileAccess.Write, FileShare.None))
                    RunFolder(low);
                check(File.Exists(queueFile), "LocalLow NVIDIA lock recognized");
                settings.EkUygulamaOnbellegiTemizle = false;
                queue.Process(settings, DateTimeOffset.UtcNow, CancellationToken.None);
                check(File.Exists(shaderLow) && !File.Exists(queueFile), "LocalLow cleanup respects the app cache setting");
                settings.EkUygulamaOnbellegiTemizle = true;
                using (File.Open(shaderLow, FileMode.Open, FileAccess.Write, FileShare.None))
                    RunFolder(low);
                check(queue.Process(settings, DateTimeOffset.UtcNow, CancellationToken.None).Removed == 1
                    && !File.Exists(shaderLow), "LocalLow locked shader removed after release");

                QueueOne();
                File.WriteAllText(shaderLow, "second");
                using (File.Open(shaderLow, FileMode.Open, FileAccess.Write, FileShare.None))
                    RunFolder(low);
                var both = reopened.Process(settings, DateTimeOffset.UtcNow, CancellationToken.None);
                check(both.Removed == 2 && !File.Exists(gpu) && !File.Exists(shaderLow),
                    "adding a different shader in another run preserves pending cleanup");

                var now = DateTimeOffset.UtcNow;
                void AgeLegacyQueue()
                {
                    var oldBatch = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(queueFile))!;
                    oldBatch["Created"] = now.AddHours(-23);
                    foreach (var item in oldBatch["Tickets"]!.AsArray()) item!.AsObject().Remove("QueuedAt");
                    File.WriteAllText(queueFile, oldBatch.ToJsonString());
                }
                QueueOne();
                AgeLegacyQueue();
                File.WriteAllText(shaderLow, "newer");
                using (File.Open(shaderLow, FileMode.Open, FileAccess.Write, FileShare.None))
                    RunFolder(low);
                var aged = reopened.Process(settings, now.AddHours(2), CancellationToken.None);
                check(aged.Removed == 1 && File.Exists(gpu) && !File.Exists(shaderLow) && !File.Exists(queueFile),
                    "each pending shader expires independently including entries from older versions");
                using (File.Open(gpu, FileMode.Open, FileAccess.Write, FileShare.None))
                    RunFolder(nvidia);
                AgeLegacyQueue();
                using (File.Open(gpu, FileMode.Open, FileAccess.Write, FileShare.None))
                    RunFolder(nvidia);
                var duplicate = reopened.Process(settings, now.AddHours(2), CancellationToken.None);
                check(duplicate.Removed == 0 && File.Exists(gpu) && !File.Exists(queueFile),
                    "seeing the same locked shader twice cannot extend its retry deadline");
            }
            finally
            {
                File.Delete(shaderLow);
                low.Delete(); low.Parent!.Delete(); low.Parent.Parent!.Delete();
            }
            foreach (var language in new[] { "en-US", "ru-RU" })
                check(!UiTranslations.Translate("Kilitli önbellek, izleyici çalışırken yeniden denenecek (8)", language)
                    .Contains("Kilitli"), "deferred shader message localized " + language);
        }
        finally
        {
            foreach (var file in files.Append(gpu).Append(queueFile)) File.Delete(file);
            shader.Delete(); shader.Parent!.Delete(); shader.Parent.Parent!.Delete();
            nvidia.Delete(); nvidia.Parent!.Delete(); local.Delete(); root.Delete();
        }
    }
}
