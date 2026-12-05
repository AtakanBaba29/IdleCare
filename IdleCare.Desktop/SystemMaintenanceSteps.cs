using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace IdleCare.Desktop;

internal static class SystemMaintenanceSteps
{
    private const int RetainedIdleCareRestorePoints = 5;
    private const string RestoreFrequencyKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
    private const string RestoreFrequencyValue = "SystemRestorePointCreationFrequency";
    private sealed record UnusedAppCandidate(string Name, DateTime LastUsed, string Uninstaller, string Arguments, string[] ProcessNames);
    private sealed record NetworkCost(bool Metered, string ProfileName);
    private sealed record RestorePointInfo(int SequenceNumber, string Description);
    private sealed record RestoreFrequencySnapshot(bool HadValue, object? Value, RegistryValueKind Kind);
    private static readonly HashSet<string> GenericProcessNameTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "app", "apps", "application", "desktop", "client", "updater", "update", "setup", "installer",
        "service", "services", "helper", "launcher", "runtime", "redistributable", "framework", "sdk",
        "driver", "x64", "x86", "win32", "win64", "stable", "beta", "preview", "enterprise",
        "community", "edition", "version", "release", "microsoft", "google", "mozilla", "adobe", "valve"
    };

    public static bool CreateRestorePoint(MaintenanceResult result, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RestoreFrequencySnapshot? restoreFrequencySnapshot = null;
        var created = false;
        try
        {
            var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is null) throw new InvalidOperationException("Windows System Restore WMI provider is unavailable.");
            dynamic locator = Activator.CreateInstance(locatorType)!;
            dynamic services = locator.ConnectServer(".", "root\\default");
            dynamic systemRestore = services.Get("SystemRestore");
            try { systemRestore.Enable("C:\\"); } catch { }
            try
            {
                restoreFrequencySnapshot = TemporarilyDisableRestorePointFrequencyLimit();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                result.Details.Add("Windows'un 24 saatlik geri yükleme noktası kısıtlaması değiştirilemedi: " + exception.Message);
            }
            dynamic input = systemRestore.Methods_.Item("CreateRestorePoint").InParameters.SpawnInstance_();
            input.Description = $"IdleCare Bakım {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
            input.RestorePointType = 12; // MODIFY_SETTINGS
            input.EventType = 100; // BEGIN_SYSTEM_CHANGE
            dynamic output = services.ExecMethod("SystemRestore", "CreateRestorePoint", input);
            var returnValue = Convert.ToInt32(output.ReturnValue, CultureInfo.InvariantCulture);
            if (returnValue != 0) throw new InvalidOperationException($"Windows System Restore returned error {returnValue}.");
            created = true;
            result.Details.Add("Bakım öncesinde Windows sistem geri yükleme noktası oluşturuldu.");
            ApplyRestorePointRetention(services, result);
        }
        catch (Exception exception)
        {
            result.Details.Add("Geri yükleme noktası oluşturulamadı: " + exception.Message);
        }
        finally
        {
            if (restoreFrequencySnapshot is not null && !RestoreRestorePointFrequencyLimit(restoreFrequencySnapshot, result))
            {
                created = false;
                result.SummaryLines.Add("GeriYukleme|W|Windows'un geri yükleme sıklığı ayarı geri alınamadı; bakım güvenlik için durduruldu.");
            }
        }
        return created;
    }

    private static RestoreFrequencySnapshot TemporarilyDisableRestorePointFrequencyLimit()
    {
        using var key = Registry.LocalMachine.CreateSubKey(RestoreFrequencyKey, writable: true)
            ?? throw new UnauthorizedAccessException("Windows System Restore registry key could not be opened.");
        var hadValue = key.GetValueNames().Contains(RestoreFrequencyValue, StringComparer.OrdinalIgnoreCase);
        var oldValue = hadValue ? key.GetValue(RestoreFrequencyValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames) : null;
        var oldKind = hadValue ? key.GetValueKind(RestoreFrequencyValue) : RegistryValueKind.DWord;
        key.SetValue(RestoreFrequencyValue, 0, RegistryValueKind.DWord);
        return new(hadValue, oldValue, oldKind);
    }

    private static bool RestoreRestorePointFrequencyLimit(RestoreFrequencySnapshot snapshot, MaintenanceResult result)
    {
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(RestoreFrequencyKey, writable: true)
                ?? throw new UnauthorizedAccessException("Windows System Restore registry key could not be reopened.");
            if (snapshot.HadValue)
                key.SetValue(RestoreFrequencyValue, snapshot.Value ?? throw new InvalidOperationException("Original registry value was empty."), snapshot.Kind);
            else
                key.DeleteValue(RestoreFrequencyValue, throwOnMissingValue: false);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            result.Details.Add("Windows'un geri yükleme noktası sıklık ayarı önceki değerine döndürülemedi: " + exception.Message);
            return false;
        }
    }

    private static void ApplyRestorePointRetention(dynamic services, MaintenanceResult result)
    {
        try
        {
            List<RestorePointInfo> points = ReadSystemRestorePoints((object)services);
            var idleCarePoints = points
                .Where(point => point.Description.StartsWith("IdleCare Bakım ", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var removeCount = Math.Max(0, idleCarePoints.Length - RetainedIdleCareRestorePoints);
            var removed = new List<int>();
            var failed = new List<int>();
            foreach (var point in idleCarePoints.Take(removeCount))
            {
                try
                {
                    RemoveSystemRestorePoint((uint)point.SequenceNumber);
                    removed.Add(point.SequenceNumber);
                    result.Details.Add($"Geri yükleme saklama: eski IdleCare noktası kaldırıldı (SequenceNumber {point.SequenceNumber}).");
                }
                catch (Exception exception)
                {
                    failed.Add(point.SequenceNumber);
                    result.Details.Add($"IdleCare geri yükleme noktası {point.SequenceNumber} silinemedi: {exception.Message}");
                }
            }
            List<RestorePointInfo> remaining = ReadSystemRestorePoints((object)services);
            var remainingIdleCare = remaining.Count(point => point.Description.StartsWith("IdleCare Bakım ", StringComparison.OrdinalIgnoreCase));
            result.Details.Add($"Geri yükleme saklama: son {RetainedIdleCareRestorePoints} IdleCare noktası korunur; Windows ve diğer uygulamaların noktalarına dokunulmaz.");
            result.SummaryLines.Add($"GeriYukleme|{(failed.Count == 0 ? "S" : "W")}|{remainingIdleCare} IdleCare geri yükleme noktası saklanıyor; diğer noktalar korunuyor{(removed.Count > 0 ? "; eski IdleCare noktaları temizlendi" : string.Empty)}.");
        }
        catch (Exception exception)
        {
            result.Details.Add("Geri yükleme noktası saklama sayısı okunamadı: " + exception.Message);
            result.SummaryLines.Add("GeriYukleme|W|Geri yükleme noktası oluşturuldu; saklama sayısı okunamadı.");
        }
    }

    private static List<RestorePointInfo> ReadSystemRestorePoints(dynamic services)
    {
        dynamic collection = services.InstancesOf("SystemRestore");
        var points = new List<RestorePointInfo>();
        foreach (dynamic point in collection)
        {
            try
            {
                var sequence = Convert.ToInt32(point.SequenceNumber, CultureInfo.InvariantCulture);
                var description = Convert.ToString(point.Description, CultureInfo.InvariantCulture) ?? string.Empty;
                points.Add(new(sequence, description));
            }
            finally
            {
                if (Marshal.IsComObject(point)) Marshal.ReleaseComObject(point);
            }
        }
        if (Marshal.IsComObject(collection)) Marshal.ReleaseComObject(collection);
        return points.OrderBy(point => point.SequenceNumber).ToList();
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint RemoveRestorePointDelegate(uint sequenceNumber);

    private static void RemoveSystemRestorePoint(uint sequenceNumber)
    {
        var libraryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "SrClient.dll");
        var module = NativeLibrary.Load(libraryPath);
        try
        {
            var function = NativeLibrary.GetExport(module, "SRRemoveRestorePoint");
            var remove = Marshal.GetDelegateForFunctionPointer<RemoveRestorePointDelegate>(function);
            var code = remove(sequenceNumber);
            if (code != 0) throw new System.ComponentModel.Win32Exception(unchecked((int)code), $"Windows geri yükleme noktası silinemedi (kod {code}).");
        }
        finally { NativeLibrary.Free(module); }
    }

    public static string? EnsureGameMode(MaintenanceSettings settings)
    {
        if (!settings.OyunModuAcikTut) return null;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\GameBar", writable: true)
                ?? throw new InvalidOperationException("Windows Game Bar settings could not be opened.");
            if (Convert.ToInt32(key.GetValue("AutoGameModeEnabled", 0), CultureInfo.InvariantCulture) == 1) return null;
            key.SetValue("AutoGameModeEnabled", 1, RegistryValueKind.DWord);
            if (Convert.ToInt32(key.GetValue("AutoGameModeEnabled", 0), CultureInfo.InvariantCulture) != 1)
                throw new InvalidOperationException("Windows Oyun Modu açık olarak doğrulanamadı.");
            return "Windows Oyun Modu kapalıydı; etkinleştirildi.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException)
        {
            return "Windows Oyun Modu açılamadı: " + exception.Message;
        }
    }

    public static void CheckDiskAndSystem(MaintenanceResult result)
    {
        var warnings = new List<string>();
        foreach (var drive in DriveInfo.GetDrives().Where(item => item.IsReady && item.DriveType is DriveType.Fixed or DriveType.Removable))
        {
            try
            {
                var freePercent = drive.TotalSize <= 0 ? 100d : 100d * drive.AvailableFreeSpace / drive.TotalSize;
                result.Details.Add($"Sürücü {drive.Name}: {MaintenanceResult.FormatBytes(drive.AvailableFreeSpace)} boş / {MaintenanceResult.FormatBytes(drive.TotalSize)} (%{freePercent:N0}).");
                if (freePercent < 10) warnings.Add($"{drive.Name} sürücüsünde boş alan %10'un altında.");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        try
        {
            var boot = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
            result.Details.Add($"Windows çalışma süresi: {(int)boot.ElapsedDays():N0} gün.");
            if (boot.ElapsedDays() >= 14) warnings.Add($"Windows {(int)boot.ElapsedDays():N0} gündür yeniden başlatılmadı.");
            if (IsRebootPending()) warnings.Add("Windows yeniden başlatma bekliyor.");
        }
        catch { }

        result.SummaryLines.Add(warnings.Count == 0
            ? "Disk|S|Disk ve boş alan bilgisi kontrol edildi."
            : "Disk|W|" + string.Join(" ", warnings));
        result.SummaryLines.Add(warnings.Count == 0 ? "Sistem|S|Sistem durumu kontrol edildi." : "Sistem|W|" + string.Join(" ", warnings));
        result.Details.AddRange(warnings);
    }

    public static void ScanSystemEvents(MaintenanceSettings settings, MaintenanceResult result, CancellationToken token)
    {
        if (!settings.OlayTaramasi)
        {
            result.Details.Add("Sistem olay günlüğü taraması ayarlardan kapalı.");
            result.SummaryLines.Add("Olaylar|S|Sistem olay günlüğü taraması kapalı.");
            return;
        }
        token.ThrowIfCancellationRequested();
        var query = "*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= 86400000]]]";
        var output = RunCapture("wevtutil.exe", ["qe", "System", "/q:" + query, "/f:xml", "/c:500"], TimeSpan.FromSeconds(30), token);
        if (output.ExitCode != 0)
        {
            result.Details.Add("Windows Sistem olay günlüğü okunamadı: " + (string.IsNullOrWhiteSpace(output.Error) ? "wevtutil hata döndürdü." : Tail(output.Error)));
            result.SummaryLines.Add("Olaylar|W|Sistem olay günlüğü okunamadı.");
            return;
        }

        var xml = "<Events>" + output.Output + "</Events>";
        var doc = System.Xml.Linq.XDocument.Parse(xml, System.Xml.Linq.LoadOptions.None);
        var events = doc.Descendants().Where(item => item.Name.LocalName == "Event").ToArray();
        var seriousKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seriousCount = 0;
        foreach (var item in events)
        {
            var system = item.Elements().FirstOrDefault(element => element.Name.LocalName == "System");
            var providerElement = system?.Elements().FirstOrDefault(element => element.Name.LocalName == "Provider");
            var provider = (string?)providerElement?.Attribute("Name") ?? "";
            var id = int.TryParse(system?.Elements().FirstOrDefault(element => element.Name.LocalName == "EventID")?.Value, out var eventId) ? eventId : 0;
            var isSerious = (provider.Equals("Microsoft-Windows-Kernel-Power", StringComparison.OrdinalIgnoreCase) && id == 41)
                || provider.Contains("WHEA-Logger", StringComparison.OrdinalIgnoreCase)
                || (provider.Equals("Microsoft-Windows-WER-SystemErrorReporting", StringComparison.OrdinalIgnoreCase) && id == 1001)
                || new[] { "disk", "Ntfs", "volmgr", "stornvme" }.Contains(provider, StringComparer.OrdinalIgnoreCase);
            if (!isSerious) continue;
            seriousCount++;
            seriousKinds.Add(provider.Contains("Kernel-Power", StringComparison.OrdinalIgnoreCase) ? "beklenmedik kapanma"
                : provider.Contains("WHEA", StringComparison.OrdinalIgnoreCase) ? "donanım hatası"
                : provider.Contains("WER-SystemErrorReporting", StringComparison.OrdinalIgnoreCase) ? "mavi ekran" : "disk hatası");
        }
        var criticalCount = events.Count(item => ReadEventLevel(item) == 1);
        var errorCount = events.Count(item => ReadEventLevel(item) == 2);
        result.Details.Add($"Son 24 saat: {criticalCount} kritik olay, {errorCount} hata.");
        if (seriousCount > 0)
        {
            var text = $"Son 24 saatte ciddi olay: {string.Join(", ", seriousKinds)} ({seriousCount} olay).";
            result.Details.Add(text);
            result.SummaryLines.Add("Olaylar|W|" + text);
        }
        else result.SummaryLines.Add($"Olaylar|S|Son 24 saatte ciddi sistem olayı yok ({criticalCount} kritik, {errorCount} hata).");
    }

    public static void UpdateWindows(MaintenanceSettings settings, MaintenanceResult result, CancellationToken token)
    {
        if (!DownloadsAllowed(settings, "Windows Update", result)) return;
        UpdateFromWindowsUpdateAgent("Software", "Windows Update", settings.WindowsGuncelle, result, token);
    }

    public static void UpdateDrivers(MaintenanceSettings settings, MaintenanceResult result, CancellationToken token)
    {
        if (!DownloadsAllowed(settings, "Sürücü", result)) return;
        UpdateFromWindowsUpdateAgent("Driver", "Sürücü", settings.SurucuGuncelle, result, token);
    }

    private static void UpdateFromWindowsUpdateAgent(string type, string label, string mode, MaintenanceResult result, CancellationToken token)
    {
        if (mode == "kapali")
        {
            result.Details.Add(label + " güncellemeleri ayarlardan kapalı.");
            result.SummaryLines.Add((type == "Driver" ? "Suruculer" : "WinUpdate") + "|S|" + label + " güncellemeleri kapalı.");
            return;
        }
        token.ThrowIfCancellationRequested();
        try
        {
            var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session") ?? throw new InvalidOperationException("Windows Update Agent bulunamadı.");
            dynamic session = Activator.CreateInstance(sessionType)!;
            session.ClientApplicationID = "IdleCare";
            dynamic searcher = session.CreateUpdateSearcher();
            dynamic search = searcher.Search($"IsInstalled=0 and IsHidden=0 and Type='{type}'");
            dynamic updates = search.Updates;
            var count = Convert.ToInt32(updates.Count, CultureInfo.InvariantCulture);
            if (count == 0)
            {
                result.Details.Add(label + " güncellemesi bulunamadı.");
                result.SummaryLines.Add((type == "Driver" ? "Suruculer" : "WinUpdate") + "|S|" + label + " güncellemesi yok.");
                return;
            }

            var collectionType = Type.GetTypeFromProgID("Microsoft.Update.UpdateColl") ?? throw new InvalidOperationException("Windows Update koleksiyonu açılamadı.");
            dynamic selected = Activator.CreateInstance(collectionType)!;
            var titles = new List<string>();
            for (var index = 0; index < count; index++)
            {
                token.ThrowIfCancellationRequested();
                dynamic update = updates.Item(index);
                var title = Convert.ToString(update.Title, CultureInfo.InvariantCulture) ?? "Windows Update";
                if (type == "Software" && Regex.IsMatch(title, "Security Intelligence|Güvenlik Zekası|Defender|Antivirus", RegexOptions.IgnoreCase)) continue;
                titles.Add(title);
                if (mode != "kur") continue;
                try { if (!(bool)update.EulaAccepted) update.AcceptEula(); } catch { }
                selected.Add(update);
            }
            if (titles.Count == 0)
            {
                result.Details.Add("Windows Update, Defender tanımları dışında bekleyen güncelleme bildirmedi.");
                result.SummaryLines.Add("WinUpdate|S|Windows için bekleyen güncelleme yok.");
                return;
            }
            foreach (var title in titles.Take(20)) result.Details.Add(label + ": " + title);
            if (titles.Count > 20) result.Details.Add($"{titles.Count - 20} güncelleme daha var.");
            if (mode == "listele")
            {
                result.SummaryLines.Add((type == "Driver" ? "Suruculer" : "WinUpdate") + $"|S|{titles.Count} {label.ToLowerInvariant()} güncellemesi listelendi; kurulum kapalı.");
                return;
            }

            if (Convert.ToInt32(selected.Count, CultureInfo.InvariantCulture) == 0)
            {
                result.SummaryLines.Add("WinUpdate|S|Defender dışında kurulacak Windows güncellemesi yok.");
                return;
            }
            token.ThrowIfCancellationRequested();
            dynamic downloader = session.CreateUpdateDownloader();
            downloader.Updates = selected;
            dynamic downloadResult = downloader.Download();
            var downloadCode = Convert.ToInt32(downloadResult.ResultCode, CultureInfo.InvariantCulture);
            if (downloadCode is < 2 or > 3) throw new InvalidOperationException($"Güncelleme indirmesi başarısız (sonuç {downloadCode}).");
            token.ThrowIfCancellationRequested();
            dynamic installer = session.CreateUpdateInstaller();
            installer.Updates = selected;
            dynamic installResult = installer.Install();
            var installCode = Convert.ToInt32(installResult.ResultCode, CultureInfo.InvariantCulture);
            var reboot = (bool)installResult.RebootRequired;
            result.RebootRequired |= reboot;
            var key = type == "Driver" ? "Suruculer" : "WinUpdate";
            result.SummaryLines.Add($"{key}|{(installCode is 2 or 3 ? "S" : "W")}|{titles.Count} {label.ToLowerInvariant()} güncellemesi işlendi{(reboot ? "; yeniden başlatma gerekiyor" : "")}.");
            result.Details.Add($"{label} kurulum sonucu: {installCode}; yeniden başlatma gerekiyor: {(reboot ? "evet" : "hayır")}.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            result.Details.Add(label + " güncelleme adımı çalıştırılamadı: " + exception.Message);
            result.SummaryLines.Add((type == "Driver" ? "Suruculer" : "WinUpdate") + "|W|" + label + " güncellemesi tamamlanamadı; ayrıntılara bakın.");
        }
    }

    public static void UpdateApplications(
        MaintenanceSettings settings,
        MaintenanceResult result,
        CancellationToken token,
        Action<string>? progress = null,
        IReadOnlyCollection<string>? onlyPackageIds = null)
    {
        if (!settings.UygulamalariOtomatikGuncelle)
        {
            result.Details.Add("WinGet uygulama güncellemeleri ayarlardan kapalı.");
            result.SummaryLines.Add("Uygulamalar|S|Uygulama güncellemeleri kapalı.");
            progress?.Invoke("Uygulama güncellemeleri ayarlardan kapalı.");
            return;
        }
        if (!DownloadsAllowed(settings, "WinGet uygulamaları", result))
        {
            progress?.Invoke("Ağ koşulları nedeniyle uygulama güncellemesi başlatılmadı.");
            return;
        }
        var winget = FindWinget();
        if (winget is null)
        {
            result.Details.Add("WinGet bulunamadı; Microsoft Store'dan App Installer yükleyin.");
            result.SummaryLines.Add("Uygulamalar|W|WinGet bulunamadı.");
            progress?.Invoke("WinGet bulunamadı; App Installer kurulumunu kontrol edin.");
            return;
        }
        if (SystemStatus.GetSystemDriveSpace() is { } systemDrive && systemDrive.FreeBytes < 10L * 1024 * 1024 * 1024)
        {
            var free = MaintenanceResult.FormatBytes(systemDrive.FreeBytes);
            result.Details.Add($"Güncelleme öncesi uyarı: {systemDrive.Root} sürücüsünde yalnızca {free} boş; uygulama güncellemeleri ek alan gerektirebilir.");
            result.SummaryLines.Add("Uygulamalar|W|Sistem sürücüsünde 10 GB'dan az boş alan var; güncellemeler yine de denenecek.");
            progress?.Invoke($"Uyarı: sistem sürücüsünde {free} boş alan var.");
        }
        progress?.Invoke("WinGet güncellenebilir uygulamaları denetliyor...");
        ProcessOutput listing;
        var listingAttempts = 0;
        try
        {
            listing = ReadAppUpgradeListing(winget, settings, token, progress, "güncelleme listesi", out listingAttempts);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            var diagnosis = WingetFailureDiagnostics.Describe(exception.Message, listingAttempts, exception is TimeoutException);
            result.Details.Add("WinGet güncelleme listesi alınamadı. " + diagnosis + " WinGet ayrıntısı: " + exception.Message);
            result.SummaryLines.Add("Uygulamalar|W|WinGet güncelleme listesi alınamadı.");
            progress?.Invoke("WinGet güncelleme listesi alınamadı. " + diagnosis);
            return;
        }
        if (listing.ExitCode != 0)
        {
            var failureText = string.Join(Environment.NewLine, new[] { listing.Error, listing.Output }.Where(value => !string.IsNullOrWhiteSpace(value)));
            var message = Tail(failureText);
            var diagnosis = WingetFailureDiagnostics.Describe(failureText, listingAttempts);
            result.Details.Add($"WinGet uygulama listesi okunamadı. {diagnosis} WinGet ayrıntısı: {message}");
            result.SummaryLines.Add("Uygulamalar|W|WinGet uygulama listesi okunamadı.");
            progress?.Invoke("WinGet uygulama listesi okunamadı. " + diagnosis);
            return;
        }

        var parsedUpdates = WingetTableParser.ParseUpgrades(listing.Output, out var tableFound, out var rejectedRows);
        parsedUpdates = SuppressRecentlyCompletedUnknownUpdates(parsedUpdates);
        if (rejectedRows > 0)
        {
            result.Details.Add($"WinGet tablosundaki {rejectedRows} satır geçerli paket kimliği ve sürüm alanları taşımadığı için atlandı.");
            progress?.Invoke($"WinGet çıktısındaki {rejectedRows} hatalı satır atlandı; yalnızca doğrulanan paketler değerlendirilecek.");
        }
        if (!tableFound && !IsNoWingetUpdatesMessage(listing.Output))
        {
            result.Details.Add("WinGet çıktısında güncelleme tablosu tanınmadı; yanlış bir uygulamanın güncellenmemesi için işlem durduruldu.");
            result.SummaryLines.Add("Uygulamalar|W|WinGet çıktısı güvenle okunamadı; güncelleme başlatılmadı.");
            progress?.Invoke("WinGet uygulama listesi tanınamadı; güvenlik için güncelleme başlatılmadı.");
            return;
        }
        if (parsedUpdates.Count == 0 && rejectedRows > 0)
        {
            result.Details.Add("WinGet güncelleme satırları güvenli biçimde çözümlenemedi; yanlış uygulama seçilmemesi için güncelleme başlatılmadı.");
            result.SummaryLines.Add("Uygulamalar|W|WinGet güncelleme listesi güvenle okunamadı.");
            progress?.Invoke("WinGet listesi doğrulanamadı; güncelleme başlatılmadı.");
            return;
        }

        var requestedIds = onlyPackageIds is null ? null : onlyPackageIds.Where(WingetTableParser.IsPackageId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var listedIds = parsedUpdates.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (requestedIds is not null)
            foreach (var missingId in requestedIds.Where(id => !listedIds.Contains(id)))
                RecordAppUpdateOutcome(result, missingId, missingId, "", "", "NotAvailable", "WinGet bu paketi artık güncellenecekler listesinde göstermiyor.");

        var excludedUpdates = parsedUpdates.Where(item => settings.UygulamaHaricListesi.Contains(item.Id, StringComparer.OrdinalIgnoreCase))
            .Where(item => requestedIds is null || requestedIds.Contains(item.Id)).ToArray();
        foreach (var update in excludedUpdates)
            RecordAppUpdateOutcome(result, update.Id, update.Name, update.Current, update.Available, "Skipped", "Paket dışlama listesinde.");

        var sourceFiltered = parsedUpdates
            .Where(item => !settings.UygulamaHaricListesi.Contains(item.Id, StringComparer.OrdinalIgnoreCase))
            .Where(item => requestedIds is null || requestedIds.Contains(item.Id))
            .Where(item => !settings.MicrosoftUygulamalari && (item.Source.Equals("msstore", StringComparison.OrdinalIgnoreCase) || item.Id.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        foreach (var update in sourceFiltered)
            RecordAppUpdateOutcome(result, update.Id, update.Name, update.Current, update.Available, "Skipped", "Microsoft/Store güncellemeleri ayarlarda kapalı.");

        var unknownFiltered = parsedUpdates
            .Where(item => !settings.UygulamaHaricListesi.Contains(item.Id, StringComparer.OrdinalIgnoreCase))
            .Where(item => settings.MicrosoftUygulamalari || (!item.Source.Equals("msstore", StringComparison.OrdinalIgnoreCase) && !item.Id.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)))
            .Where(item => requestedIds is null || requestedIds.Contains(item.Id))
            .Where(item => !settings.BilinmeyenSurumluleriDeGuncelle && item.Current.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        foreach (var update in unknownFiltered)
            RecordAppUpdateOutcome(result, update.Id, update.Name, update.Current, update.Available, "Skipped", "Kurulu sürüm Unknown olduğu ve bu ayar kapalı olduğu için atlandı.");

        var updates = parsedUpdates.Where(item => !settings.UygulamaHaricListesi.Contains(item.Id, StringComparer.OrdinalIgnoreCase))
            .Where(item => settings.MicrosoftUygulamalari || (!item.Source.Equals("msstore", StringComparison.OrdinalIgnoreCase) && !item.Id.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)))
            .Where(item => settings.BilinmeyenSurumluleriDeGuncelle || !item.Current.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            .Where(item => requestedIds is null || requestedIds.Contains(item.Id))
            .ToArray();
        if (updates.Length == 0)
        {
            result.Details.Add("Dışlama ve kaynak ayarlarından sonra güncellenecek WinGet uygulaması bulunamadı.");
            result.SummaryLines.Add("Uygulamalar|S|Dışlama listesi dahilinde güncellenecek uygulama yok.");
            progress?.Invoke("Güncellenecek uygun uygulama bulunamadı.");
            return;
        }

        var success = 0;
        var restartRequiredCount = 0;
        var skipped = 0;
        for (var updateIndex = 0; updateIndex < updates.Length; updateIndex++)
        {
            var update = updates[updateIndex];
            var progressPrefix = $"[{updateIndex + 1}/{updates.Length}]";
            token.ThrowIfCancellationRequested();
            progress?.Invoke($"{progressPrefix} Güncelleniyor: {update.Name} ({update.Current} → {update.Available})");
            var processNames = GetPackageProcessNames(update.Id, update.Name);
            var openProcesses = GetMatchingProcesses(processNames, null);
            var wasOpenBeforeUpdate = openProcesses.Length > 0;
            var originalProcessIds = openProcesses.Select(process => process.Id).ToHashSet();
            var reopenPaths = openProcesses.Select(GetProcessPath).Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (openProcesses.Length > 0)
            {
                if (settings.KapatilmayacakUygulamalar.Contains(update.Id, StringComparer.OrdinalIgnoreCase))
                {
                    const string reason = "Uygulama açık ve korunan uygulamalar listesinde.";
                    result.Details.Add($"{update.Name}: açık ve kapatılmayacak uygulamalar listesinde olduğu için atlandı.");
                    RecordAppUpdateOutcome(result, update.Id, update.Name, update.Current, update.Available, "Skipped", reason);
                    DisposeProcesses(openProcesses);
                    skipped++;
                    progress?.Invoke($"{progressPrefix} Atlandı: {update.Name} (kapatılmayacak uygulamalar listesinde)");
                    continue;
                }
                if (!settings.AcikUygulamalariKapat)
                {
                    result.Details.Add($"{update.Name}: uygulama açık olduğu ve otomatik kapatma kapalı olduğu için atlandı.");
                    RecordAppUpdateOutcome(result, update.Id, update.Name, update.Current, update.Available, "Skipped", "Uygulama açık; otomatik kapatma ayarı kapalı.");
                    DisposeProcesses(openProcesses);
                    skipped++;
                    progress?.Invoke($"{progressPrefix} Atlandı: {update.Name} (uygulama açık)");
                    continue;
                }
                CloseProcesses(openProcesses, settings.ZorlaKapat);
                var stillOpen = openProcesses.Count(process => IsRunning(process));
                DisposeProcesses(openProcesses);
                if (stillOpen > 0)
                {
                    result.Details.Add($"{update.Name}: güncelleme için uygulama kapatılamadı; atlandı.");
                    RecordAppUpdateOutcome(result, update.Id, update.Name, update.Current, update.Available, "Skipped", "Güncelleme için uygulama kapatılamadı.");
                    skipped++;
                    progress?.Invoke($"{progressPrefix} Atlandı: {update.Name} (uygulama kapatılamadı)");
                    continue;
                }
                result.Details.Add($"{update.Name}: açık uygulama güncelleme öncesi kapatıldı.");
            }

            var args = new List<string> { "upgrade", "--id", update.Id, "--exact", "--accept-source-agreements", "--accept-package-agreements", "--disable-interactivity", "--silent" };
            if (settings.BilinmeyenSurumluleriDeGuncelle) args.Add("--include-unknown");
            var timeout = TimeSpan.FromMinutes(settings.UygulamaZamanAsimiDakika);
            ProcessOutput? updated = null;
            Exception? updateFailure = null;
            var updateAttempts = 0;
            try
            {
                updated = RunCaptureWithTransientRetries(winget, args, timeout, token, progress, update.Name, out updateAttempts);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
            {
                updateFailure = exception;
            }
            finally
            {
                RestoreApplicationState(update.Name, wasOpenBeforeUpdate, processNames, originalProcessIds, reopenPaths, settings.ZorlaKapat, result);
            }

            if (updateFailure is not null)
            {
                var diagnosis = WingetFailureDiagnostics.Describe(updateFailure.Message, updateAttempts, updateFailure is TimeoutException);
                var detail = diagnosis + Environment.NewLine + "WinGet ayrıntısı:" + Environment.NewLine + FormatWingetFailureOutput(updateFailure.Message);
                result.Details.Add($"Uygulama güncellenemedi: {update.Name} ({update.Id}). {detail}");
                RecordAppUpdateOutcome(result, update.Id, update.Name, update.Current, update.Available, "Failed", detail);
                progress?.Invoke($"{progressPrefix} Güncellenemedi: {update.Name}. {diagnosis}");
                continue;
            }

            var completedOutput = updated!;
            var failureText = string.Join(Environment.NewLine, new[] { completedOutput.Error, completedOutput.Output }.Where(value => !string.IsNullOrWhiteSpace(value)));
            var reportedFailure = WingetFailureDiagnostics.IsReportedInstallationFailure(failureText);
            var restartRequired = completedOutput.ExitCode == 0 && !reportedFailure && WingetFailureDiagnostics.IsRestartRequired(failureText);
            var verificationFailure = completedOutput.ExitCode == 0 && !reportedFailure && !restartRequired && !update.Current.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
                ? VerifyKnownVersionUpdate(winget, settings, update, token, progress)
                : null;

            if (restartRequired)
            {
                restartRequiredCount++;
                var detail = WingetFailureDiagnostics.Describe(failureText, updateAttempts) + Environment.NewLine + "WinGet ayrıntısı:" + Environment.NewLine + FormatWingetFailureOutput(failureText);
                result.Details.Add($"Yeniden başlatma gerekli: {update.Name}. {detail}");
                RecordAppUpdateOutcome(result, update.Id, update.Name, update.Current, update.Available, "RestartRequired", detail);
                progress?.Invoke($"{progressPrefix} Yeniden başlatma gerekli: {update.Name}");
            }
            else if (completedOutput.ExitCode == 0 && !reportedFailure && verificationFailure is null)
            {
                success++;
                var successDetail = update.Current.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
                    ? UiTranslations.Translate("WinGet kurulumunu tamamladı; kurulu sürüm Unknown olduğu için sonuç doğrulanamadı. Aynı paket sürümü 7 gün içinde yeniden gösterilmeyecek.", settings.Language)
                    : updateAttempts > 1
                        ? $"Geçici hata sonrası {updateAttempts - 1} otomatik tekrar denemesi yapıldı; güncelleme başarıyla tamamlandı."
                        : "Güncelleme başarıyla tamamlandı.";
                result.Details.Add($"Uygulama güncellendi: {update.Name} ({update.Current} → {update.Available}). {successDetail}");
                RecordAppUpdateOutcome(result, update.Id, update.Name, update.Current, update.Available, "Updated", successDetail);
                progress?.Invoke($"{progressPrefix} Güncellendi: {update.Name}" + (updateAttempts > 1 ? $" ({updateAttempts - 1} tekrar sonrası)" : string.Empty));
            }
            else
            {
                var combinedFailure = string.Join(Environment.NewLine, new[] { failureText, verificationFailure }.Where(value => !string.IsNullOrWhiteSpace(value)));
                var message = FormatWingetFailureOutput(combinedFailure);
                var diagnosis = WingetFailureDiagnostics.Describe(combinedFailure, updateAttempts);
                var exitCode = unchecked((uint)completedOutput.ExitCode).ToString("X8", CultureInfo.InvariantCulture);
                var exitInfo = completedOutput.ExitCode == 0
                    ? "WinGet 0 çıkış kodu döndürdü ancak kurulum hatası bildirdi veya güncel sürüm doğrulanamadı."
                    : $"WinGet çıkış kodu: 0x{exitCode} ({completedOutput.ExitCode}).";
                var detail = diagnosis + Environment.NewLine + exitInfo + Environment.NewLine + "WinGet ayrıntısı:" + Environment.NewLine + message;
                result.Details.Add($"Uygulama güncellenemedi: {update.Name} ({update.Id}). {detail}");
                RecordAppUpdateOutcome(result, update.Id, update.Name, update.Current, update.Available, "Failed", detail);
                progress?.Invoke($"{progressPrefix} Güncellenemedi: {update.Name}. {diagnosis}");
            }
        }
        result.SummaryLines.Add($"Uygulamalar|{(success + skipped == updates.Length ? "S" : "W")}|WinGet uygulamaları: {success} güncellendi, {restartRequiredCount} yeniden başlatma gerekli, {skipped} atlandı; {settings.UygulamaHaricListesi.Count} paket dışlandı.");
        progress?.Invoke($"Tamamlandı: {success} güncellendi, {restartRequiredCount} yeniden başlatma gerekli, {skipped} atlandı, {updates.Length - success - restartRequiredCount - skipped} başarısız.");
    }

    private static void RecordAppUpdateOutcome(MaintenanceResult result, string id, string name, string current, string available, string status, string detail)
    {
        var outcome = new AppUpdateOutcome(DateTimeOffset.Now, id, name, current, available, status, detail);
        result.AppUpdateResults.Add(outcome);
        AppUpdateHistoryStore.Append(outcome);
    }

    private static List<WingetUpgradeEntry> SuppressRecentlyCompletedUnknownUpdates(IEnumerable<WingetUpgradeEntry> updates)
    {
        // WinGet keeps reporting Unknown-version packages even after their installer ran successfully.
        // Avoid presenting the same package/version again for a short cooldown period.
        var cutoff = DateTimeOffset.Now.AddDays(-7);
        var completed = AppUpdateHistoryStore.ReadLatest(300)
            .Where(outcome => outcome.Status == "Updated" &&
                outcome.CurrentVersion.Equals("Unknown", StringComparison.OrdinalIgnoreCase) &&
                outcome.At >= cutoff)
            .Select(outcome => (outcome.Id, outcome.AvailableVersion))
            .ToHashSet();

        return updates
            .Where(update => !update.Current.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
                !completed.Contains((update.Id, update.Available)))
            .ToList();
    }

    private static string? VerifyKnownVersionUpdate(
        string winget,
        MaintenanceSettings settings,
        WingetUpgradeEntry completedUpdate,
        CancellationToken token,
        Action<string>? progress)
    {
        ProcessOutput refreshed;
        try
        {
            refreshed = ReadAppUpgradeListing(winget, settings, token, progress, $"{completedUpdate.Name} doğrulaması", out _);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            return $"Güncelleme sonrası WinGet doğrulaması yapılamadı: {exception.Message}";
        }

        if (refreshed.ExitCode != 0) return "Güncelleme sonrası WinGet listesi doğrulanamadı: " + Tail(refreshed.Error + Environment.NewLine + refreshed.Output);
        var refreshedUpdates = WingetTableParser.ParseUpgrades(refreshed.Output, out var tableFound, out var rejectedRows);
        if (!tableFound)
        {
            if (IsNoWingetUpdatesMessage(refreshed.Output)) return null;
            return "Güncelleme sonrası WinGet listesi tanınamadı; sonuç doğrulanamadı.";
        }
        if (refreshedUpdates.Count == 0 && rejectedRows > 0)
            return "Güncelleme sonrası WinGet listesi güvenle okunamadı; sonuç doğrulanamadı.";

        var remaining = refreshedUpdates.FirstOrDefault(item => item.Id.Equals(completedUpdate.Id, StringComparison.OrdinalIgnoreCase));
        if (remaining is null || !remaining.Current.Equals(completedUpdate.Current, StringComparison.OrdinalIgnoreCase)) return null;

        return $"WinGet {completedUpdate.Id} için {completedUpdate.Current} kurulu sürümünü hâlâ gösteriyor; güncelleme tamamlanmış sayılmadı.";
    }

    public static IReadOnlyList<WingetUpgradeEntry> GetAvailableAppUpdates(MaintenanceSettings settings)
    {
        var winget = FindWinget() ?? throw new FileNotFoundException("WinGet bulunamadı. Microsoft Store'dan App Installer yükleyin.");
        var listing = ReadAppUpgradeListing(winget, settings, CancellationToken.None, null, "güncelleme önizlemesi", out var attempts);
        if (listing.ExitCode != 0)
        {
            var failureText = string.Join(Environment.NewLine, new[] { listing.Error, listing.Output }.Where(value => !string.IsNullOrWhiteSpace(value)));
            var diagnosis = WingetFailureDiagnostics.Describe(failureText, attempts);
            throw new InvalidOperationException(diagnosis + (string.IsNullOrWhiteSpace(failureText) ? string.Empty : Environment.NewLine + "WinGet ayrıntısı:" + Environment.NewLine + FormatWingetFailureOutput(failureText)));
        }

        var updates = WingetTableParser.ParseUpgrades(listing.Output, out var tableFound, out var rejectedRows);
        if (!tableFound)
        {
            if (IsNoWingetUpdatesMessage(listing.Output)) return [];
            throw new InvalidOperationException("WinGet güncelleme listesi güvenle okunamadı. Güncelleme önizlemesi açılmadı.");
        }
        if (updates.Count == 0 && rejectedRows > 0)
            throw new InvalidOperationException($"WinGet güncelleme satırları okunamadı ({rejectedRows} hatalı satır). Önizleme güvenlik için açılmadı.");
        return SuppressRecentlyCompletedUnknownUpdates(updates);
    }

    private static ProcessOutput ReadAppUpgradeListing(
        string winget,
        MaintenanceSettings settings,
        CancellationToken token,
        Action<string>? progress,
        string operationLabel,
        out int attempts)
    {
        var baseArguments = new List<string> { "upgrade", "--accept-source-agreements", "--disable-interactivity" };
        if (settings.BilinmeyenSurumluleriDeGuncelle) baseArguments.Add("--include-unknown");
        var arguments = new List<string>(baseArguments) { "--no-progress", "--output-locale", "en-US" };
        var listing = RunCaptureWithTransientRetries(winget, arguments, TimeSpan.FromMinutes(2), token, progress, operationLabel, out attempts);
        if (listing.ExitCode != 0 && IsUnsupportedWingetOutputOption(listing))
            listing = RunCaptureWithTransientRetries(winget, baseArguments, TimeSpan.FromMinutes(2), token, progress, operationLabel, out attempts);
        return listing;
    }

    private static ProcessOutput RunCaptureWithTransientRetries(
        string executable,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken token,
        Action<string>? progress,
        string operationLabel,
        out int attempts)
    {
        const int maximumAttempts = 3;
        attempts = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            attempts++;
            var output = RunCapture(executable, arguments, timeout, token);
            var message = string.Join(Environment.NewLine, new[] { output.Error, output.Output }.Where(value => !string.IsNullOrWhiteSpace(value)));
            if (output.ExitCode == 0 || attempts >= maximumAttempts || !WingetFailureDiagnostics.IsTransient(message))
                return output;

            var delaySeconds = attempts == 1 ? 2 : 5;
            progress?.Invoke($"WinGet geçici hata ({operationLabel}); {delaySeconds} sn sonra tekrar denenecek.");
            if (token.WaitHandle.WaitOne(TimeSpan.FromSeconds(delaySeconds)))
                token.ThrowIfCancellationRequested();
        }
    }

    public static void CheckUnusedApplications(MaintenanceSettings settings, MaintenanceResult result)
    {
        if (!settings.KullanilmayanUygulamalariTara || settings.KullanilmayanUygulamaGun == 0)
        {
            result.Details.Add("Kullanılmayan uygulama taraması ayarlardan kapalı.");
            result.SummaryLines.Add("Kullanilmayanlar|S|Kullanılmayan uygulama taraması kapalı.");
            return;
        }
        // Windows does not provide a reliable last-used date for every installed package.
        // Report only candidates backed by a concrete app-launch record; never infer from install date.
        var candidates = GetUnusedAppCandidates(settings.KullanilmayanUygulamaGun);
        if (candidates.Count == 0)
        {
            result.Details.Add("Windows kullanım kayıtlarında belirtilen süreden eski olduğu doğrulanabilen uygulama bulunamadı.");
            result.SummaryLines.Add("Kullanilmayanlar|S|Belirlenen süreden uzun süredir kullanılmayan doğrulanmış uygulama adayı yok.");
            return;
        }
        foreach (var candidate in candidates.Take(5))
        {
            result.Details.Add($"Kullanılmayan uygulama adayı: {candidate.Name}; son kullanım {candidate.LastUsed:dd.MM.yyyy}.");
        }
        var promptPath = Path.Combine(IdleCarePaths.UserStateDirectory, "unused-apps-last-prompt.txt");
        var canPrompt = true;
        try
        {
            if (DateTime.TryParse(File.ReadAllText(promptPath), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var lastPrompt)
                && DateTime.Now - lastPrompt.ToLocalTime() < TimeSpan.FromDays(30)) canPrompt = false;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        var prompted = 0;
        var launched = 0;
        foreach (var candidate in candidates.Take(5))
        {
            if (!canPrompt) break;
            if (candidate.ProcessNames.Any(IsProcessRunning))
            {
                result.Details.Add($"{candidate.Name}: uygulama açık olduğu için kaldırma sorusu ertelendi.");
                continue;
            }
            var answer = AskToUninstall(candidate, settings.Language);
            prompted++;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(promptPath)!);
                File.WriteAllText(promptPath, DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (!answer) continue;
            try
            {
                Process.Start(new ProcessStartInfo(candidate.Uninstaller, candidate.Arguments) { UseShellExecute = true });
                result.Details.Add($"Kaldırma programı kullanıcı onayıyla başlatıldı: {candidate.Name}.");
                launched++;
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                result.Details.Add($"{candidate.Name} kaldırma programı başlatılamadı: {exception.Message}");
            }
        }
        result.SummaryLines.Add($"Kullanilmayanlar|{(candidates.Count > 0 ? "W" : "S")}|{candidates.Count} doğrulanmış kullanılmayan uygulama adayı bulundu; {prompted} kullanıcıya soruldu, {launched} kaldırma programı açıldı.");
    }

    private static List<UnusedAppCandidate> GetUnusedAppCandidates(int days)
    {
        var cutoff = DateTime.Now.AddDays(-days);
        var roots = new[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegistryHive.CurrentUser, RegistryView.Default, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
        };
        var launchDates = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var bamPath = @"SYSTEM\CurrentControlSet\Services\bam\State\UserSettings\" + System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            using var bam = Registry.LocalMachine.OpenSubKey(bamPath);
            foreach (var name in bam?.GetValueNames() ?? [])
            {
                if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                var data = bam?.GetValue(name) as byte[];
                if (data is not { Length: >= 8 }) continue;
                var fileTime = BitConverter.ToInt64(data, 0);
                if (fileTime <= 0) continue;
                try { launchDates[name] = DateTime.FromFileTimeUtc(fileTime).ToLocalTime(); } catch (ArgumentOutOfRangeException) { }
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException) { }

        var prefetch = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch");
        try
        {
            foreach (var file in Directory.EnumerateFiles(prefetch, "*.pf", SearchOption.TopDirectoryOnly))
            {
                var name = Regex.Match(Path.GetFileName(file), @"^(.+)-[0-9A-F]+\.pf$", RegexOptions.IgnoreCase).Groups[1].Value;
                if (name.Length == 0) continue;
                if (!launchDates.TryGetValue(name + ".exe", out var last) || File.GetLastWriteTime(file) > last) launchDates[name + ".exe"] = File.GetLastWriteTime(file);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        var excluded = new Regex("Driver|Redistributable|Visual C\\+\\+|DirectX|\\.NET|WebView|Defender|Security|Framework|SDK|Update for", RegexOptions.IgnoreCase);
        var found = new Dictionary<string, UnusedAppCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, view, path) in roots)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var root = baseKey.OpenSubKey(path);
                foreach (var subName in root?.GetSubKeyNames() ?? [])
                {
                    using var app = root!.OpenSubKey(subName);
                    var name = app?.GetValue("DisplayName") as string;
                    var location = Environment.ExpandEnvironmentVariables(app?.GetValue("InstallLocation") as string ?? "").Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(name) || excluded.IsMatch(name) || string.IsNullOrWhiteSpace(location) || !Directory.Exists(location)) continue;
                    var latest = DateTime.MinValue;
                    var processNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var queue = new Queue<(string Path, int Depth)>();
                    queue.Enqueue((location, 0));
                    while (queue.Count > 0)
                    {
                        var current = queue.Dequeue();
                        try
                        {
                            foreach (var exe in Directory.EnumerateFiles(current.Path, "*.exe", SearchOption.TopDirectoryOnly))
                            {
                                var exeName = Path.GetFileName(exe);
                                if (launchDates.TryGetValue(exe, out var used) || launchDates.TryGetValue(exeName, out used))
                                {
                                    processNames.Add(Path.GetFileNameWithoutExtension(exeName));
                                    if (used > latest) latest = used;
                                }
                            }
                            if (current.Depth < 2)
                                foreach (var directory in Directory.EnumerateDirectories(current.Path, "*", SearchOption.TopDirectoryOnly).Take(200)) queue.Enqueue((directory, current.Depth + 1));
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                    if (latest == DateTime.MinValue || latest >= cutoff || processNames.Count == 0) continue;
                    if (!TryParseUninstaller(app?.GetValue("UninstallString") as string, out var uninstallPath, out var uninstallArgs)) continue;
                    found[name] = new(name, latest, uninstallPath, uninstallArgs, processNames.ToArray());
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return found.Values.OrderBy(item => item.LastUsed).ToList();
    }

    private static bool TryParseUninstaller(string? uninstallString, out string path, out string arguments)
    {
        path = "";
        arguments = "";
        if (string.IsNullOrWhiteSpace(uninstallString)) return false;
        var value = Environment.ExpandEnvironmentVariables(uninstallString.Trim());
        var match = Regex.Match(value, "^\\s*\"([^\"]+\\.exe)\"\\s*(.*)$", RegexOptions.IgnoreCase);
        if (!match.Success) match = Regex.Match(value, "^\\s*(.+?\\.exe)\\s*(.*)$", RegexOptions.IgnoreCase);
        if (!match.Success) return false;
        path = match.Groups[1].Value.Trim().Trim('"');
        arguments = match.Groups[2].Value.Trim();
        if (Path.GetFileNameWithoutExtension(path).Equals("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            var guid = Regex.Match(uninstallString, "\\{[0-9A-Fa-f-]{36}\\}");
            if (!guid.Success) return false;
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe");
            arguments = "/x " + guid.Value;
        }
        return File.Exists(path);
    }

    private static bool AskToUninstall(UnusedAppCandidate candidate, string language)
    {
        var title = UiTranslations.Translate("IdleCare · Kullanılmayan uygulama", language);
        var message = UiTranslations.Translate("'{0}' uygulaması yaklaşık {1} gündür kullanılmamış görünüyor. Kaldırma programı açılsın mı?", language)
            .Replace("{0}", candidate.Name, StringComparison.Ordinal)
            .Replace("{1}", Math.Max(0, (int)(DateTime.Now - candidate.LastUsed).TotalDays).ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal);
        var app = System.Windows.Application.Current;
        if (app is null) return false;
        return app.Dispatcher.Invoke(() => System.Windows.MessageBox.Show(app.MainWindow, message, title, System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question) == System.Windows.MessageBoxResult.Yes);
    }

    private static bool IsProcessRunning(string processName)
    {
        try { return Process.GetProcessesByName(processName).Any(process => { using (process) return !process.HasExited; }); }
        catch (InvalidOperationException) { return false; }
    }

    public static void UpdateDefender(MaintenanceSettings settings, MaintenanceResult result, CancellationToken token)
    {
        if (!DownloadsAllowed(settings, "Defender", result)) return;
        var tool = FindDefenderTool();
        if (tool is null)
        {
            result.Details.Add("Microsoft Defender komut satırı aracı bulunamadı.");
            result.SummaryLines.Add("Defender|W|Microsoft Defender aracı bulunamadı.");
            return;
        }
        var update = RunCapture(tool, ["-SignatureUpdate"], TimeSpan.FromMinutes(3), token);
        result.Details.Add(update.ExitCode == 0 ? "Microsoft Defender güvenlik tanımları güncellendi." : "Defender tanım güncellemesi tamamlanamadı: " + Tail(update.Error.Length > 0 ? update.Error : update.Output));
        result.SummaryLines.Add($"Defender|{(update.ExitCode == 0 ? "S" : "W")}|{(update.ExitCode == 0 ? "Defender güvenlik tanımları güncellendi." : "Defender tanımları güncellenemedi.")}");
    }

    public static void RunDefenderQuickScan(MaintenanceResult result, CancellationToken token)
    {
        var tool = FindDefenderTool();
        if (tool is null)
        {
            result.Details.Add("Microsoft Defender komut satırı aracı bulunamadı.");
            result.SummaryLines.Add("Defender|W|Hızlı tarama başlatılamadı.");
            return;
        }
        var scan = RunCapture(tool, ["-Scan", "-ScanType", "1"], TimeSpan.FromMinutes(45), token);
        result.Details.Add(scan.ExitCode == 0 ? "Microsoft Defender hızlı taraması tamamlandı." : "Defender hızlı taraması tamamlanamadı: " + Tail(scan.Error.Length > 0 ? scan.Error : scan.Output));
        result.SummaryLines.Add($"Defender|{(scan.ExitCode == 0 ? "S" : "W")}|{(scan.ExitCode == 0 ? "Defender hızlı taraması tamamlandı." : "Defender hızlı taraması başarısız oldu.")}");
    }

    public static void RunHeavyCleanup(MaintenanceSettings settings, MaintenanceResult result, CancellationToken token)
    {
        if (!settings.EskiBilesenleriTemizle)
        {
            result.Details.Add("DISM eski bileşen temizliği ayarlardan kapalı.");
            result.SummaryLines.Add("Agir|S|DISM bileşen temizliği kapalı.");
            return;
        }
        if (!IsAdministrator())
        {
            result.Details.Add("DISM bileşen temizliği için Yönetici izni gerekiyor; bu adım atlandı.");
            result.SummaryLines.Add("Agir|W|DISM bileşen temizliği Yönetici izni olmadığı için atlandı.");
            return;
        }
        var health = RunCapture("dism.exe", ["/Online", "/Cleanup-Image", "/ScanHealth", "/English"], TimeSpan.FromMinutes(30), token);
        if (health.ExitCode != 0 || !health.Output.Contains("No component store corruption detected", StringComparison.OrdinalIgnoreCase))
        {
            result.Details.Add("DISM sağlık taraması bileşen deposunun temiz olduğunu doğrulayamadı; temizlik güvenlik için atlandı.");
            result.SummaryLines.Add("Agir|W|DISM sağlık taraması başarısız veya depo onarım gerektiriyor; temizlik atlandı.");
            return;
        }
        var args = new List<string> { "/Online", "/Cleanup-Image", "/StartComponentCleanup", "/Quiet", "/English" };
        if (settings.ResetBase) args.Add("/ResetBase");
        if (settings.ResetBase) result.Details.Add("Uyarı: ResetBase eski Windows güncellemelerini kaldırılabilir olmaktan çıkarır.");
        var cleanup = RunCapture("dism.exe", args, TimeSpan.FromMinutes(90), token);
        var success = cleanup.ExitCode == 0;
        result.Details.Add(success ? "DISM bileşen deposu temizlendi." : "DISM temizliği başarısız oldu: " + Tail(cleanup.Error.Length > 0 ? cleanup.Error : cleanup.Output));
        result.SummaryLines.Add($"Agir|{(success ? "S" : "W")}|{(success ? "DISM bileşen deposu temizlendi." : "DISM bileşen temizliği başarısız oldu.")}");
    }

    private static bool IsRebootPending() =>
        Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired") is not null
        || Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending") is not null;

    private static int ReadEventLevel(System.Xml.Linq.XElement item)
    {
        var system = item.Elements().FirstOrDefault(element => element.Name.LocalName == "System");
        return int.TryParse(system?.Elements().FirstOrDefault(element => element.Name.LocalName == "Level")?.Value, out var level) ? level : 0;
    }

    private static bool DownloadsAllowed(MaintenanceSettings settings, string component, MaintenanceResult result)
    {
        if (!settings.OlculuAgKontrolu) return true;
        var networkCost = ReadWindowsNetworkCost();
        if (networkCost is { Metered: true })
        {
            var message = string.IsNullOrWhiteSpace(networkCost.ProfileName)
                ? $"{component} indirmesi Windows bağlantıyı ölçülü veya dolaşımda olarak işaretlediği için atlandı."
                : $"{component} indirmesi '{networkCost.ProfileName}' Windows tarafından ölçülü veya dolaşımda olarak işaretlendiği için atlandı.";
            result.Details.Add(message);
            result.SummaryLines.Add($"{DownloadSummaryStep(component)}|W|{component}: Windows ölçülü/dolaşım bağlantısında indirme yapılmadı.");
            return false;
        }

        if (networkCost is not null && settings.EkOlculuAglar.Any(name => name.Equals(networkCost.ProfileName, StringComparison.OrdinalIgnoreCase)))
        {
            var message = $"{component} indirmesi '{networkCost.ProfileName}' kullanıcı listesindeki hotspot/ölçülü ağ olduğu için atlandı.";
            result.Details.Add(message);
            result.SummaryLines.Add($"{DownloadSummaryStep(component)}|W|{component}: kullanıcı tarafından ölçülü işaretlenen ağda indirme yapılmadı.");
            return false;
        }

        if (networkCost is null)
        {
            result.Details.Add($"{component} indirmesi, Windows ağ maliyeti doğrulanamadığı için güvenlik amacıyla atlandı.");
            result.SummaryLines.Add($"{DownloadSummaryStep(component)}|W|{component}: bağlantı maliyeti doğrulanamadı, indirme güvenlik için durduruldu.");
            return false;
        }
        return true;
    }

    private static string DownloadSummaryStep(string component) => component switch
    {
        "Sürücü" => "Suruculer", "Windows Update" => "WinUpdate", "Defender" => "Defender", _ => "Uygulamalar"
    };

    private static NetworkCost? ReadWindowsNetworkCost()
    {
        const string script = "Add-Type -AssemblyName System.Runtime.WindowsRuntime -ErrorAction SilentlyContinue; $p=[Windows.Networking.Connectivity.NetworkInformation,Windows,ContentType=WindowsRuntime]::GetInternetConnectionProfile(); if($null -eq $p){'NO_PROFILE'}else{$c=$p.GetConnectionCost();$m=($c.NetworkCostType.ToString() -ne 'Unrestricted') -or $c.Roaming -or $c.OverDataLimit -or $c.BackgroundDataUsageRestricted; if($m){'METERED|'+$p.ProfileName}else{'UNMETERED|'+$p.ProfileName}}";
        try
        {
            var output = RunCapture("powershell.exe", ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", script], TimeSpan.FromSeconds(12), CancellationToken.None);
            if (output.ExitCode != 0) return null;
            var line = output.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault(value => value is "NO_PROFILE" or "METERED" || value.StartsWith("METERED|", StringComparison.Ordinal) || value == "UNMETERED" || value.StartsWith("UNMETERED|", StringComparison.Ordinal));
            if (line is null) return null;
            if (line == "NO_PROFILE") return new NetworkCost(true, string.Empty);
            var pieces = line.Split('|', 2);
            return new NetworkCost(pieces[0] == "METERED", pieces.Length > 1 ? pieces[1].Trim() : string.Empty);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            return null;
        }
    }

    private static HashSet<string> GetPackageProcessNames(string packageId, string name)
    {
        var known = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["OBSProject.OBSStudio"] = ["obs64", "obs32", "obs"], ["Roblox.Roblox"] = ["RobloxPlayerBeta", "RobloxPlayerLauncher", "RobloxStudioBeta"],
            ["Microsoft.Teams"] = ["ms-teams", "teams"], ["Spotify.Spotify"] = ["spotify"], ["Discord.Discord"] = ["discord"],
            ["EpicGames.EpicGamesLauncher"] = ["epicgameslauncher", "epicwebhelper"], ["Valve.Steam"] = ["steam", "steamwebhelper"],
            ["Google.Chrome"] = ["chrome"], ["Mozilla.Firefox"] = ["firefox"], ["BraveSoftware.BraveBrowser"] = ["brave"],
            ["Microsoft.Edge"] = ["msedge"], ["Telegram.TelegramDesktop"] = ["telegram"], ["WhatsApp.WhatsApp"] = ["whatsapp"],
            ["Microsoft.VisualStudioCode"] = ["code"], ["Notepad++.Notepad++"] = ["notepad++"], ["VideoLAN.VLC"] = ["vlc"],
            ["AnyDeskSoftwareGmbH.AnyDesk"] = ["anydesk"], ["TeamViewer.TeamViewer"] = ["teamviewer"], ["qBittorrent.qBittorrent"] = ["qbittorrent"],
            ["7zip.7zip"] = ["7zfm", "7zg"], ["RARLab.WinRAR"] = ["winrar"], ["Oracle.JavaRuntimeEnvironment"] = ["java", "javaw", "javaws"],
            ["Gyan.FFmpeg"] = ["ffmpeg", "ffplay", "ffprobe"]
        };
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (known.TryGetValue(packageId, out var mapped)) result.UnionWith(mapped);

        var idParts = packageId.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (idParts.Length > 0) AddProcessNameCandidate(result, idParts[^1]);

        var publisher = idParts.Length > 1 ? Regex.Replace(idParts[0], "[^A-Za-z0-9]", "") : string.Empty;
        var nameTokens = Regex.Matches(name, "[A-Za-z0-9]+")
            .Select(match => match.Value)
            .ToArray();
        for (var index = nameTokens.Length - 1; index >= 0; index--)
        {
            var token = nameTokens[index];
            if (Regex.Replace(token, "[^A-Za-z0-9]", "").Equals(publisher, StringComparison.OrdinalIgnoreCase)) continue;
            if (GenericProcessNameTokens.Contains(token)) continue;
            if (AddProcessNameCandidate(result, token)) break;
        }
        return result;
    }

    private static bool AddProcessNameCandidate(HashSet<string> candidates, string value)
    {
        var normalized = Regex.Replace(value, "[^A-Za-z0-9]", "");
        if (normalized.Length < 3 || GenericProcessNameTokens.Contains(normalized)) return false;
        candidates.Add(normalized);
        return true;
    }

    private static void RestoreApplicationState(
        string appName,
        bool wasOpenBeforeUpdate,
        HashSet<string> processNames,
        HashSet<int> originalProcessIds,
        string?[] reopenPaths,
        bool forceClose,
        MaintenanceResult result)
    {
        if (processNames.Count == 0)
        {
            result.Details.Add($"{appName}: uygulama süreci bulunamadığı için güncelleme öncesi açık/kapalı durumu doğrulanamadı.");
            return;
        }

        var matchingProcesses = GetMatchingProcesses(processNames, null);
        if (wasOpenBeforeUpdate)
        {
            var alreadyOpen = matchingProcesses.Length > 0;
            DisposeProcesses(matchingProcesses);
            if (alreadyOpen)
            {
                result.Details.Add($"{appName}: güncelleme öncesinde açıktı; açık bırakıldı.");
                return;
            }

            foreach (var path in reopenPaths)
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
                try
                {
                    using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                    if (process is not null)
                    {
                        result.Details.Add($"{appName}: güncelleme öncesinde açıktı; yeniden açıldı.");
                        return;
                    }
                }
                catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    result.Details.Add($"{appName} yeniden açılamadı: {exception.Message}");
                    return;
                }
            }

            result.Details.Add($"{appName}: güncelleme öncesinde açıktı ancak yeniden açılacak uygulama yolu bulunamadı.");
            return;
        }

        var newlyStarted = new List<Process>();
        foreach (var process in matchingProcesses)
        {
            if (originalProcessIds.Contains(process.Id)) process.Dispose();
            else newlyStarted.Add(process);
        }

        if (newlyStarted.Count == 0) return;
        CloseProcesses(newlyStarted.ToArray(), forceClose);
        var stillOpen = newlyStarted.Count(IsRunning);
        DisposeProcesses(newlyStarted);
        result.Details.Add(stillOpen == 0
            ? $"{appName}: güncelleme öncesinde kapalıydı; kapalı tutuldu."
            : $"{appName}: güncelleme öncesinde kapalıydı ancak güncelleme sonrası süreç kapatılamadı.");
    }

    private static Process[] GetMatchingProcesses(HashSet<string> candidates, HashSet<int>? excludedIds)
    {
        var matches = new List<Process>();
        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch { return []; }
        foreach (var process in processes)
        {
            try
            {
                if (process.Id == Environment.ProcessId || process.SessionId == 0 || (excludedIds?.Contains(process.Id) ?? false))
                {
                    process.Dispose();
                    continue;
                }
                var processName = Regex.Replace(process.ProcessName, "[^A-Za-z0-9]", "");
                if (candidates.Contains(processName)) matches.Add(process);
                else process.Dispose();
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                process.Dispose();
            }
        }
        return matches.DistinctBy(process => process.Id).ToArray();
    }

    private static bool HasMatchingProcesses(HashSet<string> names)
    {
        var processes = GetMatchingProcesses(names, null);
        var found = processes.Length > 0;
        DisposeProcesses(processes);
        return found;
    }

    private static string? GetProcessPath(Process process)
    {
        try { return process.MainModule?.FileName; }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }

    private static void CloseProcesses(Process[] processes, bool force)
    {
        foreach (var process in processes) { try { process.CloseMainWindow(); } catch (InvalidOperationException) { } }
        var stopAt = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < stopAt && processes.Any(IsRunning)) Thread.Sleep(300);
        if (!force) return;
        foreach (var process in processes)
        {
            try { if (!process.HasExited) process.Kill(true); }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        }
        foreach (var process in processes) { try { process.WaitForExit(3000); } catch (InvalidOperationException) { } }
    }

    private static bool IsRunning(Process process) { try { return !process.HasExited; } catch (InvalidOperationException) { return false; } }
    private static void DisposeProcesses(IEnumerable<Process> processes) { foreach (var process in processes) process.Dispose(); }

    private static bool IsUnsupportedWingetOutputOption(ProcessOutput output)
    {
        var message = output.Output + "\n" + output.Error;
        var mentionsOption = message.Contains("--no-progress", StringComparison.OrdinalIgnoreCase) ||
                             message.Contains("--output-locale", StringComparison.OrdinalIgnoreCase);
        return mentionsOption && Regex.IsMatch(message,
            @"unknown|unrecognized|unexpected|invalid|not supported|unsupported|not recognized|bilinmeyen|geçersiz|tanınmıyor|desteklenmiyor",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static bool IsNoWingetUpdatesMessage(string output) =>
        string.IsNullOrWhiteSpace(output) || Regex.IsMatch(output,
            @"No applicable upgrade found|No installed package found|Uygun yükseltme bulunamadı|Güncelleştirilecek paket bulunamadı|Yüklü paket bulunamadı",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string? FindWinget()
    {
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        if (File.Exists(local)) return local;
        foreach (var path in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(path.Trim('"'), "winget.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string? FindDefenderTool()
    {
        var roots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows Defender", "Platform")
        };
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            var direct = Path.Combine(root, "MpCmdRun.exe");
            if (File.Exists(direct)) return direct;
            try
            {
                var newest = Directory.EnumerateDirectories(root).OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault();
                if (newest is not null && File.Exists(Path.Combine(newest, "MpCmdRun.exe"))) return Path.Combine(newest, "MpCmdRun.exe");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }

    private sealed record ProcessOutput(int ExitCode, string Output, string Error);

    private static ProcessOutput RunCapture(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{Path.GetFileName(executable)} başlatılamadı.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var registration = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            catch (NotSupportedException) { }
        });
        if (!process.WaitForExit((int)Math.Min(int.MaxValue, timeout.TotalMilliseconds)))
        {
            try { process.Kill(true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            catch (NotSupportedException) { }
            throw new TimeoutException($"{Path.GetFileName(executable)} zaman sınırını aştı.");
        }
        var outputDrain = Task.WhenAll(stdout, stderr);
        if (!outputDrain.Wait(TimeSpan.FromSeconds(5)))
        {
            try { process.StandardOutput.Dispose(); } catch (IOException) { } catch (InvalidOperationException) { }
            try { process.StandardError.Dispose(); } catch (IOException) { } catch (InvalidOperationException) { }
            try { outputDrain.Wait(TimeSpan.FromSeconds(1)); } catch (AggregateException) { }
            throw new TimeoutException($"{Path.GetFileName(executable)} kapandı ancak çıktı akışı sonlanmadı.");
        }
        token.ThrowIfCancellationRequested();
        return new(process.ExitCode, stdout.Result, stderr.Result);
    }

    private static string Tail(string text) => string.Join(" ", text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).TakeLast(2)).Trim();

    private static string FormatWingetFailureOutput(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "WinGet hata ayrıntısı döndürmedi.";
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .TakeLast(8);
        var formatted = string.Join(Environment.NewLine, lines);
        return formatted.Length <= 1800 ? formatted : "…" + formatted[^1800..];
    }
    private static bool IsAdministrator() => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    private static double ElapsedDays(this DateTime date) => (DateTime.Now - date).TotalDays;
}

