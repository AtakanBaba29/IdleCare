using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.VisualBasic.FileIO;

namespace IdleCare.Desktop;

internal static class CleanupEngine
{
    internal sealed record Target(string Label, string Path, DateTime Before, string[]? Patterns = null)
    {
        internal MaintenanceSettings? AppCachePolicy { get; init; }
        internal bool Cache { get; init; }
        internal bool Adaptive { get; init; }
        internal bool Running { get; init; }
        internal Func<bool>? BrowserEligible { get; init; }
    }
    private sealed record Browser(string Process, string Label, string ProfileRoot, string Mode);

    private static readonly string[] BrowserCacheNames = ["Cache", "Code Cache", "GPUCache", "Media Cache", "ShaderCache", "GrShaderCache", "DawnCache"];
    private static readonly string[] AppCacheNames = ["cache", "code cache", "gpu cache", "gpucache", "shadercache", "grshadercache", "dawncache", "media cache", "media_cache", "httpcache", "webcache", "cache2", "cache_data", "thumbnails", "dxcache", "glcache", "nv_cache"];
    private static readonly string[] AppLogNames = ["logs", "log"];
    private static Browser[] Browsers(string local) =>
    [
        new("chrome", "Chrome", Path.Combine(local, "Google", "Chrome", "User Data"), "Chromium"),
        new("msedge", "Edge", Path.Combine(local, "Microsoft", "Edge", "User Data"), "Chromium"),
        new("brave", "Brave", Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"), "Chromium"),
        new("brave", "Brave Beta", Path.Combine(local, "BraveSoftware", "Brave-Browser-Beta", "User Data"), "Chromium"),
        new("brave", "Brave Nightly", Path.Combine(local, "BraveSoftware", "Brave-Browser-Nightly", "User Data"), "Chromium"),
        new("opera", "Opera", Path.Combine(local, "Opera Software", "Opera Stable"), "Opera"),
        new("opera", "Opera GX", Path.Combine(local, "Opera Software", "Opera GX Stable"), "Opera"),
        new("firefox", "Firefox", Path.Combine(local, "Mozilla", "Firefox", "Profiles"), "Firefox")
    ];
    private static readonly Browser[] ChromiumBrowsers =
        Browsers(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))[..3];

    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();

    public static MaintenanceResult Run(MaintenanceSettings settings, CancellationToken cancellationToken, Action<MaintenanceProgress>? progress, bool manual, MaintenanceResult result)
    {
        result.LastHeavyMaintenanceAt = settings.LastHeavyMaintenanceAt;
        var heavyDue = MaintenancePlan.HeavyDue(settings, manual, DateTimeOffset.Now, settings.LastHeavyMaintenanceAt);

        var stages = new Dictionary<string, Action>();
        void Stage(string name, string label, string info, Action action)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!MaintenancePlan.Includes(name, settings, heavyDue)) return;
            stages.Add(name, () => RunStage(progress, result, name, label, info, action));
        }

        cancellationToken.ThrowIfCancellationRequested();
        result.StageOrder = result.Cycle?.InitialOrder() ?? [];
        var resuming = result.Cycle?.Resuming == true;
        ReportProgress(progress, result, "GeriYukleme", resuming ? "Bakım planı doğrulanıyor" : "Geri yükleme noktası",
            resuming ? "Geri yükleme noktası ve güncellemeler denetleniyor." :
            settings.GeriYuklemeNoktasi ? "Bakım öncesi sistem geri yükleme noktası oluşturuluyor." : "Geri yükleme noktası ayarlardan kapalı; adım atlanıyor.");
        if (settings.GeriYuklemeNoktasi && result.Cycle?.ReuseRestorePoint(result) != true
            && !SystemMaintenanceSteps.CreateRestorePoint(result, cancellationToken))
        {
            if (!result.SafetyStopped) result.StopForRestore(result.RestoreMessage);
            return result;
        }
        result.CompleteStep("GeriYukleme", 0);
        if (!result.SummaryLines.Any(line => line.StartsWith("GeriYukleme|", StringComparison.Ordinal)))
        {
            var restorePointSummary = settings.GeriYuklemeNoktasi
                ? "Bakım öncesi sistem geri yükleme noktası oluşturuldu."
                : "Geri yükleme noktası ayarlardan kapalıydı; adım atlandı.";
            result.Details.Add(settings.GeriYuklemeNoktasi ? restorePointSummary : "Geri yükleme noktası oluşturma ayarlardan kapalı.");
            result.SummaryLines.Add("GeriYukleme|S|" + restorePointSummary);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var backup = new BackupGuard(settings.Backup);
        Stage("DosyaYedegi", "Dosya yedeği", "Dosyalar taranıyor ve yedek hedefi denetleniyor.", () =>
        {
            long last = 0;
            var report = BackupCoordinator.Run(settings.Backup, cancellationToken, p =>
            {
                var now = Environment.TickCount64;
                if (now - last < 1500 && p.Processed != p.Total) return;
                last = now;
                ReportProgress(progress, result, "DosyaYedegi", "Dosya yedeği",
                    $"{p.Processed:N0}/{p.Total:N0} · {MaintenanceResult.FormatBytes(p.BytesCopied)}");
            });
            var note = report.Success ? BackupCoordinator.VerifiedNote : BackupCoordinator.FailedNote;
            result.SummaryLines.Add($"DosyaYedegi|{(report.Success ? "S" : "W")}|{note}");
            result.Details.Add(UiTranslations.Translate(note, settings.Language));
            if (report.RetentionPaused)
            {
                result.SummaryLines.Add("DosyaYedegi|W|" + BackupCoordinator.RetentionNote);
                result.Details.Add(UiTranslations.Translate(BackupCoordinator.RetentionNote, settings.Language));
            }
            if (!report.Success)
                result.Details.Add(string.Format(UiTranslations.Translate("Yedeklenemeyen {0}   ·   Yalnızca bulutta {1:N0}", settings.Language),
                    report.FailedFileCount?.ToString("N0") ?? "—", report.Cloud.Count));
            backup.Accept(report);
        });
        var gameMode = SystemMaintenanceSteps.EnsureGameMode(settings);
        if (gameMode is not null)
        {
            result.Details.Add(gameMode);
            result.SummaryLines.Add("Sistem|" + (gameMode.Contains("açılamadı", StringComparison.OrdinalIgnoreCase) ? "W" : "S") + "|" + gameMode);
        }

        Stage("Temp", "Geçici dosyalar", "Geçici dosyalar, tarayıcı önbellekleri ve kullanım izleri temizleniyor.", () =>
        {
            if (settings.AkilliOnbellek && (settings.EkUygulamaOnbellegiTemizle || settings.DirectXShaderOnbellegiTemizle
                || settings.TarayiciOnbellegiTemizle || settings.KucukResimOnbellegiTemizle))
                result.AdaptiveCache = CachePolicy.Load(IdleCarePaths.UserStateDirectory, manual, DateTimeOffset.UtcNow);
            int previousCount = result.DeletedFiles;
            long previousBytes = result.ReclaimedBytes;
            var tempLimit = DateTime.Now.AddDays(-settings.TempEskiGun);
            foreach (var target in BuildTargets(settings, tempLimit))
            {
                cancellationToken.ThrowIfCancellationRequested();
                CleanTarget(target, result, cancellationToken);
            }
            if (settings.TarayiciOnbellegiTemizle)
                CleanBrowserCaches(result, cancellationToken, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), IsProcessRunning);
            if (settings.TarayiciGecmisiniTemizle) CleanBrowserHistory(result, cancellationToken);
            if (settings.TarayiciOturumlariniTemizle) CleanBrowserSessions(result, cancellationToken);
            if (settings.EkUygulamaOnbellegiTemizle)
            {
                CleanDiscoveredAppCaches(settings, result, cancellationToken);
                // A shared WinINet cache has no reliable signed-in profile boundary.
            }
            if (settings.SonKullanilanlariTemizle)
                CleanTarget(new("Windows Son Kullanılanlar", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Recent"), DateTime.MinValue), result, cancellationToken);
            if (settings.GeriDonusumGun > 0)
            {
                if (backup.AllowsCleanup(downloads: false, cancellationToken)) CleanRecycleBin(settings.GeriDonusumGun, result, cancellationToken);
                else result.SummaryLines.Add(result.Cycle?.DownloadsChanged == true
                    ? "Temp|W|Önceki oturumun yedeği korundu. Geri Dönüşüm Kutusu temizlenmedi."
                    : "Temp|W|Dosya yedeği doğrulanamadı. Geri Dönüşüm Kutusu temizlenmedi.");
            }
            if (settings.PanoGecmisiniTemizle) ClearClipboard(result);
            result.Caches.RecordSummary(result, result.DeletedFiles - previousCount, result.ReclaimedBytes - previousBytes);
            if (settings.DirectXShaderOnbellegiTemizle || settings.KucukResimOnbellegiTemizle)
                result.Caches.FollowUp = CacheCleanup.ShaderQueue.ForUser();
            if (result.DeferredCaches > 0)
                result.SummaryLines.Add($"Temp|I|Akıllı temizlikte ertelenen klasörler: {result.DeferredCaches}");
            cancellationToken.ThrowIfCancellationRequested();
        });

        Stage("Indirilenler", "İndirilenler temizliği", "İndirilenler klasöründeki eski dosyalar temizleniyor.", () =>
        {
            var downloads = IdleCarePaths.DownloadsDirectory;
            if (!Directory.Exists(downloads) || !CleanupScope.CanScan(downloads, downloadStage: true))
            {
                const string message = "İndirilenler klasörü açılamadı veya güvenli bir temizleme konumu değil. İşlem atlandı.";
                result.Details.Add(message);
                result.SummaryLines.Add("Indirilenler|W|" + message);
                return;
            }
            var previousSkips = result.SkippedFiles;
            if (!CleanDownloads(settings, downloads, result, cancellationToken, backup))
            {
                result.SummaryLines.Add(result.Cycle?.DownloadsChanged == true
                    ? "Indirilenler|W|Önceki oturumun yedeği korundu. Kalan indirmeler temizlenmedi."
                    : "Indirilenler|W|İndirilenler için doğrulanmış yedek yok. Temizlik atlandı.");
                return;
            }
            result.SummaryLines.Add(result.SkippedFiles > previousSkips
                ? "Indirilenler|W|Bazı indirmeler temizlenemedi. Ayrıntılar raporda."
                : "Indirilenler|S|İndirilenler temizliği ayarlara göre tamamlandı.");
        });

        Stage("Onbellek", "Önbellekler (DNS/Store)", "DNS, Microsoft Store ve Teslim İyileştirme önbellekleri temizleniyor.", () =>
        {
            var operationCount = 0;
            var succeeded = true;
            if (settings.DnsOnbellegiTemizle)
            {
                operationCount++;
                succeeded &= FlushDns(result, cancellationToken);
            }
            if (settings.StoreOnbellegiTemizle)
            {
                operationCount++;
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                succeeded &= CleanTarget(new("Microsoft Store LocalCache", Path.Combine(local, "Packages", "Microsoft.WindowsStore_8wekyb3d8bbwe", "LocalCache"), DateTime.MinValue), result, cancellationToken);
            }
            if (settings.TeslimOptimizasyonuTemizle)
            {
                operationCount++;
                succeeded &= ClearDeliveryOptimization(result, cancellationToken);
            }
            var cacheSummary = operationCount == 0
                ? "DNS, Store ve Teslim İyileştirme temizliği ayarlardan kapalı."
                : succeeded
                    ? "Önbellek işlemleri tamamlandı veya başlatıldı."
                    : "Bir veya daha fazla önbellek işlemi tamamlanamadı; ayrıntılara bakın.";
            result.SummaryLines.Add($"Onbellek|{(succeeded ? "S" : "W")}|{cacheSummary}");
        });

        Stage("Disk", "Disk ve sistem sağlığı", "Disk alanı, çalışma süresi ve yeniden başlatma durumu kontrol ediliyor.",
            () => SystemMaintenanceSteps.CheckDiskAndSystem(result));
        Stage("Olaylar", "Olay günlüğü taraması", "Windows Sistem olay günlüğü son 24 saat için taranıyor.",
            () => SystemMaintenanceSteps.ScanSystemEvents(settings, result, cancellationToken));
        Stage("WinUpdate", "Windows güncellemeleri", "Windows Update güncellemeleri denetleniyor.",
            () => SystemMaintenanceSteps.UpdateWindows(settings, result, cancellationToken, message => ReportProgress(progress, result, "WinUpdate", "Windows güncellemeleri", message)));
        Stage("Suruculer", "Sürücü güncellemeleri", "Windows Update sürücü kataloğu denetleniyor.",
            () => SystemMaintenanceSteps.UpdateDrivers(settings, result, cancellationToken, message => ReportProgress(progress, result, "Suruculer", "Sürücü güncellemeleri", message)));
        Stage("Uygulamalar", "Uygulama güncellemeleri", "Seçili uygulamaların güncellemeleri denetleniyor.",
            () => SystemMaintenanceSteps.UpdateApplications(settings, result, cancellationToken, message => ReportProgress(progress, result, "Uygulamalar", "Uygulama güncellemeleri", message)));
        Stage("Kullanilmayanlar", "Kullanılmayan uygulamalar", "Uzun süredir kullanılmayan uygulamalar için Windows kullanım kayıtları denetleniyor.",
            () => SystemMaintenanceSteps.CheckUnusedApplications(settings, result, cancellationToken));
        Stage("DefenderGuncelle", "Defender tanımları", "Microsoft Defender güvenlik tanımları güncelleniyor.",
            () => SystemMaintenanceSteps.UpdateDefender(settings, result, cancellationToken));
        Stage("DefenderTarama", "Defender hızlı tarama", "Microsoft Defender hızlı taraması başlatılıyor.",
            () => SystemMaintenanceSteps.RunDefenderQuickScan(result, cancellationToken));

        Stage("Ram", "RAM temizliği", "Seçili bellek işlemleri yürütülüyor.",
            () => MemoryCleanup.Run(settings, result, cancellationToken));

        if (heavyDue)
        {
            Stage("AgirIsler", "Bileşen temizliği (DISM)", "DISM bileşen deposu taranıyor ve ayarlara göre temizleniyor.",
                () =>
                {
                    if (SystemMaintenanceSteps.RunHeavyCleanup(settings, result, cancellationToken))
                        result.LastHeavyMaintenanceAt = DateTimeOffset.Now;
                });
        }

        var order = result.Cycle?.Prepare(settings, result, stages.Keys.ToArray(), cancellationToken) ?? stages.Keys.ToArray();
        // Publish the actual queue for both run modes. A disabled restore point is only a bookkeeping entry.
        if (result.Cycle is null)
            result.StageOrder = settings.GeriYuklemeNoktasi ? ["GeriYukleme", .. order] : order;
        else if (!settings.GeriYuklemeNoktasi && result.StageOrder is ["GeriYukleme", ..])
            result.StageOrder = result.StageOrder[1..];
        return ExecuteStages(order, stages, result, cancellationToken);
    }

    internal static MaintenanceResult ExecuteStages(IReadOnlyCollection<string> order, IReadOnlyDictionary<string, Action> stages,
        MaintenanceResult result, CancellationToken cancellationToken)
    {
        foreach (var name in order)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stages[name]();
            result.Caches.Retry(result, cancellationToken, final: false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        result.Caches.Retry(result, cancellationToken, final: true);
        foreach (var message in result.SkipDetails)
            result.SummaryLines.Add("AtlananDosyalar|I|" + message);
        if (result.Details.Count == 0 && result.SkippedFiles == 0) result.Details.Add("Seçili ayarlara göre temizlenecek uygun dosya bulunamadı.");
        cancellationToken.ThrowIfCancellationRequested();
        if (result.AdaptiveCache is { } cache && result.CompletedSteps.Contains("Temp")
            && order.All(result.CompletedSteps.Contains) && result.Outcome is "Completed" or "Warnings" or "RestartRequired")
            cache.Save();
        return result;
    }

    private static void ReportProgress(Action<MaintenanceProgress>? progress, MaintenanceResult result, string stepName, string stepLabel, string info)
        => progress?.Invoke(new(stepName, stepLabel, info, stepName == "GeriYukleme" && result.Cycle?.Resuming == true
            ? result.StageOrder[..^1] : result.CompletedSteps.ToArray())
        {
            Apps = stepName == "Uygulamalar" ? result.AppBatch?.Snapshot : null,
            StageOrder = result.StageOrder,
            MeasuredSteps = result.MeasuredSteps,
            ValidatingPlan = stepName == "GeriYukleme" && result.Cycle?.Resuming == true,
            WindowsUpdate = stepName is "WinUpdate" or "Suruculer" ? result.WindowsUpdate : null,
            UpdateSummary = result.SummaryLines.Where(line =>
                line.StartsWith("DosyaYedegi|", StringComparison.Ordinal) ||
                line.StartsWith("WinUpdate|", StringComparison.Ordinal) || line.StartsWith("Suruculer|", StringComparison.Ordinal)
                || line.StartsWith("Uygulamalar|", StringComparison.Ordinal)).ToArray()
        });

    private static void RunStage(Action<MaintenanceProgress>? progress, MaintenanceResult result, string stepName, string label, string info, Action action)
    {
        ReportProgress(progress, result, stepName, label, info);
        var summaryStart = result.SummaryLines.Count;
        var completed = false;
        try
        {
            action();
            completed = true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            result.Details.Add($"{label} adımı tamamlanamadı: {exception.Message}");
            result.SummaryLines.Add($"{stepName}|W|{label} adımı tamamlanamadı; ayrıntılara bakın.");
        }
        if (completed) result.CompleteStep(stepName, summaryStart);
    }

    internal static IEnumerable<Target> BuildTargets(MaintenanceSettings settings, DateTime tempLimit)
    {
        if (settings.ClearTemporaryFiles)
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Target[] tempFolders = [
                new("Kullanıcı geçici dosyaları", Path.GetTempPath(), tempLimit),
                new("Windows geçici dosyaları", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"), tempLimit),
                new("Uygulama geçici dosyaları", Path.Combine(local, "Temp"), tempLimit)
            ];
            foreach (var target in tempFolders.DistinctBy(target => Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.Path)), StringComparer.OrdinalIgnoreCase))
                yield return target;
            yield return new("Çökme dökümleri", Path.Combine(local, "CrashDumps"), tempLimit);
            var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            yield return new("Windows hata raporları (arşiv)", Path.Combine(common, "Microsoft", "Windows", "WER", "ReportArchive"), tempLimit);
            yield return new("Windows hata raporları (kuyruk)", Path.Combine(common, "Microsoft", "Windows", "WER", "ReportQueue"), tempLimit);
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (settings.KucukResimOnbellegiTemizle)
            yield return new("Küçük resim ve simge önbellekleri", Path.Combine(localAppData, "Microsoft", "Windows", "Explorer"), DateTime.MinValue, ["thumbcache_*.db", "iconcache_*.db"]) { Cache = true };
        if (settings.DirectXShaderOnbellegiTemizle)
        {
            yield return new("DirectX shader önbelleği", Path.Combine(localAppData, "D3DSCache"), DateTime.MinValue) { Cache = true };
            yield return new("NVIDIA DXCache", Path.Combine(localAppData, "NVIDIA", "DXCache"), DateTime.MinValue) { Cache = true };
            yield return new("NVIDIA GLCache", Path.Combine(localAppData, "NVIDIA", "GLCache"), DateTime.MinValue) { Cache = true };
            yield return new("AMD shader önbelleği", Path.Combine(localAppData, "AMD", "DxCache"), DateTime.MinValue) { Cache = true };
        }
        if (settings.WindowsGunlukleriniTemizle)
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            yield return new("Eski Windows CBS günlükleri", Path.Combine(windows, "Logs", "CBS"), tempLimit);
            yield return new("Eski Windows DISM günlükleri", Path.Combine(windows, "Logs", "DISM"), tempLimit);
            yield return new("Eski Windows tanılama kayıtları", Path.Combine(common, "Microsoft", "Diagnosis", "ETLLogs"), tempLimit);
        }
    }

    internal static bool CleanTarget(Target target, MaintenanceResult result, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(target.Path)) return true;
        if (target.Cache && !result.Caches.Visit(target.Path)) return true;
        if (!CleanupScope.CanScan(target.Path))
        {
            result.Details.Add($"{target.Label}: bağlantılı veya korunan klasör atlandı.");
            return false;
        }
        var policy = target.Cache || target.Adaptive ? result.AdaptiveCache : null;
        if (policy?.ShouldDefer(target.Path) == true)
        {
            result.DeferredCaches++;
            result.Details.Add($"{target.Label} · Hızla geri oluştuğu için otomatik temizlik ertelendi.");
            return true;
        }
        var count = 0;
        long bytes = 0;
        var incomplete = false;
        var skippedBefore = result.SkippedFiles;
        void Incomplete() => incomplete = true;
        var files = target.Patterns is null ? SafeFiles(target.Path, target.AppCachePolicy, Incomplete)
            : SafeTopLevelFiles(target.Path, Incomplete).Where(file => target.Patterns.Any(pattern => Matches(file, pattern)));
        var locked = new List<(string Path, long Size, DateTime Modified)>();
        void TryClean(string path, long? expectedSize = null, DateTime? expectedTime = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(path);
                if (!CleanupScope.IsCandidate(info, target.Before))
                {
                    if (expectedSize.HasValue) incomplete = true;
                    return;
                }
                if (target.Cache)
                {
                    var oldCount = result.DeletedFiles;
                    var oldBytes = result.ReclaimedBytes;
                    result.Caches.Clean(target.Label, info, target.Running, result, target.BrowserEligible);
                    if (result.DeletedFiles == oldCount) incomplete = true;
                    bytes += result.ReclaimedBytes - oldBytes;
                    count += result.DeletedFiles - oldCount;
                    return;
                }
                var size = info.Length;
                var modified = info.LastWriteTimeUtc;
                // Never retry a file replaced or modified by its owner in the meantime.
                if (expectedSize.HasValue && (expectedSize != size || expectedTime != modified
                    || !CleanupScope.CanScan(info.DirectoryName!)))
                {
                    incomplete = true;
                    return;
                }
                try { info.Delete(); }
                catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 && !expectedSize.HasValue
                    && locked.Count < 256 && result.SharingRetryBatches < 8)
                {
                    locked.Add((path, size, modified));
                    return;
                }
                result.DeletedFiles++;
                result.ReclaimedBytes += size;
                bytes += size;
                count++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { result.SkipFile(target.Label, ex); }
        }
        if (target.Cache && CacheCleanup.WebViewShaderFolder(target.Path))
        {
            // Chromium block files belong to a single index. Never delete them individually.
            var oldCount = result.DeletedFiles;
            var oldBytes = result.ReclaimedBytes;
            result.Caches.CleanWebView(target.Label, target.Path, result);
            count = result.DeletedFiles - oldCount;
            bytes = result.ReclaimedBytes - oldBytes;
            incomplete = count == 0;
        }
        else
        {
            var nextCheck = Environment.TickCount64 + 250;
            foreach (var path in files)
            {
                if (target.BrowserEligible is { } eligible && Environment.TickCount64 >= nextCheck)
                {
                    if (!eligible()) { incomplete = true; break; }
                    nextCheck = Environment.TickCount64 + 250;
                }
                TryClean(path);
            }
        }
        if (locked.Count > 0)
        {
            result.SharingRetryBatches++;
            if (cancellationToken.WaitHandle.WaitOne(150)) cancellationToken.ThrowIfCancellationRequested();
            foreach (var file in locked) TryClean(file.Path, file.Size, file.Modified);
        }
        if (count > 0)
        {
            result.Details.Add($"{target.Label}: {count:N0} dosya, {MaintenanceResult.FormatBytes(bytes)}");
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (policy != null && !incomplete && result.SkippedFiles == skippedBefore)
            policy.Record(target.Path, bytes);
        return result.SkippedFiles == skippedBefore;
    }

    internal static void CleanBrowserCaches(MaintenanceResult result, CancellationToken token,
        string local, string roaming, Func<string, bool> running)
    {
        if (!Path.IsPathFullyQualified(local) || !Path.IsPathFullyQualified(roaming)) return;
        foreach (var browser in Browsers(local))
        {
            token.ThrowIfCancellationRequested();
            var root = browser.ProfileRoot;
            var stateRoot = browser.Mode == "Chromium" ? root : Path.Combine(roaming, Path.GetRelativePath(local, root));
            var cacheRoots = browser.Mode == "Opera" ? new[] { root, stateRoot } : [root];
            if (!cacheRoots.Any(Directory.Exists)) continue;
            if (running(browser.Process))
            {
                result.Details.Add($"{browser.Label} önbelleği: tarayıcı açık olduğu için atlandı.");
                continue;
            }
            var before = result.DeletedFiles;
            var bytesBefore = result.ReclaimedBytes;
            var protectedProfiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cacheRoot in cacheRoots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!CleanupScope.CanScan(cacheRoot)) continue;
                var profiles = SafeDirectories(cacheRoot).Where(p => browser.Mode == "Firefox" ||
                    Path.GetFileName(p) is "Default" or "Guest Profile" ||
                    Path.GetFileName(p).StartsWith("Profile ", StringComparison.OrdinalIgnoreCase));
                if (browser.Mode == "Opera") profiles = profiles.Prepend(cacheRoot);
                foreach (var profile in profiles)
                {
                    token.ThrowIfCancellationRequested();
                    var relative = Path.GetRelativePath(cacheRoot, profile);
                    var state = Path.GetFullPath(Path.Combine(stateRoot, relative));
                    var localProfile = Path.GetFullPath(Path.Combine(root, relative));
                    bool Eligible()
                    {
                        if (protectedProfiles.Contains(relative)) return false;
                        if (!running(browser.Process) && NoSiteState(state, browser.Mode == "Firefox", true)
                            && (state.Equals(localProfile, StringComparison.OrdinalIgnoreCase)
                                || NoSiteState(localProfile, browser.Mode == "Firefox", false))) return true;
                        protectedProfiles.Add(relative);
                        return false;
                    }
                    string[] names = browser.Mode == "Firefox" ? ["cache2", "startupCache", "thumbnails"] : BrowserCacheNames;
                    foreach (var sub in names)
                    {
                        var cache = Path.Combine(profile, sub);
                        if (!Directory.Exists(cache)) continue;
                        if (!Eligible()) break;
                        CleanTarget(new($"{browser.Label} önbelleği", cache, DateTime.MinValue)
                            { Cache = true, BrowserEligible = Eligible }, result, token);
                    }
                }
            }
            if (protectedProfiles.Count > 0)
            {
                var note = $"{browser.Label} · Oturum verilerini korumak için atlanan profil: {protectedProfiles.Count}";
                result.Details.Add(note);
                result.SummaryLines.Add("Temp|I|" + note);
            }
            AddAggregateDetail(result, $"{browser.Label} önbelleği", before, bytesBefore);
        }
    }

    // Shared disk caches do not identify all logged-in origins. Do not open cookies,
    // passwords or session stores. Any trace of site state or uncertainty protects the whole profile.
    private static bool NoSiteState(string profile, bool firefox, bool requireProfile)
    {
        if (!CleanupScope.CanScan(profile)) return false;
        try
        {
            var recognized = !requireProfile;
            foreach (var entry in Directory.EnumerateFileSystemEntries(profile))
            {
                var name = Path.GetFileName(entry).ToLowerInvariant();
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) return false;
                if (name == (firefox ? "prefs.js" : "preferences") && !attributes.HasFlag(FileAttributes.Directory))
                    recognized = true;
                if (name.StartsWith("cookies") || name.StartsWith("session") || name.StartsWith("login data")
                    || name.StartsWith("webappsstore") || name.StartsWith("sharedstorage") ||
                    name is "local storage" or "indexeddb" or "service worker" or "webstorage" or "databases"
                        or "storage" or "logins.json" or "current session" or "last session" or "current tabs"
                        or "last tabs" or "extension state" or "local extension settings" or "persisted state")
                    return false;
                if (name == "network" && Directory.EnumerateFileSystemEntries(entry)
                    .Any(f => Path.GetFileName(f).StartsWith("Cookies", StringComparison.OrdinalIgnoreCase))) return false;
            }
            return recognized;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    private static void CleanBrowserHistory(MaintenanceResult result, CancellationToken token)
    {
        foreach (var browser in ChromiumBrowsers)
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(browser.ProfileRoot)) continue;
            if (IsProcessRunning(browser.Process)) { result.Details.Add($"{browser.Label} geçmişi: tarayıcı açık olduğu için atlandı."); continue; }
            var before = result.DeletedFiles;
            var bytesBefore = result.ReclaimedBytes;
            foreach (var profile in SafeDirectories(browser.ProfileRoot))
                CleanTarget(new($"{browser.Label} geçmişi", profile, DateTime.MinValue, ["History", "History-journal", "Visited Links"]), result, token);
            AddAggregateDetail(result, $"{browser.Label} geçmişi", before, bytesBefore);
        }
    }

    private static void CleanBrowserSessions(MaintenanceResult result, CancellationToken token)
    {
        foreach (var browser in ChromiumBrowsers)
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(browser.ProfileRoot)) continue;
            if (IsProcessRunning(browser.Process)) { result.Details.Add($"{browser.Label} oturum ve sekmeleri: tarayıcı açık olduğu için atlandı."); continue; }
            var before = result.DeletedFiles;
            var bytesBefore = result.ReclaimedBytes;
            foreach (var profile in SafeDirectories(browser.ProfileRoot))
            {
                CleanTarget(new($"{browser.Label} oturum dosyaları", Path.Combine(profile, "Sessions"), DateTime.MinValue), result, token);
                CleanTarget(new($"{browser.Label} oturum dosyaları", profile, DateTime.MinValue, ["Current Session", "Current Tabs", "Last Session", "Last Tabs"]), result, token);
            }
            AddAggregateDetail(result, $"{browser.Label} oturum ve sekmeleri", before, bytesBefore);
        }
    }

    private static void CleanDiscoveredAppCaches(MaintenanceSettings settings, MaintenanceResult result, CancellationToken token)
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow")
        }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
        var watch = Stopwatch.StartNew();
        var processes = ProcessPaths();
        foreach (var root in roots)
        {
            var queue = new Queue<(string Path, int Depth)>();
            foreach (var directory in SafeDirectories(root)) queue.Enqueue((directory, 1));
            while (queue.Count > 0 && watch.Elapsed < TimeSpan.FromSeconds(4))
            {
                token.ThrowIfCancellationRequested();
                var (path, depth) = queue.Dequeue();
                if (CleanupScope.SkipAppFolder(path, settings)) continue;
                var name = Path.GetFileName(path).ToLowerInvariant();
                var isCache = AppCacheNames.Contains(name, StringComparer.Ordinal);
                var isLog = AppLogNames.Contains(name, StringComparer.Ordinal);
                if (isCache || isLog)
                {
                    var appPath = Directory.GetParent(path)?.FullName ?? path;
                    var running = IsAppInUse(appPath, processes);
                    CleanAppFolder(path, isCache, running, settings, result, token);
                    continue;
                }
                if (depth >= 5) continue;
                foreach (var child in SafeDirectories(path)) queue.Enqueue((child, depth + 1));
            }
            if (watch.Elapsed >= TimeSpan.FromSeconds(4)) break;
        }
    }

    internal static void CleanAppFolder(string path, bool isCache, bool running, MaintenanceSettings settings,
        MaintenanceResult result, CancellationToken token)
    {
        if (!settings.EkUygulamaOnbellegiTemizle || CleanupScope.SkipAppFolder(path, settings)) return;
        var app = Directory.GetParent(path)?.Name ?? Path.GetFileName(path);
        if (!isCache && running)
        {
            result.Details.Add($"Uygulama günlüğü ({app}): uygulama açık olduğu için atlandı.");
            return;
        }
        var label = $"{(isCache ? "Uygulama önbelleği" : "Uygulama günlüğü")} ({app})";
        CleanTarget(new(label, path, DateTime.MinValue)
        {
            AppCachePolicy = settings, Cache = isCache, Running = running
        }, result, token);
    }

    internal static bool CleanDownloads(MaintenanceSettings settings, string downloads, MaintenanceResult result, CancellationToken token, BackupGuard backup)
    {
        if (!backup.AllowsCleanup(downloads: true, token)) return false;
        var skippedBefore = result.SkippedFiles;
        var cutoff = DateTime.Now.AddDays(-settings.IndirilenlerGun);
        var count = 0;
        long bytes = 0;
        foreach (var path in Directory.EnumerateFiles(downloads))
        {
            token.ThrowIfCancellationRequested();
            var info = new FileInfo(path);
            try
            {
                if (!CleanupScope.IsCandidate(info, cutoff, downloads: true)) continue;
                if (!backup.MatchesDownload(path, token))
                {
                    result.SkippedFiles++;
                    result.Details.Add(UiTranslations.Translate("Yedekte bulunmayan veya değişen dosya korundu", settings.Language) + " · " + path);
                    continue;
                }
                var size = info.Length;
                token.ThrowIfCancellationRequested();
                DeleteFile(path, settings.IndirilenlerGeriDonusumeGonder);
                // If the user returns before this stage finishes, the next session
                // must not replace the pre-cleanup copy with the now smaller folder.
                if (settings.Backup.Enabled && result.Cycle is { } cycle) cycle.DownloadsChanged = true;
                if (settings.IndirilenlerGeriDonusumeGonder)
                {
                    result.RecycledFiles++;
                    result.RecycledBytes += size;
                }
                else
                {
                    result.DeletedFiles++;
                    result.ReclaimedBytes += size;
                }
                count++;
                bytes += size;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { result.SkipFile("İndirilenler", ex); }
        }
        if (count == 0)
        {
            if (result.SkippedFiles == skippedBefore)
                result.Details.Add($"İndirilenler: {settings.IndirilenlerGun} günden eski dosya bulunamadı.");
        }
        else
        {
            var action = settings.IndirilenlerGeriDonusumeGonder ? "Geri Dönüşüm Kutusu'na taşındı" : "kalıcı olarak silindi";
            result.Details.Add($"İndirilenler: {count:N0} dosya {action} ({MaintenanceResult.FormatBytes(bytes)}).");
        }
        return true;
    }

    internal static bool ExpiredRecycleEntry(ReadOnlySpan<byte> header, DateTime cutoff)
    {
        if (header.Length < 24) return false;
        var deleted = BinaryPrimitives.ReadInt64LittleEndian(header.Slice(16, 8));
        if (deleted <= 0) return false;
        try { return DateTime.FromFileTime(deleted) < cutoff; }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    private static void CleanRecycleBin(int days, MaintenanceResult result, CancellationToken token)
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        if (string.IsNullOrWhiteSpace(sid)) return;
        var cutoff = DateTime.Now.AddDays(-days);
        var count = 0;
        long bytes = 0;
        foreach (var drive in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady))
        {
            var sidDirectory = Path.Combine(drive.RootDirectory.FullName, "$Recycle.Bin", sid);
            if (!CleanupScope.CanScan(sidDirectory)) continue;
            foreach (var metaPath in SafeTopLevelFiles(sidDirectory).Where(path => Path.GetFileName(path).StartsWith("$I", StringComparison.OrdinalIgnoreCase)))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if ((File.GetAttributes(metaPath) & FileAttributes.ReparsePoint) != 0) continue;
                    var data = new byte[24];
                    using (var metadata = File.OpenRead(metaPath))
                    {
                        if (metadata.Length < data.Length) continue;
                        metadata.ReadExactly(data);
                    }
                    if (!ExpiredRecycleEntry(data, cutoff)) continue;
                    var contentPath = Path.Combine(sidDirectory, "$R" + Path.GetFileName(metaPath)[2..]);
                    // A missing or inaccessible payload must not be reported as deleted.
                    var attributes = File.GetAttributes(contentPath);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                    var directory = (attributes & FileAttributes.Directory) != 0;
                    var itemBytes = directory ? GetDirectorySize(contentPath, token) : new FileInfo(contentPath).Length;
                    token.ThrowIfCancellationRequested();
                    if (directory) Directory.Delete(contentPath, true);
                    else File.Delete(contentPath);
                    result.DeletedFiles++;
                    result.ReclaimedBytes += itemBytes;
                    bytes += itemBytes;
                    count++;
                    File.Delete(metaPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { result.SkipFile("Geri Dönüşüm Kutusu", ex); }
                catch (ArgumentOutOfRangeException) { }
            }
        }
        if (count > 0)
        {
            result.Details.Add($"Geri Dönüşüm Kutusu: {days} günden eski {count:N0} öğe kalıcı olarak silindi ({MaintenanceResult.FormatBytes(bytes)}).");
        }
    }

    private static bool FlushDns(MaintenanceResult result, CancellationToken token)
    {
        var completed = RunProcess("ipconfig.exe", ["/flushdns"], TimeSpan.FromSeconds(15), token);
        result.Details.Add(completed ? "DNS önbelleği temizlendi." : "DNS önbelleği temizlenemedi.");
        return completed;
    }

    private static bool ClearDeliveryOptimization(MaintenanceResult result, CancellationToken token)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution", "DeliveryOptimization", "Cache");
        var beforeCount = result.DeletedFiles;
        var success = CleanTarget(new("Teslim İyileştirme önbelleği", path, DateTime.MinValue), result, token);
        if (beforeCount == result.DeletedFiles) result.Details.Add("Teslim İyileştirme önbelleği: temizlenecek dosya bulunamadı veya erişim izni yok.");
        return success;
    }

    private static void ClearClipboard(MaintenanceResult result)
    {
        var opened = false;
        try
        {
            opened = OpenClipboard(IntPtr.Zero);
            if (!opened || !EmptyClipboard()) { result.Details.Add("Windows panosu temizlenemedi."); return; }
            result.Details.Add("Windows panosu temizlendi.");
        }
        catch (DllNotFoundException) { result.Details.Add("Windows panosu temizlenemedi."); }
        finally { if (opened) CloseClipboard(); }
    }

    private static bool RunProcess(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken token)
    {
        try
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return false;
            using var cancellation = token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                catch (NotSupportedException) { }
            });
            if (!process.WaitForExit((int)timeout.TotalMilliseconds))
            {
                try { process.Kill(true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                catch (NotSupportedException) { }
                return false;
            }
            token.ThrowIfCancellationRequested();
            return process.ExitCode == 0;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return false;
        }
    }

    private static void DeleteFile(string path, bool recycle)
    {
        if (recycle)
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
        else File.Delete(path);
    }

    private static void AddAggregateDetail(MaintenanceResult result, string label, int previousCount, long previousBytes)
    {
        var count = result.DeletedFiles - previousCount;
        if (count > 0) result.Details.Add($"{label}: {count:N0} dosya, {MaintenanceResult.FormatBytes(result.ReclaimedBytes - previousBytes)}.");
    }

    private static IEnumerable<string> SafeFiles(string root, MaintenanceSettings? appCachePolicy = null, Action? incomplete = null)
    {
        var downloads = IdleCarePaths.DownloadsDirectory;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (CleanupScope.InDownloads(current, downloads)) continue;
            foreach (var file in SafeTopLevelFiles(current, incomplete)) yield return file;
            foreach (var directory in SafeDirectories(current, incomplete))
            {
                if (appCachePolicy != null && CleanupScope.SkipAppFolder(directory, appCachePolicy)) continue;
                try
                {
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0) pending.Push(directory);
                }
                catch (IOException) { incomplete?.Invoke(); }
                catch (UnauthorizedAccessException) { incomplete?.Invoke(); }
            }
        }
    }

    private static IEnumerable<string> SafeDirectories(string path, Action? incomplete = null)
    {
        try
        {
            return Directory.EnumerateDirectories(path).Where(directory =>
            {
                if (CleanupScope.InBackupStore(directory)) return false;
                try { return (File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0; }
                catch (IOException) { incomplete?.Invoke(); return false; }
                catch (UnauthorizedAccessException) { incomplete?.Invoke(); return false; }
            }).ToArray();
        }
        catch (IOException) { incomplete?.Invoke(); return []; }
        catch (UnauthorizedAccessException) { incomplete?.Invoke(); return []; }
    }

    private static IEnumerable<string> SafeTopLevelFiles(string path, Action? incomplete = null)
    {
        try { return Directory.EnumerateFiles(path).ToArray(); }
        catch (IOException) { incomplete?.Invoke(); return []; }
        catch (UnauthorizedAccessException) { incomplete?.Invoke(); return []; }
    }

    private static bool Matches(string path, string pattern)
    {
        var wildcard = "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$";
        return System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path), wildcard, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    private static bool IsProcessRunning(string processName)
    {
        try
        {
            var processes = Process.GetProcessesByName(processName);
            foreach (var process in processes) process.Dispose();
            return processes.Length > 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return true; }
    }

    private static Dictionary<string, string[]> ProcessPaths()
    {
        var paths = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var name = NormalizeAppName(process.ProcessName);
                if (!paths.TryGetValue(name, out var values)) paths[name] = values = [];
                values.Add(process.MainModule?.FileName ?? string.Empty);
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally { process.Dispose(); }
        }
        return paths.ToDictionary(pair => pair.Key, pair => pair.Value.Where(value => !string.IsNullOrWhiteSpace(value)).ToArray(), StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsAppInUse(string appPath, Dictionary<string, string[]> processPaths)
    {
        var prefix = appPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (processPaths.Values.SelectMany(paths => paths).Any(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) return true;
        var appName = NormalizeAppName(Path.GetFileName(appPath));
        return appName.Length >= 4 && processPaths.Keys.Any(name => name == appName || name.StartsWith(appName, StringComparison.Ordinal));
    }

    private static string NormalizeAppName(string name) => name.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    private static long GetDirectorySize(string root, CancellationToken token)
    {
        long total = 0;
        foreach (var file in SafeFiles(root))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(file);
                if ((info.Attributes & FileAttributes.ReparsePoint) == 0) total += info.Length;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return total;
    }
}
