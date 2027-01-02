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
    private const int WuAlreadyInstalled = 0x00240006;
    private const int RetainedIdleCareRestorePoints = 5;
    private const string RestoreFrequencyKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
    private const string RestoreFrequencyValue = "SystemRestorePointCreationFrequency";
    private sealed record UnusedAppCandidate(string Name, DateTime LastUsed, string Uninstaller, string Arguments, string[] ProcessNames);
    private sealed record NetworkCost(bool Metered, string ProfileName);
    internal sealed record RestorePointInfo(uint SequenceNumber, string Description)
    {
        public string Ticket => SequenceNumber.ToString(CultureInfo.InvariantCulture) + ":" + Description;
    }

    internal static RestorePointInfo[] OwnedPoints(IEnumerable<RestorePointInfo> points, IEnumerable<string> tickets)
    {
        var known = tickets.ToHashSet(StringComparer.Ordinal);
        return points.Where(p => known.Contains(p.Ticket) &&
            Regex.IsMatch(p.Description, @"\AIdleCare Bakım [0-9]{8}-[0-9]{6} [a-f0-9]{32}\z"))
            .OrderBy(p => p.SequenceNumber).ToArray();
    }
    private sealed record RestoreFrequencySnapshot(bool HadValue, object? Value, RegistryValueKind Kind);
    private static readonly HashSet<string> GenericProcessNameTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "app", "apps", "application", "desktop", "client", "updater", "update", "setup", "installer",
        "service", "services", "helper", "launcher", "runtime", "redistributable", "framework", "sdk",
        "driver", "x64", "x86", "win32", "win64", "stable", "beta", "preview", "enterprise",
        "community", "edition", "version", "release", "microsoft", "google", "mozilla", "adobe", "valve"
    };

    private const string RestoreOwnershipKey = @"SOFTWARE\IdleCare\RestorePoints";

    private static bool TransientRestoreError(uint code) => code is
        0x80042316 or 0x800423F3 or 0x80070425 or 1061 or 0x8001010A or 0x800706BA or 1722;

    internal static string RestoreIssue(uint code)
    {
        var message = code switch
        {
            0x80070005 or 0x80041003 or 5 => "Geri yükleme için yönetici iznini ve Sistem Koruması ilkelerini kontrol edin.",
            0x8004231F or 0x80070070 or 112 => "Geri yükleme için disk alanını ve Sistem Koruması depolama sınırını kontrol edin.",
            0x80070422 or 1058 => "Sistem Koruması ve Birim Gölge Kopyası hizmetinin etkin olduğunu kontrol edin.",
            0x80041010 or 0x8004100E => "Windows Sistem Geri Yükleme sağlayıcısı bulunamadı. Sistem Koruması'nı kontrol edin.",
            _ when TransientRestoreError(code) => "Gölge kopya hizmeti meşgul. Diğer yedekleme işlemleri bitince yeniden deneyin.",
            _ => "Geri yükleme noktası oluşturulamadı. Tanılama bölümünden Sistem Koruması'nı kontrol edin."
        };
        return $"{message} (0x{code:X8})";
    }

    private static void WaitForRestore(int delayMs, CancellationToken token)
    {
        if (delayMs > 0) token.WaitHandle.WaitOne(delayMs);
        token.ThrowIfCancellationRequested();
    }

    internal static List<RestorePointInfo>? CreateVerifiedPoint(string description, Func<uint> create,
        Func<List<RestorePointInfo>> read, CancellationToken token, int delayMs = 400)
    {
        // The SystemRestore provider can return a status or throw a COM error.
        // Retry only explicit temporary failures, never a successful request.
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            uint code;
            try { code = create(); }
            catch (COMException ex) { code = unchecked((uint)ex.ErrorCode); }
            if (code == 0) return VerifyNewRestorePoint(description, read, token, delayMs);
            token.ThrowIfCancellationRequested();
            if (!TransientRestoreError(code))
                throw new COMException(RestoreIssue(code), unchecked((int)code));
            if (attempt >= 2)
            {
                // The provider may have completed even if its reply failed. Only read
                // on the last attempt and retain the original error if nothing appears.
                return VerifyNewRestorePoint(description, read, token, delayMs)
                    ?? throw new COMException(RestoreIssue(code), unchecked((int)code));
            }
            WaitForRestore(delayMs * (attempt == 0 ? 3 : 8), token);
            // The WMI provider itself may still be restarting. Never send another
            // request until a successful read shows that the point is absent.
            List<RestorePointInfo> points;
            for (int retry = 0; ; retry++)
            {
                try { points = read(); break; }
                catch (COMException ex) when (retry < 2 && TransientRestoreError(unchecked((uint)ex.ErrorCode)))
                {
                    WaitForRestore(delayMs * (retry + 1), token);
                }
            }
            token.ThrowIfCancellationRequested();
            var matches = points.Count(p => p.Description == description);
            if (matches > 0) return matches == 1 ? points : null;
        }
    }

    internal static List<RestorePointInfo>? VerifyNewRestorePoint(string description,
        Func<List<RestorePointInfo>> read, CancellationToken token, int delayMs = 400)
    {
        // A successful CreateRestorePoint call can be throttled. Wait for the unique
        // description to become visible before allowing any destructive work.
        // Allow up to 12.8 seconds for a new point to appear on slower machines.
        const int attempts = 9;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            WaitForRestore(attempt == 0 ? 0 : Math.Min(2000, delayMs << (attempt - 1)), token);
            List<RestorePointInfo> points;
            try { points = read(); }
            catch (COMException ex) when (attempt + 1 < attempts && TransientRestoreError(unchecked((uint)ex.ErrorCode)))
            {
                continue;
            }
            token.ThrowIfCancellationRequested();
            int matches = points.Count(p => p.Description == description);
            if (matches == 1) return points;
            if (matches > 1) break;
        }
        return null;
    }

    internal static bool CanReuseRestorePoint(string description, List<RestorePointInfo> points, string[] tickets) =>
        points.Count(p => p.Description == description) == 1 &&
        OwnedPoints(points, tickets).Any(p => p.Description == description);

    internal static bool HasRestorePoint(string description)
    {
        if (!description.StartsWith("IdleCare Bakım ", StringComparison.Ordinal) || description.Length > 64) return false;
        try
        {
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)!)!;
            object services = locator.ConnectServer(".", "root\\default");
            using var ledger = Registry.LocalMachine.OpenSubKey(RestoreOwnershipKey);
            return ledger?.GetValue("Owned") is string[] tickets &&
                CanReuseRestorePoint(description, ReadSystemRestorePoints(services), tickets);
        }
        catch (Exception) { return false; } // Fall back to the normal mandatory restore point.
    }

    internal static bool NeedsUpdatePass(string step, MaintenanceSettings settings, MaintenanceResult result, CancellationToken token)
    {
        if (step is not ("WinUpdate" or "Suruculer" or "Uygulamalar")) return false;
        var label = step switch { "WinUpdate" => "Windows Update", "Suruculer" => "Sürücü", _ => "WinGet uygulamaları" };
        if (!DownloadsAllowed(settings, label, result, token)) return false;
        token.ThrowIfCancellationRequested();
        try
        {
            if (step == "Uygulamalar")
            {
                if (!settings.UygulamalariOtomatikGuncelle) return false;
                var scan = ScanAppUpdates(settings, WindowsContext.FindWinget(), null, token, null);
                foreach (var warning in scan.Warnings) result.SummaryLines.Add(step + "|W|" + warning);
                return scan.Updates.Any(app => !app.RequiresExplicitUpgrade && Eligible(settings, app));
            }
            if (IsRebootPending())
            {
                result.RestartPending = true;
                result.SummaryLines.Add(step + "|I|Windows yeniden başlatma bekliyor.");
                return false;
            }
            var type = step == "Suruculer" ? "Driver" : "Software";
            dynamic session = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session", true)!)!;
            dynamic searcher = session.CreateUpdateSearcher();
            searcher.Online = false;
            dynamic found = searcher.Search($"IsInstalled=0 and IsHidden=0 and Type='{type}'");
            if ((int)found.ResultCode != 2) return true; // The normal pass does a fresh online search.
            for (int index = 0; index < found.Updates.Count; ++index)
            {
                token.ThrowIfCancellationRequested();
                if (type == "Driver" || !IsDefenderUpdate((string)found.Updates.Item(index).Title)) return true;
            }
            return false;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            result.Details.Add(label + " · " + ex.Message);
            return true;
        }
    }

    private static bool IsDefenderUpdate(string title) =>
        Regex.IsMatch(title, "Security Intelligence|Güvenlik Zekası|Defender|Antivirus", RegexOptions.IgnoreCase);

    internal static bool Eligible(MaintenanceSettings settings, WingetUpgradeEntry item) =>
        EligibleForPreview(settings, item) && !VersionSkips.IsSkipped(settings, item);

    internal static bool EligibleForPreview(MaintenanceSettings settings, WingetUpgradeEntry item) =>
        ExclusionReason(settings, item) is null;

    private static string? ExclusionReason(MaintenanceSettings settings, WingetUpgradeEntry item)
    {
        if (item.Matches(settings.UygulamaHaricListesi)) return "Paket dışlama listesinde.";
        if (!settings.MicrosoftUygulamalari && (item.Source.Equals("msstore", StringComparison.OrdinalIgnoreCase)
            || item.Source == StoreAppUpdates.Source || item.Id.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)))
            return "Microsoft/Store güncellemeleri ayarlarda kapalı.";
        if (!settings.BilinmeyenSurumluleriDeGuncelle && item.Current.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            return "Kurulu sürüm bilinmediği için ayarlara göre atlandı.";
        return null;
    }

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
            var volume = WindowsContext.SystemVolume(Environment.SystemDirectory);
            uint enableStatus;
            try
            {
                dynamic enable = systemRestore.Methods_.Item("Enable").InParameters.SpawnInstance_();
                enable.Drive = volume;
                enableStatus = RestoreReturnCode((object)services.ExecMethod("SystemRestore", "Enable", enable));
            }
            catch (COMException ex) { enableStatus = unchecked((uint)ex.ErrorCode); }
            if (enableStatus != 0) result.Details.Add($"SystemRestore.Enable ({volume}) · 0x{enableStatus:X8}");
            token.ThrowIfCancellationRequested();
            try
            {
                restoreFrequencySnapshot = TemporarilyDisableRestorePointFrequencyLimit();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                result.Details.Add("Windows'un 24 saatlik geri yükleme noktası kısıtlaması değiştirilemedi: " + exception.Message);
            }
            dynamic input = systemRestore.Methods_.Item("CreateRestorePoint").InParameters.SpawnInstance_();
            var description = $"IdleCare Bakım {DateTime.Now:yyyyMMdd-HHmmss} {Guid.NewGuid():N}";
            input.Description = description;
            input.RestorePointType = 12; // MODIFY_SETTINGS
            input.EventType = 100; // BEGIN_SYSTEM_CHANGE
            object reader = services;
            uint Create() => RestoreReturnCode((object)services.ExecMethod("SystemRestore", "CreateRestorePoint", input));
            var points = CreateVerifiedPoint(description, Create, () => ReadSystemRestorePoints(reader), token);
            if (points is null)
            {
                result.StopForRestore(enableStatus != 0 ? RestoreIssue(enableStatus) :
                    "Yeni nokta doğrulanamadı. Tanılama bölümünden Sistem Koruması'nı ve ayrılan alanı kontrol edin.");
                return false;
            }
            token.ThrowIfCancellationRequested();
            created = true;
            result.RestorePoint = description;
            result.Details.Add("Bakım öncesinde Windows sistem geri yükleme noktası oluşturuldu.");
            ApplyRestorePointRetention(reader, result, points, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            result.StopForRestore(RestoreIssue(unchecked((uint)exception.HResult)));
            result.Details.Add("SystemRestore · " + exception.Message);
        }
        finally
        {
            if (restoreFrequencySnapshot is not null && !RestoreRestorePointFrequencyLimit(restoreFrequencySnapshot, result))
            {
                created = false;
                result.StopForRestore("Windows'un geri yükleme sıklığı ayarı geri alınamadı; bakım güvenlik için durduruldu.");
            }
        }
        return created;
    }

    private static uint RestoreReturnCode(dynamic output)
    {
        object? status = output.Properties_.Item("ReturnValue").Value;
        if (status is null) throw new InvalidDataException("SystemRestore.ReturnValue is missing.");
        return unchecked((uint)Convert.ToInt64(status, CultureInfo.InvariantCulture));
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

    private static void ApplyRestorePointRetention(object services, MaintenanceResult result, List<RestorePointInfo> points, CancellationToken token)
    {
        try
        {
            var created = points.Single(p => p.Description == result.RestorePoint);
            using var ledger = Registry.LocalMachine.CreateSubKey(RestoreOwnershipKey);
            var known = ledger.GetValue("Owned") as string[] ?? [];
            var idleCarePoints = OwnedPoints(points, known.Append(created.Ticket));
            ledger.SetValue("Owned", idleCarePoints.Select(p => p.Ticket).ToArray(), RegistryValueKind.MultiString);
            var removeCount = Math.Max(0, idleCarePoints.Length - RetainedIdleCareRestorePoints);
            var removed = new List<uint>();
            var failed = new List<uint>();
            foreach (var point in idleCarePoints.Take(removeCount))
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (!ReadSystemRestorePoints(services).Contains(point)) continue;
                    token.ThrowIfCancellationRequested();
                    RemoveSystemRestorePoint(point.SequenceNumber);
                    removed.Add(point.SequenceNumber);
                    result.Details.Add($"Geri yükleme saklama: eski IdleCare noktası kaldırıldı (SequenceNumber {point.SequenceNumber}).");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception exception)
                {
                    failed.Add(point.SequenceNumber);
                    result.Details.Add($"IdleCare geri yükleme noktası {point.SequenceNumber} silinemedi: {exception.Message}");
                }
            }
            var remainingIdleCare = idleCarePoints.Length - removed.Count;
            if (removed.Count > 0)
                ledger.SetValue("Owned", idleCarePoints.Where(p => !removed.Contains(p.SequenceNumber))
                    .Select(p => p.Ticket).ToArray(), RegistryValueKind.MultiString);
            result.Details.Add($"Geri yükleme saklama: son {RetainedIdleCareRestorePoints} IdleCare noktası korunur; Windows ve diğer uygulamaların noktalarına dokunulmaz.");
            result.SummaryLines.Add($"GeriYukleme|{(failed.Count == 0 ? "S" : "W")}|{remainingIdleCare} IdleCare geri yükleme noktası saklanıyor; diğer noktalar korunuyor{(removed.Count > 0 ? "; eski IdleCare noktaları temizlendi" : string.Empty)}.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            result.Details.Add($"Geri yükleme noktası saklama sayısı okunamadı: {exception.Message} (0x{exception.HResult:X8}).");
            result.SummaryLines.Add("GeriYukleme|W|Geri yükleme noktası oluşturuldu; saklama sayısı okunamadı.");
        }
    }

    private static List<RestorePointInfo> ReadSystemRestorePoints(dynamic services)
    {
        // Request a synchronous result. The default asynchronous WMI enumerator can
        // yield a null row for access denial and mask the actual error during release.
        dynamic collection = services.ExecQuery("SELECT SequenceNumber, Description FROM SystemRestore", "WQL", 0);
        if (collection is null) throw new InvalidDataException("SystemRestore query returned no collection.");
        var points = new List<RestorePointInfo>();
        try
        {
            foreach (dynamic point in (System.Collections.IEnumerable)collection)
            {
                if (point is null) throw new InvalidDataException("SystemRestore returned an unreadable point.");
                try
                {
                    // Read named WMI properties through SWbemPropertySet rather than late-bound instance members.
                    object? value = point.Properties_.Item("SequenceNumber").Value;
                    if (value is null) throw new InvalidDataException("SystemRestore.SequenceNumber is missing.");
                    var sequence = Convert.ToUInt32(value, CultureInfo.InvariantCulture);
                    object? description = point.Properties_.Item("Description").Value;
                    points.Add(new(sequence, Convert.ToString(description, CultureInfo.InvariantCulture) ?? string.Empty));
                }
                finally
                {
                    if (Marshal.IsComObject((object)point)) Marshal.ReleaseComObject((object)point);
                }
            }
        }
        finally
        {
            if (Marshal.IsComObject((object)collection)) Marshal.ReleaseComObject((object)collection);
        }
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
            if (IsRebootPending())
            {
                result.RestartPending = true;
                warnings.Add("Windows yeniden başlatma bekliyor.");
            }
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

    public static void UpdateWindows(MaintenanceSettings settings, MaintenanceResult result, CancellationToken token, Action<string>? progress = null)
    {
        if (!DownloadsAllowed(settings, "Windows Update", result, token)) return;
        UpdateFromWindowsUpdateAgent("Software", "Windows Update", settings.WindowsGuncelle, result, token, progress);
    }

    public static void UpdateDrivers(MaintenanceSettings settings, MaintenanceResult result, CancellationToken token, Action<string>? progress = null)
    {
        if (!DownloadsAllowed(settings, "Sürücü", result, token)) return;
        UpdateFromWindowsUpdateAgent("Driver", "Sürücü", settings.SurucuGuncelle, result, token, progress);
    }

    private static dynamic RunWindowsUpdateJob(dynamic worker, bool install, Action<string>? progress, CancellationToken token, MaintenanceResult result)
    {
        var callback = new UpdateJobCallback();
        dynamic job = install ? worker.BeginInstall(callback, callback, null) : worker.BeginDownload(callback, callback, null);
        var last = -1;
        var abortRequested = false;
        var phaseStarted = DateTimeOffset.Now;
        var clock = Stopwatch.StartNew();
        double? projection = null;
        try
        {
            while (!job.IsCompleted)
            {
                if (token.IsCancellationRequested && !abortRequested) { job.RequestAbort(); abortRequested = true; }
                try
                {
                    int value = job.GetProgress().PercentComplete;
                    if (value > last && value is >= 0 and <= 100)
                    {
                        last = value;
                        // Each Windows phase starts at zero. Ignore noisy startup samples.
                        var elapsed = clock.Elapsed.TotalSeconds;
                        if (value >= 5 && elapsed >= 3)
                        {
                            var sample = elapsed * 100 / value;
                            projection = projection is { } prior ? prior * 0.7 + sample * 0.3 : sample;
                        }
                        result.WindowsUpdate = new(install, value, phaseStarted, projection, Environment.TickCount64);
                        progress?.Invoke((install ? "Windows Update · Kurulum" : "Windows Update · İndirme") + $": %{value}");
                    }
                }
                catch (System.Runtime.InteropServices.COMException) { }
                Thread.Sleep(800);
            }
            dynamic outcome = install ? worker.EndInstall(job) : worker.EndDownload(job);
            token.ThrowIfCancellationRequested();
            return outcome;
        }
        finally
        {
            result.WindowsUpdate = null;
            job.CleanUp();
            GC.KeepAlive(callback);
        }
    }

    private static void UpdateFromWindowsUpdateAgent(string type, string label, string mode, MaintenanceResult result, CancellationToken token, Action<string>? progress)
    {
        var key = type == "Driver" ? "Suruculer" : "WinUpdate";
        if (mode == "kapali")
        {
            result.Details.Add(label + " güncellemeleri ayarlardan kapalı.");
            result.SummaryLines.Add(key + "|S|" + label + " güncellemeleri kapalı.");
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
            var searchCode = Convert.ToInt32(search.ResultCode, CultureInfo.InvariantCulture);
            if (searchCode is not (2 or 3)) throw new InvalidOperationException($"{label}: {searchCode}");
            if (searchCode == 3) result.SummaryLines.Add($"{key}|W|{label}: arama kısmen tamamlandı.");
            dynamic updates = search.Updates;
            var count = Convert.ToInt32(updates.Count, CultureInfo.InvariantCulture);
            if (count == 0)
            {
                result.Details.Add(label + " güncellemesi bulunamadı.");
                result.SummaryLines.Add(key + "|S|" + label + " güncellemesi yok.");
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
                if (type == "Software" && IsDefenderUpdate(title)) continue;
                titles.Add(title);
                if (mode != "kur") continue;
                try { if (!(bool)update.EulaAccepted) update.AcceptEula(); }
                catch (COMException ex)
                {
                    var message = $"{title} — Lisans koşulları kabul edilemedi. (0x{ex.HResult:X8})";
                    result.Details.Add(message);
                    result.SummaryLines.Add($"{key}|W|{message}");
                    continue;
                }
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
                result.SummaryLines.Add(key + $"|S|{titles.Count} {label.ToLowerInvariant()} güncellemesi listelendi; kurulum kapalı.");
                return;
            }

            if ((int)selected.Count > 0)
            {
                dynamic ready = Activator.CreateInstance(collectionType)!;
                InstallWindowsUpdates(session, selected, ready, key, label, result, token, progress);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            result.Details.Add(label + " güncelleme adımı çalıştırılamadı: " + exception.Message);
            result.SummaryLines.Add(key + "|W|" + label + " güncellemesi tamamlanamadı; ayrıntılara bakın.");
        }
    }

    private static void InstallWindowsUpdates(dynamic session, dynamic selected, dynamic ready, string key, string label,
        MaintenanceResult result, CancellationToken token, Action<string>? progress)
    {
        void Record(string title, string status, bool warning = false)
        {
            var message = $"{title} — {status}";
            result.Details.Add(message);
            result.SummaryLines.Add($"{key}|{(warning ? "W" : "S")}|{message}");
        }

        token.ThrowIfCancellationRequested();
        dynamic downloader = session.CreateUpdateDownloader();
        downloader.Updates = selected;
        dynamic download = RunWindowsUpdateJob(downloader, false, progress, token, result);
        for (var index = 0; index < (int)selected.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            dynamic update = selected.Item(index);
            dynamic outcome = download.GetUpdateResult(index);
            int hr = outcome.HResult;
            if ((bool)update.IsInstalled || hr == WuAlreadyInstalled)
                Record((string)update.Title, "Zaten yüklü.");
            else if ((bool)update.IsDownloaded)
                ready.Add(update);
            else
                Record((string)update.Title, $"İndirme tamamlanamadı. (0x{hr:X8}, {(int)outcome.ResultCode})", true);
        }

        if ((int)ready.Count == 0) return;
        token.ThrowIfCancellationRequested();
        dynamic installer = session.CreateUpdateInstaller();
        installer.Updates = ready;
        if ((bool)installer.RebootRequiredBeforeInstallation)
        {
            result.RebootRequired = true;
            for (var index = 0; index < (int)ready.Count; index++)
                Record((string)ready.Item(index).Title, "İndirildi. Kurulumdan önce Windows yeniden başlatılmalı.", true);
            return;
        }

        installer.AllowSourcePrompts = false;
        installer.ForceQuiet = true;
        progress?.Invoke(label + " · İndirme tamamlandı. Otomatik kurulum başlıyor.");
        dynamic install = RunWindowsUpdateJob(installer, true, progress, token, result);
        bool reboot = install.RebootRequired;
        result.RebootRequired |= reboot;
        var reportedRestart = false;
        for (var index = 0; index < (int)ready.Count; index++)
        {
            string title = ready.Item(index).Title;
            dynamic outcome = install.GetUpdateResult(index);
            int hr = outcome.HResult;
            int code = outcome.ResultCode;
            bool packageReboot = outcome.RebootRequired;
            reboot |= packageReboot;
            result.RebootRequired |= packageReboot;
            if (code == 2 && hr >= 0)
            {
                var status = hr == WuAlreadyInstalled ? "Zaten yüklü." : "Kuruldu.";
                if (packageReboot)
                {
                    status += " Yeniden başlatma bekleniyor.";
                    reportedRestart = true;
                }
                Record(title, status);
            }
            else
                Record(title, $"Kurulum tamamlanamadı. (0x{hr:X8}, {code})", true);
        }
        if (reboot && !reportedRestart)
            Record(label, "Yeniden başlatma bekleniyor.");
    }

    public static void UpdateApplications(
        MaintenanceSettings settings,
        MaintenanceResult result,
        CancellationToken token,
        Action<string>? progress = null,
        IReadOnlyCollection<PackageKey>? onlyPackageIds = null,
        IReadOnlyDictionary<PackageKey, string>? approvedVersions = null)
    {
        if (!settings.UygulamalariOtomatikGuncelle)
        {
            result.Details.Add("Uygulama güncellemeleri ayarlardan kapalı.");
            result.SummaryLines.Add("Uygulamalar|S|Uygulama güncellemeleri kapalı.");
            progress?.Invoke("Uygulama güncellemeleri ayarlardan kapalı.");
            return;
        }
        if (!DownloadsAllowed(settings, "WinGet uygulamaları", result, token))
        {
            progress?.Invoke("Ağ koşulları nedeniyle uygulama güncellemesi başlatılmadı.");
            return;
        }
        if (SystemStatus.GetSystemDriveSpace() is { } systemDrive && systemDrive.FreeBytes < 10L * 1024 * 1024 * 1024)
        {
            var free = MaintenanceResult.FormatBytes(systemDrive.FreeBytes);
            result.Details.Add($"Güncelleme öncesi uyarı: {systemDrive.Root} sürücüsünde yalnızca {free} boş; uygulama güncellemeleri ek alan gerektirebilir.");
            result.SummaryLines.Add("Uygulamalar|W|Sistem sürücüsünde 10 GB'dan az boş alan var; güncellemeler yine de denenecek.");
            progress?.Invoke($"Uyarı: sistem sürücüsünde {free} boş alan var.");
        }
        var scan = ScanAppUpdates(settings, WindowsContext.FindWinget(), onlyPackageIds, token, progress);
        foreach (var note in scan.Notes.Values.Distinct())
        {
            result.Details.Add(note);
            progress?.Invoke(note);
        }
        foreach (var warning in scan.Warnings)
        {
            result.Details.Add(warning);
            result.SummaryLines.Add("Uygulamalar|W|" + warning);
            progress?.Invoke(warning);
        }
        var parsedUpdates = scan.Updates;
        if (onlyPackageIds is null) parsedUpdates.RemoveAll(update => update.RequiresExplicitUpgrade);

        var requestedIds = onlyPackageIds is null ? null : onlyPackageIds.ToHashSet();
        var listedIds = parsedUpdates.Select(item => new PackageKey(item.Id, item.Source)).ToHashSet();
        if (requestedIds is not null)
            foreach (var missingId in requestedIds.Where(id => !listedIds.Contains(id)))
            {
                if (scan.Notes.TryGetValue(missingId, out var reason))
                {
                    RecordAppUpdateOutcome(result, missingId.Source, missingId.Id, missingId.Id, "", "", "Skipped", reason);
                    continue;
                }
                var error = missingId.Source switch
                {
                    StoreAppUpdates.Source => scan.StoreErrorFor(missingId.Id),
                    EpicPreviewUpdates.Source => scan.EpicWarning,
                    _ => scan.WingetWarning
                };
                RecordAppUpdateOutcome(result, missingId.Source, missingId.Id, missingId.Id, "", "", error is null ? "NotAvailable" : "Failed",
                    error ?? "Paket artık güncelleme listesinde görünmüyor.");
            }

        var (updates, excludedCount, skippedVersion) = SelectCandidates(settings, parsedUpdates, requestedIds, result, progress,
            (app, reason) => RecordAppUpdateOutcome(result, app.Source, app.Id, app.Name, app.Current, app.Available, "Skipped", reason));
        if (result.Cycle is not null && requestedIds is null && updates.Length > 0)
        {
            var backoff = UpdateBackoff.Load();
            updates = updates.Where(app =>
            {
                if (backoff.Until(app.Id, app.Source, app.Current, app.Available) is not { } until) return true;
                var notice = backoff.Notice(settings.Language, app.Name, until);
                result.SummaryLines.Add("Uygulamalar|I|" + notice);
                result.Details.Add(notice);
                progress?.Invoke(notice);
                return false;
            }).ToArray();
            if (updates.Length == 0) return;
        }
        if (updates.Length == 0)
        {
            if (requestedIds is not null && result.AppUpdateResults.Count > 0)
            {
                ReportAppSummary(result, settings.Language, progress, scan.Warnings.Any());
                return;
            }
            if (skippedVersion || scan.Warnings.Any()) return;
            result.Details.Add("Dışlama ve kaynak ayarlarından sonra güncellenecek uygulama bulunamadı.");
            result.SummaryLines.Add("Uygulamalar|S|Uygulanabilir güncelleme yok.");
            progress?.Invoke("Güncellenecek uygun uygulama bulunamadı.");
            return;
        }

        // Include manual selections resolved during the rescan. Automatic runs only count eligible packages.
        var firstResult = requestedIds is null ? result.AppUpdateResults.Count : 0;
        result.AppBatch = new AppBatchTracker(updates, result.AppUpdateResults.Count - firstResult);
        for (var updateIndex = 0; updateIndex < updates.Length; updateIndex++)
        {
            var update = updates[updateIndex];
            var progressPrefix = $"[{updateIndex + 1}/{updates.Length}]";
            token.ThrowIfCancellationRequested();
            result.AppBatch.Begin(update.Source);
            if (approvedVersions is not null &&
                (!approvedVersions.TryGetValue(new PackageKey(update.Id, update.Source), out var approved)
                    || !string.Equals(approved, update.Source == StoreAppUpdates.Source ? update.Current : update.Available, StringComparison.OrdinalIgnoreCase)))
            {
                const string reason = "Hedef sürüm önizlemeden sonra değişti. Yeni sürümü seçmek için önizlemeyi yeniden açın.";
                RecordAppUpdateOutcome(result, update.Source, update.Id, update.Name, update.Current, update.Available, "Skipped", reason);
                result.Details.Add($"{update.Name}: {reason}");
                progress?.Invoke($"{progressPrefix} {update.Name}: {reason}");
                continue;
            }
            progress?.Invoke($"{progressPrefix} Güncelleniyor: {update.Name} ({update.Current} → {update.Available})");
            if (update.Source is StoreAppUpdates.Source or EpicPreviewUpdates.Source)
            {
                var outcome = update.Source == EpicPreviewUpdates.Source
                    ? EpicPreviewUpdates.Apply(update, settings, token)
                    : StoreAppUpdates.Apply(update, settings, token);
                RecordAppUpdateOutcome(result, update.Source, update.Id, update.Name, update.Current, outcome.Version, outcome.Status, outcome.Detail);
                result.Details.Add($"{update.Name}: {outcome.Detail}");
                progress?.Invoke($"{progressPrefix} {update.Name}: {outcome.Detail}");
                continue;
            }
            var client = scan.Client ?? throw new InvalidOperationException("WinGet bulunamadı.");
            var policy = ProcessPolicy(settings, update);
            var processNames = GetPackageProcessNames(update.Id);
            var openProcesses = GetMatchingProcesses(processNames);
            var wasOpenBeforeUpdate = openProcesses.Length > 0;
            var originalProcessIds = openProcesses.Select(process => process.Id).ToHashSet();
            var reopenPaths = openProcesses.Select(GetProcessPath).Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (openProcesses.Length > 0)
            {
                if (update.Matches(settings.KapatilmayacakUygulamalar))
                {
                    const string reason = "Uygulama açık ve korunan uygulamalar listesinde.";
                    result.Details.Add($"{update.Name}: açık ve kapatılmayacak uygulamalar listesinde olduğu için atlandı.");
                    RecordAppUpdateOutcome(result, update.Source, update.Id, update.Name, update.Current, update.Available, "Skipped", reason);
                    DisposeProcesses(openProcesses);
                    progress?.Invoke($"{progressPrefix} Atlandı: {update.Name} (kapatılmayacak uygulamalar listesinde)");
                    continue;
                }
                if (!settings.AcikUygulamalariKapat)
                {
                    result.Details.Add($"{update.Name}: uygulama açık olduğu ve otomatik kapatma kapalı olduğu için atlandı.");
                    RecordAppUpdateOutcome(result, update.Source, update.Id, update.Name, update.Current, update.Available, "Skipped", "Uygulama açık; otomatik kapatma ayarı kapalı.");
                    DisposeProcesses(openProcesses);
                    progress?.Invoke($"{progressPrefix} Atlandı: {update.Name} (uygulama açık)");
                    continue;
                }
                if (!policy.Close)
                {
                    const string reason = "Uygulama eşleşmesi kesin olmadığı için kapatılmadı. Uygulamayı kapatıp yeniden deneyin.";
                    result.Details.Add($"{update.Name}: {reason}");
                    RecordAppUpdateOutcome(result, update.Source, update.Id, update.Name, update.Current, update.Available, "Skipped", reason);
                    DisposeProcesses(openProcesses);
                    progress?.Invoke($"{progressPrefix} {update.Name}: {reason}");
                    continue;
                }
                var stillOpen = CloseProcesses(openProcesses, policy.Force);
                if (stillOpen > 0)
                {
                    result.Details.Add($"{update.Name}: güncelleme için uygulama kapatılamadı; atlandı.");
                    RecordAppUpdateOutcome(result, update.Source, update.Id, update.Name, update.Current, update.Available, "Skipped", "Güncelleme için uygulama kapatılamadı.");
                    progress?.Invoke($"{progressPrefix} Atlandı: {update.Name} (uygulama kapatılamadı)");
                    continue;
                }
                result.Details.Add($"{update.Name}: açık uygulama güncelleme öncesi kapatıldı.");
            }

            // Match WinGet's normal PowerShell behavior. Forcing silent installer mode can
            // leave desktop app updates staged until a restart even when the default installer
            // can replace the app immediately. Do not pass --allow-reboot: IdleCare must never
            // restart Windows on the installer's behalf.
            var args = client.UpgradeArgs(update);
            var timeout = TimeSpan.FromMinutes(settings.UygulamaZamanAsimiDakika);
            var packageClock = Stopwatch.StartNew();
            ProcessOutput? updated = null;
            Exception? updateFailure = null;
            var updateAttempts = 0;
            var applicationRunningAfterUpdate = false;
            try
            {
                updated = RunCaptureWithTransientRetries(client.Path, args, timeout, token, progress, update.Name, out updateAttempts, result.AppBatch);
                if (UserPackageUpgrade.CanRetry(updated.ExitCode, update) && IsAdministrator())
                {
                    result.AppBatch.BeginAttempt(retry: true);
                    progress?.Invoke($"{progressPrefix} {update.Name} · Kullanıcı hesabında yeniden deneniyor.");
                    updated = UserPackageUpgrade.Retry(client, update, timeout - packageClock.Elapsed, token);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
            {
                updateFailure = exception;
            }
            finally
            {
                applicationRunningAfterUpdate = RestoreApplicationState(
                    update.Id,
                    update.Name,
                    wasOpenBeforeUpdate,
                    processNames,
                    originalProcessIds,
                    reopenPaths,
                    policy.CloseAfter,
                    result);
            }

            if (updateFailure is not null)
            {
                var diagnosis = WingetFailureDiagnostics.Describe(updateFailure.Message, updateAttempts, updateFailure is TimeoutException);
                var detail = diagnosis + Environment.NewLine + "WinGet ayrıntısı:" + Environment.NewLine + FormatWingetFailureOutput(updateFailure.Message);
                result.Details.Add($"Uygulama güncellenemedi: {update.Name} ({update.Id}). {detail}");
                RecordAppUpdateOutcome(result, update.Source, update.Id, update.Name, update.Current, update.Available, "Failed", detail);
                progress?.Invoke($"{progressPrefix} Güncellenemedi: {update.Name}. {diagnosis}");
                continue;
            }

            var failureText = string.Join(Environment.NewLine, new[] { updated!.Error, updated.Output }.Where(value => !string.IsNullOrWhiteSpace(value)));
            var reportedFailure = WingetFailureDiagnostics.IsReportedInstallationFailure(failureText);
            var windowsRestartRequired = updated.ExitCode == 0 && !reportedFailure && WingetFailureDiagnostics.IsWindowsRestartRequired(failureText);
            var applicationRestartRequired = updated.ExitCode == 0 && !reportedFailure && WingetFailureDiagnostics.IsApplicationRestartRequired(failureText);
            var verificationFailure = updated.ExitCode == 0 && !reportedFailure && !windowsRestartRequired
                ? VerifyKnownVersionUpdate(client, settings, update, token, timeout - packageClock.Elapsed)
                : null;

            if (windowsRestartRequired)
            {
                var detail = WingetFailureDiagnostics.Describe(failureText, updateAttempts) + Environment.NewLine + "WinGet ayrıntısı:" + Environment.NewLine + FormatWingetFailureOutput(failureText);
                result.Details.Add($"Yeniden başlatma gerekli: {update.Name}. {detail}");
                RecordAppUpdateOutcome(result, update.Source, update.Id, update.Name, update.Current, update.Available, "WindowsRestartRequired", detail);
                progress?.Invoke($"{progressPrefix} Windows yeniden başlatması gerekiyor: {update.Name}");
            }
            else if (updated.ExitCode == 0 && !reportedFailure && verificationFailure is not null)
            {
                RecordAppUpdateOutcome(result, update.Source, update.Id, update.Name, update.Current, update.Available, "Unverified", verificationFailure);
                result.Details.Add(update.Name + ": " + verificationFailure);
                progress?.Invoke($"{progressPrefix} {update.Name}: {verificationFailure}");
            }
            else if (updated.ExitCode == 0 && !reportedFailure && (applicationRestartRequired || (wasOpenBeforeUpdate && !applicationRunningAfterUpdate)))
            {
                if (!wasOpenBeforeUpdate && !applicationRunningAfterUpdate)
                {
                    var detail = "Güncelleme yüklendi. Uygulama önceden kapalıydı; kapalı bırakıldı ve yeni sürüm bir sonraki açılışta kullanılacak. Bilgisayarı yeniden başlatmanız gerekmiyor.";
                    result.Details.Add($"{update.Name}: {detail}");
                    RecordAppUpdateOutcome(result, update.Source, update.Id, update.Name, update.Current, update.Available, "Updated", detail);
                    progress?.Invoke($"{progressPrefix} Güncellendi: {update.Name} (bilgisayar yeniden başlatılmadan)");
                }
                else if (applicationRunningAfterUpdate)
                {
                    var detail = wasOpenBeforeUpdate
                        ? "Güncelleme yüklendi ve uygulama otomatik olarak yeniden açıldı. Bilgisayarı yeniden başlatmanız gerekmiyor."
                        : "Güncelleme yüklendi. Uygulama şu anda açık.";
                    result.Details.Add($"{update.Name}: {detail}");
                    RecordAppUpdateOutcome(result, update.Source, update.Id, update.Name, update.Current, update.Available, "Updated", detail);
                    progress?.Invoke($"{progressPrefix} Güncellendi: {update.Name}. {detail}");
                }
                else
                {
                    var detail = "Güncelleme yüklendi ancak uygulama otomatik olarak yeniden açılamadı. Yalnızca uygulamayı açmanız gerekiyor; bilgisayarı yeniden başlatmanız gerekmiyor.";
                    result.Details.Add($"{update.Name}: {detail}");
                    RecordAppUpdateOutcome(result, update.Source, update.Id, update.Name, update.Current, update.Available, "ApplicationOpenRequired", detail);
                    progress?.Invoke($"{progressPrefix} Uygulama yeniden açılmalı: {update.Name}");
                }
            }
            else if (updated.ExitCode == 0 && !reportedFailure && verificationFailure is null)
            {
                var successDetail = updateAttempts > 1
                        ? $"Geçici hata sonrası {updateAttempts - 1} otomatik tekrar denemesi yapıldı; güncelleme başarıyla tamamlandı."
                        : "Güncelleme başarıyla tamamlandı.";
                result.Details.Add($"Uygulama güncellendi: {update.Name} ({update.Current} → {update.Available}). {successDetail}");
                RecordAppUpdateOutcome(result, update.Source, update.Id, update.Name, update.Current, update.Available, "Updated", successDetail);
                progress?.Invoke($"{progressPrefix} Güncellendi: {update.Name}" + (updateAttempts > 1 ? $" ({updateAttempts - 1} tekrar sonrası)" : string.Empty));
            }
            else
            {
                var combinedFailure = string.Join(Environment.NewLine, new[] { failureText, verificationFailure }.Where(value => !string.IsNullOrWhiteSpace(value)));
                var message = FormatWingetFailureOutput(combinedFailure);
                var diagnosis = WingetFailureDiagnostics.Describe($"0x{updated.ExitCode:X8} " + combinedFailure, updateAttempts);
                var exitCode = unchecked((uint)updated.ExitCode).ToString("X8", CultureInfo.InvariantCulture);
                var exitInfo = updated.ExitCode == 0
                    ? "WinGet 0 çıkış kodu döndürdü ancak kurulum hatası bildirdi veya güncel sürüm doğrulanamadı."
                    : $"WinGet çıkış kodu: 0x{exitCode} ({updated.ExitCode}).";
                var detail = diagnosis + Environment.NewLine + exitInfo + Environment.NewLine + "WinGet ayrıntısı:" + Environment.NewLine + message;
                result.Details.Add($"Uygulama güncellenemedi: {update.Name} ({update.Id}). {detail}");
                RecordAppUpdateOutcome(result, update.Source, update.Id, update.Name, update.Current, update.Available, "Failed", detail);
                progress?.Invoke($"{progressPrefix} Güncellenemedi: {update.Name}. {diagnosis}");
            }
        }
        ReportAppSummary(result, settings.Language, progress, scan.Warnings.Any(), firstResult,
            requestedIds is null ? excludedCount : 0);
    }

    internal static void ReportAppSummary(MaintenanceResult result, string language, Action<string>? progress,
        bool scanWarning, int firstResult = 0, int excludedCount = 0)
    {
        var summary = new AppUpdateSummary(result.AppUpdateResults.Skip(firstResult));
        var batchSummary = summary.Format(language);
        if (excludedCount > 0)
            batchSummary += $" · {excludedCount}" + UiTranslations.Translate(" paket dışlandı", language);
        var batchWarning = scanWarning || summary.Latest.Any(item => item.Status != "Updated");
        result.SummaryLines.Add($"Uygulamalar|{(batchWarning ? "W" : "S")}|{batchSummary}");
        progress?.Invoke(batchSummary);
    }

    internal static (WingetUpgradeEntry[] Updates, int Excluded, bool SkippedVersion) SelectCandidates(
        MaintenanceSettings settings, List<WingetUpgradeEntry> parsedUpdates, HashSet<PackageKey>? requestedIds,
        MaintenanceResult result, Action<string>? progress, Action<WingetUpgradeEntry, string> recordSkip)
    {
        var updates = new List<WingetUpgradeEntry>();
        int excluded = 0;
        bool skippedVersion = false;
        foreach (var app in parsedUpdates)
        {
            if (requestedIds is not null && !requestedIds.Contains(new PackageKey(app.Id, app.Source))) continue;
            var reason = ExclusionReason(settings, app);
            var versionOnly = reason is null && VersionSkips.IsSkipped(settings, app);
            if (reason is null && !versionOnly)
            {
                updates.Add(app);
                continue;
            }

            reason = UiTranslations.Translate(reason ?? "Bu sürüm tercihinizle atlandı.", settings.Language);
            if (requestedIds is not null)
            {
                // Explicitly selected packages need a result even if the rescan ruled them out.
                recordSkip(app, reason);
                continue;
            }

            // Preferences are not attempts. Keep them out of batch percentages and retry history.
            var note = $"{app.Name} ({app.Available}) · {reason}";
            result.Details.Add(note);
            if (!versionOnly) { excluded++; continue; }
            skippedVersion = true;
            result.SummaryLines.Add("Uygulamalar|I|" + note);
            progress?.Invoke(note);
        }
        return (updates.ToArray(), excluded, skippedVersion);
    }

    private static void RecordAppUpdateOutcome(MaintenanceResult result, string source, string id, string name, string current, string available, string status, string detail)
    {
        var outcome = new AppUpdateOutcome(DateTimeOffset.Now, id, name, current, available, status, detail, source);
        if (result.AppBatch is { } batch) outcome = batch.Finish(outcome);
        result.AppUpdateResults.Add(outcome);
        AppUpdateHistoryStore.Append(outcome);
    }

    private static List<WingetUpgradeEntry> SuppressRecentlyCompletedUpdates(IEnumerable<WingetUpgradeEntry> updates)
        => FilterRecentUpdates(updates, AppUpdateHistoryStore.ReadLatest(300), DateTimeOffset.Now);

    internal static List<WingetUpgradeEntry> FilterRecentUpdates(IEnumerable<WingetUpgradeEntry> updates,
        IEnumerable<AppUpdateOutcome> newestFirst, DateTimeOffset now)
    {
        // Keep file order even if two attempts have the same timestamp. A newer failure
        // invalidates the older success. A clock correction must not extend the cooldown.
        var latest = new Dictionary<PackageKey, AppUpdateOutcome>();
        foreach (var attempt in newestFirst)
        {
            // A rescan can record a skipped or missing package without running its installer.
            if (attempt.IsSkipped) continue;
            latest.TryAdd(new(attempt.Id, attempt.Source), attempt);
        }

        return updates.Where(update =>
        {
            if (!latest.TryGetValue(new(update.Id, update.Source), out var attempt) || !attempt.IsUpdated || attempt.At > now)
                return true;
            var unknown = update.Current.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
            return now - attempt.At > (unknown ? TimeSpan.FromDays(7) : TimeSpan.FromMinutes(10))
                || !attempt.AvailableVersion.Equals(update.Available, StringComparison.OrdinalIgnoreCase)
                || (!unknown && !attempt.CurrentVersion.Equals(update.Current, StringComparison.OrdinalIgnoreCase));
        }).ToList();
    }

    private static string? VerifyKnownVersionUpdate(
        WinGetClient client,
        MaintenanceSettings settings,
        WingetUpgradeEntry completedUpdate,
        CancellationToken token,
        TimeSpan remaining)
    {
        try
        {
            if (WingetCompatibility.Check(completedUpdate) == WingetCompatibility.AudioNotice) return null;
            if (remaining <= TimeSpan.Zero) return "Kurulum tamamlandı ancak doğrulama süresi doldu.";
            var check = RunCapture(client.Path, client.VerifyArgs(completedUpdate), remaining < TimeSpan.FromSeconds(30) ? remaining : TimeSpan.FromSeconds(30), token);
            if (check.ExitCode == 0 && ConfirmsInstalledVersion(check.Output, settings, completedUpdate)) return null;
            return "Kurulum tamamlandı ancak hedef sürüm doğrulanamadı: " + completedUpdate.Available;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            return "Kurulum tamamlandı ancak hedef sürüm doğrulanamadı: " + ex.Message;
        }
    }

    internal static bool ConfirmsInstalledVersion(string output, MaintenanceSettings settings, WingetUpgradeEntry target)
    {
        // VerifyArgs scopes the query to one source, which WinGet may omit from the table.
        var found = false;
        foreach (var row in WingetTableParser.Parse(output, settings, target.Source))
        {
            if (!row.Id.Equals(target.Id, StringComparison.OrdinalIgnoreCase)
                || !row.Source.Equals(target.Source, StringComparison.OrdinalIgnoreCase)) continue;
            if (!VersionsMatch(row.Version, target.Available)) return false;
            found = true;
        }
        return found;
    }

    private static bool VersionsMatch(string actual, string target)
    {
        if (actual.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) return false;
        if (actual.Equals(target, StringComparison.OrdinalIgnoreCase)) return true;
        return Version.TryParse(actual, out var a) && Version.TryParse(target, out var b)
            && a.Major == b.Major && a.Minor == b.Minor && Math.Max(0, a.Build) == Math.Max(0, b.Build)
            && Math.Max(0, a.Revision) == Math.Max(0, b.Revision);
    }

    internal sealed record AppUpdateScan(List<WingetUpgradeEntry> Updates, string? WingetWarning, string? StoreWarning)
    {
        public WinGetClient? Client { get; init; }
        public Dictionary<PackageKey, string> Notes { get; init; } = new();
        public string? EpicWarning { get; init; }
        public HashSet<string>? UnavailableStorePackages { get; init; }
        private const string StoreIssue = "Microsoft Store güncelleme durumu doğrulanamadı. ";
        internal string? StoreErrorFor(string id) =>
            UnavailableStorePackages?.Contains(id) == true ? StoreIssue + id : StoreWarning;
        public IEnumerable<string> Warnings => new[] { WingetWarning, StoreWarning, EpicWarning,
            UnavailableStorePackages is { Count: > 0 } failed ? StoreIssue + string.Join(", ", failed) : null }.OfType<string>();
    }

    public static AppUpdateScan GetAvailableAppUpdates(MaintenanceSettings settings) =>
        ScanAppUpdates(settings, WindowsContext.FindWinget(), null, CancellationToken.None, null);

    private static AppUpdateScan ScanAppUpdates(MaintenanceSettings settings, string? winget,
        IReadOnlyCollection<PackageKey>? requested, CancellationToken token, Action<string>? progress)
    {
        var updates = new List<WingetUpgradeEntry>();
        var notes = new Dictionary<PackageKey, string>();
        string? wingetWarning = null, storeWarning = null, epicWarning = null;
        WinGetClient? client = null;
        HashSet<string>? unavailableStorePackages = null;
        if (requested is null || requested.Any(key => key.Source is not (StoreAppUpdates.Source or EpicPreviewUpdates.Source)))
        {
            progress?.Invoke("WinGet güncellenebilir uygulamaları denetliyor...");
            try
            {
                if (winget is null) throw new FileNotFoundException("WinGet bulunamadı.");
                var listing = ReadAppUpgradeListing(winget, settings, token, progress, out wingetWarning, out client);
                var rows = WingetTableParser.ParseUpgrades(listing.Output, out var tableFound, out var rejected);
                if (!tableFound && !IsNoWingetUpdatesMessage(listing.Output))
                    throw new InvalidDataException("WinGet çıktısı güvenle okunamadı.");
                if (rejected > 0) wingetWarning = (wingetWarning is null ? "" : wingetWarning + " ") + $"WinGet: {rejected} güncelleme satırı okunamadı.";
                foreach (var row in SuppressRecentlyCompletedUpdates(rows))
                {
                    var key = new PackageKey(row.Id, row.Source);
                    if (requested is not null && !requested.Contains(key)) continue;
                    if (WingetCompatibility.Check(row) is { } note) notes[key] = note;
                    else updates.Add(row);
                }
            }
            catch (FileNotFoundException) { wingetWarning = "WinGet bulunamadı. Uygulama Yükleyicisi ve WinGet yürütme diğer adını kontrol edin."; }
            catch (Exception ex) when (IsUpdateSourceError(ex)) { wingetWarning = "WinGet: " + ex.Message; }
        }

        if (settings.MicrosoftUygulamalari && (requested is null || requested.Any(key => key.Source == StoreAppUpdates.Source)))
        {
            progress?.Invoke("Microsoft Store güncellemeleri denetleniyor...");
            try
            {
                var needAliases = updates.Any(row => row.Source.Equals("msstore", StringComparison.OrdinalIgnoreCase))
                    || settings.UygulamaHaricListesi.Concat(settings.KapatilmayacakUygulamalar)
                        .Any(id => Regex.IsMatch(id, "^[A-Za-z0-9]{10,20}$"));
                var store = StoreAppUpdates.Scan(needAliases, requested, token, out unavailableStorePackages);
                var products = store.Where(row => row.StoreProductId is not null).Select(row => row.StoreProductId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                updates.RemoveAll(row => row.Source.Equals("msstore", StringComparison.OrdinalIgnoreCase) && products.Contains(row.Id));
                updates.AddRange(store);
            }
            catch (FileNotFoundException) { storeWarning = "Microsoft Store komut satırı aracı bulunamadı. Store’a özel güncellemeler taranamadı."; }
            catch (Exception ex) when (IsUpdateSourceError(ex)) { storeWarning = "Microsoft Store: " + ex.Message; }
        }

        var epic = new PackageKey(EpicPreviewUpdates.Id, EpicPreviewUpdates.Source);
        if ((requested is null || requested.Contains(epic))
            && !settings.UygulamaHaricListesi.Contains(epic.Id, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (EpicPreviewUpdates.Installed() is { } installed)
                {
                    // Never apply both installers to the same user registration.
                    updates.RemoveAll(row => row.Id.Equals(epic.Id, StringComparison.OrdinalIgnoreCase)
                        && row.Source.Equals("winget", StringComparison.OrdinalIgnoreCase)
                        && (row.Current.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
                            || Version.TryParse(row.Current, out var current) && current.Major == 0));
                    notes.Remove(new PackageKey(epic.Id, "winget"));
                    progress?.Invoke("Epic Games Launcher Preview denetleniyor...");
                    if (EpicPreviewUpdates.Scan(installed, token) is { } offer) updates.Add(offer);
                    else notes[epic] = EpicPreviewUpdates.CurrentNotice;
                }
            }
            catch (Exception ex) when (EpicPreviewUpdates.IsSourceError(ex))
            {
                token.ThrowIfCancellationRequested();
                epicWarning = EpicPreviewUpdates.ScanError;
            }
        }
        return new(updates, wingetWarning, storeWarning)
        {
            Notes = notes, EpicWarning = epicWarning, Client = client, UnavailableStorePackages = unavailableStorePackages
        };
    }

    internal static bool IsUpdateSourceError(Exception ex) =>
        ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or TimeoutException;

    private static ProcessOutput ReadAppUpgradeListing(string winget, MaintenanceSettings settings,
        CancellationToken token, Action<string>? progress, out string? warning, out WinGetClient client)
    {
        var clock = Stopwatch.StartNew();
        return ReadUpgradeList(winget, settings.BilinmeyenSurumluleriDeGuncelle,
            (path, args) => RunCaptureWithTransientRetries(path, args, TimeSpan.FromMinutes(2) - clock.Elapsed,
                token, progress, "güncelleme listesi", out _), WinGetLauncher.RegisteredPath, out warning, out client);
    }

    // Only list upgrades here. Never retry an installation on the basis of empty output.
    internal static ProcessOutput ReadUpgradeList(string winget, bool includeUnknown,
        Func<string, IReadOnlyList<string>, ProcessOutput> read, Func<string?> registered, out string? warning, out WinGetClient client)
    {
        warning = null;
        var args = new List<string> { "upgrade", "--accept-source-agreements", "--disable-interactivity" };
        if (includeUnknown) args.Add("--include-unknown");
        var listing = read(winget, args);
        static uint Code(ProcessOutput r) => unchecked((uint)r.ExitCode);
        static bool NoMatches(ProcessOutput r) => Code(r) is 0x8A150014 or 0x8A15002B;
        static bool Silent(ProcessOutput r) => string.IsNullOrWhiteSpace(r.Error) && string.IsNullOrWhiteSpace(r.Output);
        if (!NoMatches(listing) && Silent(listing) && registered() is { } path &&
            !path.Equals(winget, StringComparison.OrdinalIgnoreCase))
        {
            winget = path;
            listing = read(path, args);
        }
        // Older App Installer builds reject newer list switches. Keep the fallback read-only.
        if (Code(listing) == 0x8A150002)
        {
            args = [.. args.Where(arg => arg != "--disable-interactivity")];
            listing = read(winget, args);
            if (includeUnknown && Code(listing) == 0x8A150002)
            {
                args = ["upgrade", "--accept-source-agreements"];
                listing = read(winget, args);
            }
        }
        client = new(winget, args.Contains("--disable-interactivity"), args.Contains("--include-unknown"));
        // An unavailable Store source need not block the public WinGet catalog.
        if (!NoMatches(listing) && ((Silent(listing) && Code(listing) is 0 or 1 or 0x80004005) ||
            Code(listing) is 0x8A15000F or 0x8A15001B or 0x8A150038 or 0x8A150039))
        {
            var first = listing;
            args = [.. args, "--source", "winget"];
            listing = read(winget, args);
            warning = "WinGet: Yalnızca winget kaynağı denetlenebildi." +
                (first.ExitCode == 0 ? "" : $" (0x{first.ExitCode:X8})");
            if (Silent(listing) && listing.ExitCode == 0 && first.ExitCode != 0) listing = first;
        }
        if (NoMatches(listing)) return new(0, "", "");
        if (listing.ExitCode != 0 || string.IsNullOrWhiteSpace(listing.Output))
            throw new InvalidOperationException(ListingFailure(listing));
        if (IsNoWingetUpdatesMessage(listing.Output) || WingetTableParser.HasUpgradeTable(listing.Output))
            return listing;

        // A client using another display language may support an English listing.
        var localized = read(winget, [.. args, "--output-locale", "en-US"]);
        if (localized.ExitCode != 0 || string.IsNullOrWhiteSpace(localized.Output)) return listing;
        if (WingetTableParser.HasUpgradeTable(localized.Output)) client = client with { EnglishOutput = true };
        return localized;
    }

    internal static string ListingFailure(ProcessOutput listing)
    {
        var text = (listing.Error + Environment.NewLine + listing.Output).Trim();
        var reason = unchecked((uint)listing.ExitCode) switch
        {
            0 => "WinGet güncelleme listesi döndürmedi. Uygulama Yükleyicisi’ni kontrol edin.",
            5 or 0x80070005 => WinGetLauncher.Denied,
            0x8A150002 => "WinGet bu komutu desteklemiyor. Uygulama Yükleyicisi’ni güncelleyin.",
            0x8A15000B or 0x8A15000F or 0x8A150012 or 0x8A150015 =>
                "WinGet kaynakları okunamadı. Tanılama ve Onarım bölümünde bağlantıyı sınayın.",
            _ => "Güncelleme listesi alınamadı. Uygulama Yükleyicisi’ni ve WinGet kaynaklarını kontrol edin."
        };
        if (WingetFailureDiagnostics.IsTransient($"0x{listing.ExitCode:X8} " + text))
            reason = "WinGet kaynaklarına geçici olarak erişilemiyor. Bağlantıyı sınayıp tekrar deneyin.";
        return reason + (listing.ExitCode == 0 ? "" : $" (0x{listing.ExitCode:X8})") +
            (text.Length == 0 ? "" : " " + FormatWingetFailureOutput(text));
    }

    private static ProcessOutput RunCaptureWithTransientRetries(
        string executable,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken token,
        Action<string>? progress,
        string operationLabel,
        out int attempts, AppBatchTracker? batch = null)
    {
        var elapsed = Stopwatch.StartNew();
        const int maximumAttempts = 3;
        attempts = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            attempts++;
            var remaining = timeout - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero) throw new TimeoutException(operationLabel);
            batch?.BeginAttempt();
            void Report(int percent)
            {
                if (batch?.ReportPercent(percent, Environment.TickCount64) == true)
                    progress?.Invoke($"{operationLabel} · WinGet: %{percent}");
            }
            var output = RunCapture(executable, arguments, remaining, token, batch is null ? null : Report);
            var message = string.Join(Environment.NewLine, new[] { output.Error, output.Output }.Where(value => !string.IsNullOrWhiteSpace(value)));
            if (output.ExitCode == 0 || attempts >= maximumAttempts ||
                !WingetFailureDiagnostics.IsTransient($"0x{output.ExitCode:X8} " + message))
                return output;

            var delaySeconds = attempts == 1 ? 2 : 5;
            batch?.BeginAttempt(retry: true);
            progress?.Invoke($"WinGet geçici hata ({operationLabel}); {delaySeconds} sn sonra tekrar denenecek.");
            if (timeout - elapsed.Elapsed <= TimeSpan.FromSeconds(delaySeconds)) return output;
            if (token.WaitHandle.WaitOne(TimeSpan.FromSeconds(delaySeconds)))
                token.ThrowIfCancellationRequested();
        }
    }

    public static void CheckUnusedApplications(MaintenanceSettings settings, MaintenanceResult result, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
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
            token.ThrowIfCancellationRequested();
            if (!canPrompt) break;
            if (candidate.ProcessNames.Any(IsProcessRunning))
            {
                result.Details.Add($"{candidate.Name}: uygulama açık olduğu için kaldırma sorusu ertelendi.");
                continue;
            }
            var answer = AskToUninstall(candidate, settings.Language);
            token.ThrowIfCancellationRequested();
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
        if (!DownloadsAllowed(settings, "Defender", result, token)) return;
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
        var scan = DefenderScan.Run(false, token);
        result.Details.Add(scan.Message);
        if (!string.IsNullOrWhiteSpace(scan.Detail)) result.Details.Add("Defender · " + Tail(scan.Detail));
        result.SummaryLines.Add("Defender|" + (scan.Success ? "S|" : "W|") + scan.Message);
    }

    public static bool RunHeavyCleanup(MaintenanceSettings settings, MaintenanceResult result, CancellationToken token)
    {
        if (!settings.EskiBilesenleriTemizle)
        {
            result.Details.Add("DISM eski bileşen temizliği ayarlardan kapalı.");
            result.SummaryLines.Add("Agir|S|DISM bileşen temizliği kapalı.");
            return false;
        }
        if (!IsAdministrator())
        {
            result.Details.Add("DISM bileşen temizliği için Yönetici izni gerekiyor; bu adım atlandı.");
            result.SummaryLines.Add("Agir|W|DISM bileşen temizliği Yönetici izni olmadığı için atlandı.");
            return false;
        }
        var health = RunCapture("dism.exe", ["/Online", "/Cleanup-Image", "/ScanHealth", "/English"], TimeSpan.FromMinutes(30), token);
        if (health.ExitCode != 0 || !health.Output.Contains("No component store corruption detected", StringComparison.OrdinalIgnoreCase))
        {
            var reason = health.Output.Contains("The component store is repairable", StringComparison.OrdinalIgnoreCase)
                ? "Windows bileşen deposu onarım gerektiriyor. DISM temizliği atlandı."
                : health.Output.Contains("The component store cannot be repaired", StringComparison.OrdinalIgnoreCase)
                    ? "DISM bileşen deposunun onarılamadığını bildirdi. Bileşen temizliği atlandı."
                    : "Bileşen deposunun sağlığı doğrulanamadı. DISM temizliği atlandı.";
            if (health.ExitCode != 0) reason += $" (DISM {health.ExitCode})";
            result.Details.Add(reason);
            result.SummaryLines.Add("Agir|W|" + reason);
            return false;
        }
        var args = new List<string> { "/Online", "/Cleanup-Image", "/StartComponentCleanup", "/Quiet", "/English" };
        if (settings.ResetBase) args.Add("/ResetBase");
        if (settings.ResetBase) result.Details.Add("Uyarı: ResetBase eski Windows güncellemelerini kaldırılabilir olmaktan çıkarır.");
        var cleanup = RunCapture("dism.exe", args, TimeSpan.FromMinutes(90), token);
        var success = cleanup.ExitCode == 0;
        result.Details.Add(success ? "DISM bileşen deposu temizlendi." : "DISM temizliği başarısız oldu: " + Tail(cleanup.Error.Length > 0 ? cleanup.Error : cleanup.Output));
        result.SummaryLines.Add($"Agir|{(success ? "S" : "W")}|{(success ? "DISM bileşen deposu temizlendi." : "DISM bileşen temizliği başarısız oldu.")}");
        return success;
    }

    internal static bool IsRebootPending()
    {
        using var update = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        if (update is not null) return true;
        using var servicing = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        return servicing is not null;
    }

    private static int ReadEventLevel(System.Xml.Linq.XElement item)
    {
        var system = item.Elements().FirstOrDefault(element => element.Name.LocalName == "System");
        return int.TryParse(system?.Elements().FirstOrDefault(element => element.Name.LocalName == "Level")?.Value, out var level) ? level : 0;
    }

    private static bool DownloadsAllowed(MaintenanceSettings settings, string component, MaintenanceResult result, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!settings.OlculuAgKontrolu) return true;
        return NetworkAllowsDownloads(settings, component, result, ReadWindowsNetworkCost(token));
    }

    internal static bool NetworkAllowsDownloads(MaintenanceSettings settings, string component, MaintenanceResult result, string? report)
    {
        if (report?.Trim() == "NO_PROFILE")
        {
            var message = $"{component}: Windows etkin bir internet bağlantısı bildirmedi. İndirme atlandı.";
            result.Details.Add(message);
            result.SummaryLines.Add($"{DownloadSummaryStep(component)}|W|{message}");
            return false;
        }
        var networkCost = ParseNetworkCost(report);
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

    private static string? ReadWindowsNetworkCost(CancellationToken token)
    {
        const string script = "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); Add-Type -AssemblyName System.Runtime.WindowsRuntime -ErrorAction SilentlyContinue; $p=[Windows.Networking.Connectivity.NetworkInformation,Windows,ContentType=WindowsRuntime]::GetInternetConnectionProfile(); if($null -eq $p){'NO_PROFILE'}else{$c=$p.GetConnectionCost();$m=($c.NetworkCostType.ToString() -ne 'Unrestricted') -or $c.Roaming -or $c.OverDataLimit -or $c.BackgroundDataUsageRestricted; if($m){'METERED|'+$p.ProfileName}else{'UNMETERED|'+$p.ProfileName}}";
        try
        {
            var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var output = RunCapture(shell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", script], TimeSpan.FromSeconds(12), token);
            return output.ExitCode == 0 ? output.Output : null;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            return null;
        }
    }

    private static NetworkCost? ParseNetworkCost(string? report)
    {
        var line = report?.TrimEnd('\r', '\n');
        if (string.IsNullOrEmpty(line) || line.Contains('\n') || line.Contains('\r')) return null;
        var pieces = line.Split('|', 2);
        if (pieces[0] is not ("METERED" or "UNMETERED")) return null;
        return new NetworkCost(pieces[0] == "METERED", pieces.Length > 1 ? pieces[1].Trim() : string.Empty);
    }

    private static readonly Dictionary<string, string[]> KnownProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["OBSProject.OBSStudio"] = ["obs64", "obs32", "obs"], ["Roblox.Roblox"] = ["RobloxPlayerBeta", "RobloxPlayerLauncher"],
        ["Microsoft.Teams"] = ["ms-teams", "teams"], ["Spotify.Spotify"] = ["spotify"], ["Discord.Discord"] = ["discord"],
        ["EpicGames.EpicGamesLauncher"] = ["epicgameslauncher", "epicwebhelper"], ["Valve.Steam"] = ["steam", "steamwebhelper"],
        ["Google.Chrome"] = ["chrome"], ["Mozilla.Firefox"] = ["firefox"], ["BraveSoftware.BraveBrowser"] = ["brave"],
        ["Microsoft.Edge"] = ["msedge"], ["Telegram.TelegramDesktop"] = ["telegram"], ["WhatsApp.WhatsApp"] = ["whatsapp"],
        ["Microsoft.VisualStudioCode"] = ["code"], ["Notepad++.Notepad++"] = ["notepad++"], ["VideoLAN.VLC"] = ["vlc"],
        ["AnyDeskSoftwareGmbH.AnyDesk"] = ["anydesk"], ["TeamViewer.TeamViewer"] = ["teamviewer"], ["qBittorrent.qBittorrent"] = ["qbittorrent"],
        ["7zip.7zip"] = ["7zfm", "7zg"], ["RARLab.WinRAR"] = ["winrar"],
        ["OpenAI.ChatGPT"] = ["ChatGPT"]
    };

    // Guesses may defer an update but must never grant permission to close or launch an app.
    internal static HashSet<string> GetPackageProcessNames(string packageId)
    {
        if (KnownProcessNames.TryGetValue(packageId, out var mapped))
            return new(mapped, StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (packageId.Equals("Oracle.JavaRuntimeEnvironment", StringComparison.OrdinalIgnoreCase))
            names.UnionWith(["java", "javaw", "javaws"]);
        else if (packageId.Equals("Gyan.FFmpeg", StringComparison.OrdinalIgnoreCase))
            names.UnionWith(["ffmpeg", "ffplay", "ffprobe"]);
        else
        {
            var suffix = packageId[(packageId.LastIndexOf('.') + 1)..];
            if (suffix.Length >= 3 && !GenericProcessNameTokens.Contains(suffix)) names.Add(suffix);
        }
        return names;
    }

    internal static (bool Close, bool Force, bool CloseAfter) ProcessPolicy(MaintenanceSettings settings, WingetUpgradeEntry update)
    {
        if (!KnownProcessNames.ContainsKey(update.Id) || update.Matches(settings.KapatilmayacakUygulamalar))
            return (false, false, false);
        return (settings.AcikUygulamalariKapat, settings.AcikUygulamalariKapat && settings.ZorlaKapat,
            settings.GuncellemeSonrasiAcilanUygulamalariKapat);
    }

    internal static bool MatchesLaunchName(string displayName, string appName, string packageName) =>
        !string.IsNullOrWhiteSpace(displayName) &&
        (displayName.Equals(appName, StringComparison.OrdinalIgnoreCase)
         || (packageName.Length >= 5 && displayName.Equals(packageName, StringComparison.OrdinalIgnoreCase)));

    private static bool RestoreApplicationState(
        string packageId,
        string appName,
        bool wasOpenBeforeUpdate,
        HashSet<string> processNames,
        HashSet<int> originalProcessIds,
        string?[] reopenPaths,
        bool closeAfter,
        MaintenanceResult result)
    {
        if (processNames.Count == 0)
        {
            result.Details.Add($"{appName}: uygulama süreci bulunamadığı için güncelleme öncesi açık/kapalı durumu doğrulanamadı.");
            return false;
        }

        var matchingProcesses = GetMatchingProcesses(processNames);
        if (wasOpenBeforeUpdate)
        {
            var alreadyOpen = matchingProcesses.Length > 0;
            DisposeProcesses(matchingProcesses);
            if (alreadyOpen)
            {
                result.Details.Add($"{appName}: güncelleme öncesinde açıktı; açık bırakıldı.");
                return true;
            }

            var orderedPaths = KnownProcessNames[packageId]
                .Where(name => name is not ("steamwebhelper" or "epicwebhelper"))
                .SelectMany(name => reopenPaths.Where(path =>
                    string.Equals(name, Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase)))
                .Where(File.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var path in orderedPaths)
            {
                try
                {
                    using var process = Process.Start(new ProcessStartInfo(path!) { UseShellExecute = true });
                    if (process is not null)
                    {
                        result.Details.Add($"{appName}: güncelleme öncesinde açıktı; güncellemeden sonra yeniden açıldı.");
                        return true;
                    }
                }
                catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    result.Details.Add($"{appName} yeniden açılamadı: {exception.Message}");
                }
            }

            if (TryLaunchFromAppsFolder(packageId, appName))
            {
                result.Details.Add($"{appName}: güncelleme öncesinde açıktı; Windows uygulama listesinden yeniden açma isteği gönderildi.");
                return true;
            }

            result.Details.Add($"{appName}: uygulama otomatik olarak yeniden açılamadı.");
            return false;
        }

        var newlyStarted = new List<Process>();
        foreach (var process in matchingProcesses)
        {
            if (originalProcessIds.Contains(process.Id)) process.Dispose();
            else newlyStarted.Add(process);
        }

        if (newlyStarted.Count == 0) return false;
        // The user may have launched it while the installer was running. Never force it to exit.
        if (!closeAfter)
        {
            DisposeProcesses(newlyStarted);
            return true;
        }
        var stillOpen = CloseProcesses(newlyStarted.ToArray(), force: false);
        result.Details.Add(stillOpen == 0
            ? $"{appName}: güncelleme öncesinde kapalıydı; kapalı tutuldu."
            : $"{appName}: güncelleme öncesinde kapalıydı ancak güncelleme sonrası süreç kapatılamadı.");
        return stillOpen > 0;
    }

    private static bool TryLaunchFromAppsFolder(string packageId, string appName)
    {
        object? shell = null;
        object? folder = null;
        object? items = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null) return false;
            shell = Activator.CreateInstance(shellType);
            if (shell is null) return false;
            dynamic shellDispatch = shell;
            folder = shellDispatch.Namespace("shell:AppsFolder");
            if (folder is null) return false;
            dynamic folderDispatch = folder;
            items = folderDispatch.Items();
            if (items is not System.Collections.IEnumerable appItems) return false;

            var packageName = packageId.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? string.Empty;
            foreach (var appItem in appItems)
            {
                try
                {
                    dynamic item = appItem;
                    var displayName = Convert.ToString(item.Name, CultureInfo.InvariantCulture) ?? string.Empty;
                    if (!MatchesLaunchName(displayName, appName, packageName)) continue;

                    item.InvokeVerb("open");
                    return true;
                }
                finally
                {
                    ReleaseComObject(appItem);
                }
            }
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or System.Reflection.TargetInvocationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return false;
        }
        finally
        {
            ReleaseComObject(items);
            ReleaseComObject(folder);
            ReleaseComObject(shell);
        }
        return false;
    }

    private static void ReleaseComObject(object? value)
    {
        if (value is null || !Marshal.IsComObject(value)) return;
        try { Marshal.ReleaseComObject(value); }
        catch (COMException) { }
    }

    private static Process[] GetMatchingProcesses(HashSet<string> candidates)
    {
        if (candidates.Count == 0) return [];
        var matches = new List<Process>();
        using var self = Process.GetCurrentProcess();
        var session = self.SessionId;
        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch { return []; }
        foreach (var process in processes)
        {
            try
            {
                if (process.Id == Environment.ProcessId || process.SessionId == 0 || process.SessionId != session)
                {
                    process.Dispose();
                    continue;
                }
                if (candidates.Contains(process.ProcessName)) matches.Add(process);
                else process.Dispose();
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                process.Dispose();
            }
        }
        return matches.DistinctBy(process => process.Id).ToArray();
    }

    private static string? GetProcessPath(Process process)
    {
        try { return process.MainModule?.FileName; }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }

    internal static bool ProcessMayBeRunning(Func<bool> hasExited)
    {
        try { return !hasExited(); }
        catch (InvalidOperationException) { return false; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or NotSupportedException or UnauthorizedAccessException)
        { return true; }
    }

    private static int CloseProcesses(Process[] processes, bool force)
    {
        static bool Running(Process p) => ProcessMayBeRunning(() => p.HasExited);
        static void TryClose(Process p, bool kill)
        {
            try
            {
                if (!kill) p.CloseMainWindow();
                else if (!p.HasExited) p.Kill();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                or NotSupportedException or UnauthorizedAccessException) { }
        }
        void WaitForGroup(int milliseconds)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < milliseconds && processes.Any(Running)) Thread.Sleep(200);
        }
        try
        {
            foreach (var process in processes) TryClose(process, false);
            WaitForGroup(8000);
            if (force)
            {
                foreach (var process in processes) TryClose(process, true);
                WaitForGroup(3000);
            }
            return processes.Count(Running);
        }
        finally { DisposeProcesses(processes); }
    }
    private static void DisposeProcesses(IEnumerable<Process> processes) { foreach (var process in processes) process.Dispose(); }

    private static bool IsNoWingetUpdatesMessage(string output) =>
        string.IsNullOrWhiteSpace(output) || Regex.IsMatch(output,
            @"No packages need an update|No available upgrade found|No applicable upgrade found|No installed package found|Доступные обновления не найдены|Применимые обновления не найдены|Не найдены установленные пакеты|Uygun yükseltme bulunamadı|Güncelleştirilecek paket bulunamadı|Yüklü paket bulunamadı",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string DefenderLaunchFailure(int code, bool full = false)
    {
        var reason = code switch
        {
            2 or 3 => "Microsoft Defender komut satırı aracı bulunamadı.",
            5 or 740 => "Defender tarama için erişim izni vermedi. Windows Güvenliği’ni ve yönetici iznini kontrol edin.",
            _ => full ? "Defender tam taraması başlatılamadı." : "Hızlı tarama başlatılamadı."
        };
        return $"{reason} (0x{code:X8})";
    }

    internal static uint DefenderCode(int exitCode, string output)
    {
        // MpCmdRun exit 2 covers both scan errors and unresolved detections.
        // Prefer the more specific HRESULT when the tool prints one.
        var code = unchecked((uint)exitCode);
        if (code is not (1 or 2 or 0x80004005)) return code;
        // A generic wrapper error may precede the service or permission failure.
        foreach (Match hr in Regex.Matches(output, @"\b0x([89A-F][0-9A-F]{7})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            code = uint.Parse(hr.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (code != 0x80004005) break;
        }
        return code;
    }

    internal static string DefenderFailure(int exitCode, string output, bool full = false)
    {
        var code = DefenderCode(exitCode, output);
        var message = code switch
        {
            0x800106BA or 0x80070422 or 0x80070426 or 1058 or 1062 =>
                "Defender hizmeti kullanılamıyor. Windows Güvenliği’nde etkin antivirüsü kontrol edin.",
            5 or 0x80070005 => "Defender tarama için erişim izni vermedi. Windows Güvenliği’ni ve yönetici iznini kontrol edin.",
            _ when code == 2 => "Defender taraması işlem gerektirebilir. Windows Güvenliği’nde Koruma geçmişi bölümünü kontrol edin.",
            _ => full ? "Defender tam taraması başarısız oldu." : "Defender hızlı taraması başarısız oldu."
        };
        return $"{message} (0x{code:X8})";
    }

    internal static string? FindDefenderTool() => FindDefenderTool(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Microsoft", "Windows Defender", "Platform"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe"));

    internal static string? FindDefenderTool(string platform, string legacy)
    {
        var current = Path.Combine(platform, "CurrentVersion", "MpCmdRun.exe");
        if (File.Exists(current)) return current;
        try
        {
            var tool = Directory.EnumerateDirectories(platform)
                .Select(dir => (Path: Path.Combine(dir, "MpCmdRun.exe"), Name: Path.GetFileName(dir)))
                .Where(item => Regex.IsMatch(item.Name, @"\A[0-9]+(?:\.[0-9]+){3}(?:-[0-9]+)?\z"))
                .Select(item => (item.Path, Version: Version.TryParse(item.Name.Split('-')[0], out var v) ? v : null))
                .Where(item => item.Version != null)
                .OrderByDescending(item => item.Version)
                .Select(item => item.Path).FirstOrDefault(File.Exists);
            if (tool != null) return tool;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return File.Exists(legacy) ? legacy : null;
    }

    internal sealed record ProcessOutput(int ExitCode, string Output, string Error);

    internal static ProcessOutput RunCapture(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken token, Action<int>? reportPercent = null)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = WinGetLauncher.Start(start) ?? throw new InvalidOperationException($"{Path.GetFileName(executable)} başlatılamadı.");
        var stdout = reportPercent is null ? process.StandardOutput.ReadToEndAsync() : ReadProgressOutputAsync(process.StandardOutput, reportPercent);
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

    internal static async Task<string> ReadProgressOutputAsync(TextReader reader, Action<int> report)
    {
        var all = new StringBuilder();
        var buffer = new char[2048];
        int length, last = -1;
        while ((length = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            // Keep a possible split "100 %" and its preceding character for the
            // decimal guard. Only a percent sign in the new chunk is a new sample.
            var start = Math.Max(0, all.Length - 5);
            var overlap = all.Length - start;
            all.Append(buffer, 0, length);
            foreach (Match match in Regex.Matches(all.ToString(start, all.Length - start), @"(?<![\d.])(\d{1,3})\s?%"))
            {
                if (match.Index + match.Length <= overlap ||
                    !int.TryParse(match.Groups[1].Value, out var value) || value > 100 || value == last) continue;
                last = value;
                report(value);
            }
        }
        return all.ToString();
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
