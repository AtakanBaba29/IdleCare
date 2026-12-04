using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.VisualBasic.FileIO;

namespace IdleCare.Desktop;

internal static class CleanupEngine
{
    private sealed record Target(string Label, string Path, DateTime Before, string[]? Patterns = null);
    private sealed record Browser(string Process, string Label, string ProfileRoot, string Mode);

    private static readonly string[] BrowserCacheNames = ["Cache", "Code Cache", "GPUCache", "Media Cache", "ShaderCache", "GrShaderCache", "DawnCache"];
    private static readonly string[] AppCacheNames = ["cache", "code cache", "gpu cache", "gpucache", "shadercache", "grshadercache", "dawncache", "media cache", "media_cache", "httpcache", "webcache", "cache2", "cache_data", "thumbnails", "dxcache", "glcache", "nv_cache"];
    private static readonly string[] AppLogNames = ["logs", "log"];
    private static readonly Browser[] CacheBrowsers =
    [
        new("chrome", "Chrome", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "User Data"), "Chromium"),
        new("msedge", "Edge", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Edge", "User Data"), "Chromium"),
        new("brave", "Brave", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BraveSoftware", "Brave-Browser", "User Data"), "Chromium"),
        new("opera", "Opera", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Opera Software", "Opera Stable"), "Direct"),
        new("opera", "Opera GX", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Opera Software", "Opera GX Stable"), "Direct"),
        new("firefox", "Firefox", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mozilla", "Firefox", "Profiles"), "Firefox")
    ];
    private static readonly Browser[] ChromiumBrowsers =
    [
        CacheBrowsers[0], CacheBrowsers[1], CacheBrowsers[2]
    ];

    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();

    public static MaintenanceResult Run(MaintenanceSettings settings, CancellationToken cancellationToken, Action<MaintenanceProgress>? progress, bool manual)
    {
        var result = new MaintenanceResult();
        var gameMode = SystemMaintenanceSteps.EnsureGameMode(settings);
        if (gameMode is not null)
        {
            result.Details.Add(gameMode);
            result.SummaryLines.Add("Sistem|" + (gameMode.Contains("açılamadı", StringComparison.OrdinalIgnoreCase) ? "W" : "S") + "|" + gameMode);
        }
        result.LastHeavyMaintenanceAt = settings.LastHeavyMaintenanceAt;
        var heavyDue = settings.HaftalikAgirIsler &&
            (settings.LastHeavyMaintenanceAt is null || DateTimeOffset.Now - settings.LastHeavyMaintenanceAt.Value >= TimeSpan.FromDays(7));
        heavyDue |= manual && settings.EskiBilesenleriTemizle && settings.ResetBase;

        ReportProgress(progress, result, "GeriYukleme", "Geri yükleme noktası", "Bakım öncesi sistem geri yükleme noktası oluşturuluyor.");
        if (settings.GeriYuklemeNoktasi && !SystemMaintenanceSteps.CreateRestorePoint(result, cancellationToken))
        {
            result.SafetyStopped = true;
            result.Details.Add("Geri yükleme noktası oluşturulamadı. Güvenlik için diğer bakım adımları başlatılmadı; IdleCare'i Yönetici olarak açıp Sistem Korumasını kontrol edin.");
            result.SummaryLines.Add("GeriYukleme|W|Geri yükleme noktası oluşturulamadı; bakım güvenlik için durduruldu.");
            return result;
        }
        result.CompletedSteps.Add("GeriYukleme");
        if (!result.SummaryLines.Any(line => line.StartsWith("GeriYukleme|", StringComparison.Ordinal)))
            result.SummaryLines.Add("GeriYukleme|S|Bakım öncesi sistem geri yükleme noktası oluşturuldu.");

        RunStage(progress, result, "Temp", "Geçici dosyalar", "Geçici dosyalar, tarayıcı önbellekleri ve kullanım izleri temizleniyor.", () =>
        {
            var tempLimit = DateTime.Now.AddDays(-settings.TempEskiGun);
            foreach (var target in BuildTargets(settings, tempLimit))
            {
                cancellationToken.ThrowIfCancellationRequested();
                CleanTarget(target, result, cancellationToken);
            }
            if (settings.TarayiciOnbellegiTemizle) CleanBrowserCaches(result, cancellationToken);
            if (settings.TarayiciGecmisiniTemizle) CleanBrowserHistory(result, cancellationToken);
            if (settings.TarayiciOturumlariniTemizle) CleanBrowserSessions(result, cancellationToken);
            if (settings.EkUygulamaOnbellegiTemizle) CleanDiscoveredAppCaches(result, cancellationToken);
            if (settings.SonKullanilanlariTemizle)
                CleanTarget(new("Windows Son Kullanılanlar", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Recent"), DateTime.MinValue), result, cancellationToken);
            if (settings.GeriDonusumGun > 0) CleanRecycleBin(settings.GeriDonusumGun, result, cancellationToken);
            if (settings.PanoGecmisiniTemizle) ClearClipboard(result);
            result.SummaryLines.Add($"Temp|S|Dosya ve önbellek temizliği: {result.DeletedFiles:N0} dosya işlendi ({MaintenanceResult.FormatBytes(result.ReclaimedBytes)}).");
        });

        RunStage(progress, result, "Indirilenler", "İndirilenler temizliği", "İndirilenler klasöründeki eski dosyalar temizleniyor.", () =>
        {
            if (settings.IndirilenlerGun > 0) CleanDownloads(settings, result, cancellationToken);
            else result.Details.Add("İndirilenler temizliği ayarlardan kapalı.");
            result.SummaryLines.Add("Indirilenler|S|İndirilenler temizliği ayarlara göre tamamlandı.");
        });

        RunStage(progress, result, "Onbellek", "Önbellekler (DNS/Store)", "DNS, Microsoft Store ve Teslim İyileştirme önbellekleri temizleniyor.", () =>
        {
            if (settings.DnsOnbellegiTemizle) FlushDns(result, cancellationToken);
            if (settings.StoreOnbellegiTemizle)
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                CleanTarget(new("Microsoft Store LocalCache", Path.Combine(local, "Packages", "Microsoft.WindowsStore_8wekyb3d8bbwe", "LocalCache"), DateTime.MinValue), result, cancellationToken);
                ResetStore(result, cancellationToken);
            }
            if (settings.TeslimOptimizasyonuTemizle) ClearDeliveryOptimization(result, cancellationToken);
            result.SummaryLines.Add("Onbellek|S|DNS, Store ve Teslim İyileştirme adımları ayarlara göre tamamlandı.");
        });

        RunStage(progress, result, "Disk", "Disk ve sistem sağlığı", "Disk alanı, çalışma süresi ve yeniden başlatma durumu kontrol ediliyor.",
            () => SystemMaintenanceSteps.CheckDiskAndSystem(result));
        RunStage(progress, result, "Olaylar", "Olay günlüğü taraması", "Windows Sistem olay günlüğü son 24 saat için taranıyor.",
            () => SystemMaintenanceSteps.ScanSystemEvents(settings, result, cancellationToken));
        RunStage(progress, result, "WinUpdate", "Windows güncellemeleri", "Windows Update güncellemeleri denetleniyor.",
            () => SystemMaintenanceSteps.UpdateWindows(settings, result, cancellationToken));
        RunStage(progress, result, "Suruculer", "Sürücü güncellemeleri", "Windows Update sürücü kataloğu denetleniyor.",
            () => SystemMaintenanceSteps.UpdateDrivers(settings, result, cancellationToken));
        RunStage(progress, result, "Uygulamalar", "Uygulamalar (winget)", "Seçili uygulamaların güncellemeleri denetleniyor.",
            () => SystemMaintenanceSteps.UpdateApplications(settings, result, cancellationToken));
        RunStage(progress, result, "Kullanilmayanlar", "Kullanılmayan uygulamalar", "Uzun süredir kullanılmayan uygulamalar için Windows kullanım kayıtları denetleniyor.",
            () => SystemMaintenanceSteps.CheckUnusedApplications(settings, result));
        RunStage(progress, result, "DefenderGuncelle", "Defender tanımları", "Microsoft Defender güvenlik tanımları güncelleniyor.",
            () => SystemMaintenanceSteps.UpdateDefender(settings, result, cancellationToken));
        RunStage(progress, result, "DefenderTarama", "Defender hızlı tarama", "Microsoft Defender hızlı taraması başlatılıyor.",
            () => SystemMaintenanceSteps.RunDefenderQuickScan(result, cancellationToken));

        if (heavyDue)
        {
            RunStage(progress, result, "AgirIsler", "Bileşen temizliği (DISM)", "DISM bileşen deposu taranıyor ve ayarlara göre temizleniyor.",
                () => SystemMaintenanceSteps.RunHeavyCleanup(settings, result, cancellationToken));
            result.LastHeavyMaintenanceAt = DateTimeOffset.Now;
        }

        if (result.Details.Count == 0) result.Details.Add("Seçili ayarlara göre temizlenecek uygun dosya bulunamadı.");
        if (settings.Bildirim && !result.SafetyStopped) WindowsNotificationService.ShowMaintenanceComplete(settings, result);
        return result;
    }

    private static void ReportProgress(Action<MaintenanceProgress>? progress, MaintenanceResult result, string stepName, string stepLabel, string info)
        => progress?.Invoke(new(stepName, stepLabel, info, result.CompletedSteps.ToArray()));

    private static void RunStage(Action<MaintenanceProgress>? progress, MaintenanceResult result, string stepName, string label, string info, Action action)
    {
        ReportProgress(progress, result, stepName, label, info);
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
        if (completed) result.CompletedSteps.Add(stepName);
    }

    private static IEnumerable<Target> BuildTargets(MaintenanceSettings settings, DateTime tempLimit)
    {
        if (settings.ClearTemporaryFiles)
        {
            yield return new("Kullanıcı geçici dosyaları", Path.GetTempPath(), tempLimit);
            yield return new("Windows geçici dosyaları", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"), tempLimit);
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            yield return new("Uygulama geçici dosyaları", Path.Combine(local, "Temp"), tempLimit);
            yield return new("Çökme dökümleri", Path.Combine(local, "CrashDumps"), tempLimit);
            var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            yield return new("Windows hata raporları (arşiv)", Path.Combine(common, "Microsoft", "Windows", "WER", "ReportArchive"), tempLimit);
            yield return new("Windows hata raporları (kuyruk)", Path.Combine(common, "Microsoft", "Windows", "WER", "ReportQueue"), tempLimit);
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (settings.KucukResimOnbellegiTemizle)
            yield return new("Küçük resim ve simge önbellekleri", Path.Combine(localAppData, "Microsoft", "Windows", "Explorer"), DateTime.MinValue, ["thumbcache*.db", "iconcache*.db"]);
        if (settings.DirectXShaderOnbellegiTemizle)
        {
            yield return new("DirectX shader önbelleği", Path.Combine(localAppData, "D3DSCache"), DateTime.MinValue);
            yield return new("NVIDIA DXCache", Path.Combine(localAppData, "NVIDIA", "DXCache"), DateTime.MinValue);
            yield return new("NVIDIA GLCache", Path.Combine(localAppData, "NVIDIA", "GLCache"), DateTime.MinValue);
            yield return new("AMD shader önbelleği", Path.Combine(localAppData, "AMD", "DxCache"), DateTime.MinValue);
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

    private static void CleanTarget(Target target, MaintenanceResult result, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(target.Path)) return;
        var count = 0;
        long bytes = 0;
        var files = target.Patterns is null ? SafeFiles(target.Path) : SafeTopLevelFiles(target.Path).Where(file => target.Patterns.Any(pattern => Matches(file, pattern)));
        foreach (var path in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(path);
                if (target.Before != DateTime.MinValue && info.LastWriteTime > target.Before) continue;
                var size = info.Length;
                info.Delete();
                bytes += size;
                count++;
            }
            catch (IOException) { result.SkippedFiles++; }
            catch (UnauthorizedAccessException) { result.SkippedFiles++; }
        }
        if (count > 0)
        {
            result.DeletedFiles += count;
            result.ReclaimedBytes += bytes;
            result.Details.Add($"{target.Label}: {count:N0} dosya, {MaintenanceResult.FormatBytes(bytes)}");
        }
    }

    private static void CleanBrowserCaches(MaintenanceResult result, CancellationToken token)
    {
        foreach (var browser in CacheBrowsers)
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(browser.ProfileRoot)) continue;
            if (IsProcessRunning(browser.Process)) { result.Details.Add($"{browser.Label} önbelleği: tarayıcı açık olduğu için atlandı."); continue; }
            var profiles = browser.Mode == "Direct" ? [new DirectoryInfo(browser.ProfileRoot)] : SafeDirectories(browser.ProfileRoot).Select(path => new DirectoryInfo(path));
            var before = result.DeletedFiles;
            var bytesBefore = result.ReclaimedBytes;
            foreach (var profile in profiles)
            {
                var subdirectories = browser.Mode == "Firefox" ? ["cache2", "startupCache", "thumbnails"] : browser.Mode == "Direct" ? BrowserCacheNames : ["Cache\\Cache_Data", .. BrowserCacheNames.Skip(1)];
                foreach (var sub in subdirectories)
                    CleanTarget(new($"{browser.Label} önbelleği", Path.Combine(profile.FullName, sub), DateTime.MinValue), result, token);
            }
            AddAggregateDetail(result, $"{browser.Label} önbelleği", before, bytesBefore);
        }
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

    private static void CleanDiscoveredAppCaches(MaintenanceResult result, CancellationToken token)
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow")
        }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
                if (IsBrowserDataPath(path)) continue;
                var name = Path.GetFileName(path).ToLowerInvariant();
                var isCache = AppCacheNames.Contains(name, StringComparer.Ordinal);
                var isLog = AppLogNames.Contains(name, StringComparer.Ordinal);
                if (isCache || isLog)
                {
                    if (!seen.Add(path)) continue;
                    var appPath = Directory.GetParent(path)?.FullName ?? path;
                    if (IsAppInUse(appPath, processes)) { result.Details.Add($"{(isCache ? "Uygulama önbelleği" : "Uygulama günlüğü")} ({Path.GetFileName(appPath)}): uygulama açık olduğu için atlandı."); continue; }
                    CleanTarget(new($"{(isCache ? "Uygulama önbelleği" : "Uygulama günlüğü")} ({Path.GetFileName(appPath)})", path, DateTime.MinValue), result, token);
                    continue;
                }
                if (depth >= 5) continue;
                foreach (var child in SafeDirectories(path)) queue.Enqueue((child, depth + 1));
            }
            if (watch.Elapsed >= TimeSpan.FromSeconds(4)) break;
        }
    }

    private static void CleanDownloads(MaintenanceSettings settings, MaintenanceResult result, CancellationToken token)
    {
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (!Directory.Exists(downloads)) return;
        var cutoff = DateTime.Now.AddDays(-settings.IndirilenlerGun);
        var count = 0;
        long bytes = 0;
        foreach (var path in SafeTopLevelFiles(downloads))
        {
            token.ThrowIfCancellationRequested();
            var info = new FileInfo(path);
            if (string.Equals(info.Name, "desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            if ((info.CreationTime > info.LastWriteTime ? info.CreationTime : info.LastWriteTime) >= cutoff) continue;
            try
            {
                var size = info.Length;
                DeleteFile(path, settings.IndirilenlerGeriDonusumeGonder);
                count++;
                bytes += size;
            }
            catch (IOException) { result.SkippedFiles++; }
            catch (UnauthorizedAccessException) { result.SkippedFiles++; }
        }
        if (count == 0) result.Details.Add($"İndirilenler: {settings.IndirilenlerGun} günden eski dosya bulunamadı.");
        else
        {
            result.DeletedFiles += count;
            result.ReclaimedBytes += bytes;
            var action = settings.IndirilenlerGeriDonusumeGonder ? "Geri Dönüşüm Kutusu'na taşındı" : "kalıcı olarak silindi";
            result.Details.Add($"İndirilenler: {count:N0} dosya {action} ({MaintenanceResult.FormatBytes(bytes)}).");
        }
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
            foreach (var metaPath in SafeTopLevelFiles(sidDirectory).Where(path => Path.GetFileName(path).StartsWith("$I", StringComparison.OrdinalIgnoreCase)))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var data = File.ReadAllBytes(metaPath);
                    if (data.Length < 24) continue;
                    var deletedAt = DateTime.FromFileTime(BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(16, 8)));
                    if (deletedAt >= cutoff) continue;
                    var contentPath = Path.Combine(sidDirectory, "$R" + Path.GetFileName(metaPath)[2..]);
                    if (Directory.Exists(contentPath)) bytes += GetDirectorySize(contentPath, token);
                    else if (File.Exists(contentPath)) bytes += new FileInfo(contentPath).Length;
                    if (Directory.Exists(contentPath)) Directory.Delete(contentPath, true);
                    else if (File.Exists(contentPath)) File.Delete(contentPath);
                    File.Delete(metaPath);
                    count++;
                }
                catch (IOException) { result.SkippedFiles++; }
                catch (UnauthorizedAccessException) { result.SkippedFiles++; }
                catch (ArgumentOutOfRangeException) { }
            }
        }
        if (count > 0)
        {
            result.DeletedFiles += count;
            result.ReclaimedBytes += bytes;
            result.Details.Add($"Geri Dönüşüm Kutusu: {days} günden eski {count:N0} öğe kalıcı olarak silindi ({MaintenanceResult.FormatBytes(bytes)}).");
        }
    }

    private static void FlushDns(MaintenanceResult result, CancellationToken token)
    {
        var completed = RunProcess("ipconfig.exe", ["/flushdns"], TimeSpan.FromSeconds(15), token);
        result.Details.Add(completed ? "DNS önbelleği temizlendi." : "DNS önbelleği temizlenemedi.");
    }

    private static void ResetStore(MaintenanceResult result, CancellationToken token)
    {
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "wsreset.exe");
        if (!File.Exists(executable)) { result.Details.Add("Microsoft Store sıfırlama aracı bulunamadı."); return; }
        var completed = RunProcess(executable, ["-i"], TimeSpan.FromSeconds(15), token);
        result.Details.Add(completed ? "Microsoft Store önbelleği sıfırlandı." : "Microsoft Store önbellek sıfırlaması arka planda sürüyor.");
    }

    private static void ClearDeliveryOptimization(MaintenanceResult result, CancellationToken token)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution", "DeliveryOptimization", "Cache");
        var beforeCount = result.DeletedFiles;
        var beforeBytes = result.ReclaimedBytes;
        CleanTarget(new("Teslim İyileştirme önbelleği", path, DateTime.MinValue), result, token);
        if (beforeCount == result.DeletedFiles) result.Details.Add("Teslim İyileştirme önbelleği: temizlenecek dosya bulunamadı veya erişim izni yok.");
        _ = beforeBytes;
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

    private static IEnumerable<string> SafeFiles(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var file in SafeTopLevelFiles(current)) yield return file;
            foreach (var directory in SafeDirectories(current))
            {
                try
                {
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0) pending.Push(directory);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static IEnumerable<string> SafeDirectories(string path)
    {
        try
        {
            return Directory.EnumerateDirectories(path).Where(directory =>
            {
                try { return (File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0; }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }).ToArray();
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private static IEnumerable<string> SafeTopLevelFiles(string path)
    {
        try { return Directory.EnumerateFiles(path).ToArray(); }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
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
        catch (InvalidOperationException) { return false; }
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

    private static bool IsBrowserDataPath(string path) => path.Contains("\\Google\\Chrome\\User Data\\", StringComparison.OrdinalIgnoreCase)
        || path.Contains("\\Microsoft\\Edge\\User Data\\", StringComparison.OrdinalIgnoreCase)
        || path.Contains("\\BraveSoftware\\Brave-Browser\\User Data\\", StringComparison.OrdinalIgnoreCase)
        || path.Contains("\\Opera Software\\", StringComparison.OrdinalIgnoreCase)
        || path.Contains("\\Mozilla\\Firefox\\Profiles\\", StringComparison.OrdinalIgnoreCase);

    private static long GetDirectorySize(string root, CancellationToken token)
    {
        long total = 0;
        foreach (var file in SafeFiles(root))
        {
            token.ThrowIfCancellationRequested();
            try { total += new FileInfo(file).Length; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return total;
    }
}
