using IdleCare.Desktop;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Net.NetworkInformation;
using System.Xml.Linq;
using static System.Net.NetworkInformation.NetworkInterfaceType;
using static System.Net.NetworkInformation.OperationalStatus;

internal static class MaintenanceOptionsTests
{
    internal static void Run(Action<bool, string> check)
    {
        check(!NetworkOptions.ShowMetered([]) && !NetworkOptions.ShowMetered([(Ethernet, Up), (Wireless80211, Down)]),
            "no wireless link or only wired connection hides metered settings");
        check(NetworkOptions.ShowMetered([(Wireless80211, Up), (Ethernet, Up)]) && NetworkOptions.ShowMetered([(Wwanpp, Up)]),
            "live Wi-Fi and cellular work with virtual Ethernet present");

        var connections = new MaintenanceSettings { EkOlculuAglar = ["Şehir_İğde_Тест"] };
        var offline = new MaintenanceResult();
        bool Allows(string? report) => SystemMaintenanceSteps.NetworkAllowsDownloads(connections, "Windows Update", new(), report);
        check(!SystemMaintenanceSteps.NetworkAllowsDownloads(connections, "Windows Update", offline, "NO_PROFILE\r\n")
            && offline.SummaryLines.Single().Contains("internet bağlantısı")
            && !offline.SummaryLines.Single().Contains("ölçülü"), "missing network profile must not be reported as metered");
        check(!Allows(null) && !Allows("incomplete") && !Allows("METERED|Cafe") && Allows("UNMETERED|Office"),
            "unavailable and metered network results fail closed, ordinary networks stay eligible");
        check(!Allows("UNMETERED|Şehir_İğde_Тест"), "international profile names respect the manual metered list");
        check(!Allows("UNMETERED|Guest\r\nUNMETERED|Office"), "ambiguous network result cannot bypass the metered preference");
        using var cancelledCheck = new CancellationTokenSource();
        cancelledCheck.Cancel();
        bool stopped = false;
        try { SystemMaintenanceSteps.UpdateDefender(connections, new(), cancelledCheck.Token); }
        catch (OperationCanceledException) { stopped = true; }
        check(stopped, "a cancelled update stops before the network cost probe");
        var point = new SystemMaintenanceSteps.RestorePointInfo(45, "IdleCare Bakım 20261226-120000 " + Guid.NewGuid().ToString("N"));
        check(SystemMaintenanceSteps.OwnedPoints([point, point with { SequenceNumber = 46 },
            point with { Description = "IdleCare Bakım elle" }], [point.Ticket]).SequenceEqual([point]),
            "only exact registered restore point is managed, never another point with identical name or sequence");
        check(!SystemMaintenanceSteps.OwnedPoints([point], []).Any(), "missing ownership record keeps all restore points");

        var attempts = 0;
        var restored = SystemMaintenanceSteps.VerifyNewRestorePoint(point.Description,
            () => ++attempts == 1 ? [] : [point], default, 0);
        check(restored?.Single() == point && attempts == 2, "delayed restore point becomes visible on retry");
        check(SystemMaintenanceSteps.VerifyNewRestorePoint(point.Description,
            () => [point with { Description = "IdleCare Bakım elle" }], default, 0) == null &&
            SystemMaintenanceSteps.VerifyNewRestorePoint(point.Description,
                () => [point, point with { SequenceNumber = 46 }], default, 0) == null,
            "an absent or ambiguous restore point cannot confirm a successful WMI return code");
        check(!SystemMaintenanceSteps.CanReuseRestorePoint(point.Description, [point], []) &&
              SystemMaintenanceSteps.CanReuseRestorePoint(point.Description, [point], [point.Ticket]),
            "resume requires an owned restore point, not just a matching display name");

        static XElement Battery(long design, long full) => new("Battery", new XElement("DesignCapacity", design),
            new XElement("FullChargeCapacity", full));
        static double? Health(params XElement[] cells) => DiagnosticsService.BatteryCapacity(
            new XDocument(new XElement("BatteryReport", new XElement("Batteries", cells))))?.Percent;
        check(Health(Battery(70070, 50400)) == 71.9 && Health(Battery(10000, 10000), Battery(30000, 15000)) == 62.5,
            "battery health uses rated capacity weighting and one decimal place");
        check(Health(Battery(70000, 90000)) == null && Health(Battery(70000, 0)) == null,
            "an implausible full charge is never reported as a perfect battery");
        check(Health() == null && Health(Battery(0, 10)) == null && Health(Battery(20000, uint.MaxValue)) == null
            && Health(Battery(10000, 10000), new XElement("Battery")) == null && Health(Battery(50000, 51000)) == 100,
            "unreported or partial capacities show no guessed health and slight excess caps at 100");

        var settings = new MaintenanceSettings();
        check(!MaintenancePlan.Includes("Ram", settings, false), "RAM maintenance is opt-in");
        settings.RamTemizle = true;
        foreach (var option in MemoryCleanup.Options) typeof(MaintenanceSettings).GetProperty(option)!.SetValue(settings, true);
        foreach (var language in new[] { "en-US", "ru-RU" })
            check(MemoryCleanup.Options.Select(MainWindow.SettingLabel).All(label => UiTranslations.Translate(label, language) != label)
                && !UiTranslations.Translate("Windows kullanıyor, arka planda yeniden denenecek (5)", language).Contains("yeniden"),
                "localized memory options and pending cleanup " + language);
        var ran = new List<string>();
        var result = new MaintenanceResult();
        MemoryCleanup.Run(settings, result, default, op => { ran.Add(op); return op == "RamKayit" ? 5 : 0; });
        check(MaintenancePlan.Includes("Ram", settings, false) && MemoryCleanup.Options.Length == 8 && ran.Count == 7 &&
            !ran.Contains("RamDusuk") && result.SummaryLines.Single().StartsWith("Ram|W|"),
            "standby options coalesce and a denied memory action is a warning");
        settings.RamBekleme = false;
        check(MemoryCleanup.Selected(settings).Contains("RamDusuk"), "low priority only can run separately");
        var stop = new CancellationTokenSource();
        ran.Clear();
        try { MemoryCleanup.Run(settings, result, stop.Token, op => { ran.Add(op); stop.Cancel(); return 0; }); }
        catch (OperationCanceledException) { }
        check(ran.Count == 1, "memory maintenance stops between operations");

        DiskWorker(check);
        BrowserProfiles(check);
        var toast = XElement.Parse(WindowsNotificationService.ToastXml("A & B", "<message>"));
        check(toast.Descendants("text").Select(t => t.Value).SequenceEqual(["A & B", "<message>"]),
            "native Windows toast escapes user text");
    }

    private static void DiskWorker(Action<bool, string> check)
    {
        // Exercise the same Windows pipe and PowerShell transport without UAC or a disk scan.
        static Process Start(string command)
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command)) }
            };
            return Process.Start(info)!;
        }
        var output = DiagnosticsService.ReadDiskWorkerAsync(command => Start(command),
            "'[{\"Name\":\"Sürücü ☑\"}]'", default).GetAwaiter().GetResult();
        check(output.ExitCode == 0 && output.Output.Trim() == "[{\"Name\":\"Sürücü ☑\"}]",
            "disk worker accepts Unicode JSON from the launched process");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var failed = DiagnosticsService.ReadDiskWorkerAsync(_ => Start("exit 7"), "''", deadline.Token)
            .GetAwaiter().GetResult();
        check(failed.ExitCode != 0, "a disk worker exiting before connecting does not stall until timeout");
    }

    private static void BrowserProfiles(Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("IdleCare-Browsers-");
        try
        {
            var local = Path.Combine(root.FullName, "Local");
            var roaming = Path.Combine(root.FullName, "Roaming");
            string Put(string dir, string path)
            {
                var file = Path.Combine(dir, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "test");
                return file;
            }
            const string brave = @"BraveSoftware\Brave-Browser\User Data\";
            const string firefox = @"Mozilla\Firefox\Profiles\test.default\";
            const string opera = @"Opera Software\Opera Stable\";
            const string gx = @"Opera Software\Opera GX Stable\";
            Put(local, brave + @"Default\Preferences");
            var flat = Put(local, brave + @"Default\Cache\entry");
            var nested = Put(local, brave + @"Default\Cache\Cache_Data\entry");
            Put(local, brave + @"Profile 1\Preferences");
            var signed = Put(local, brave + @"Profile 1\Network\Cookies");
            var protectedCache = Put(local, brave + @"Profile 1\Cache\Cache_Data\entry");
            var unknown = Put(local, brave + @"Profile 2\Cache\entry");
            var fox = Put(local, firefox + @"cache2\entries\entry");
            var op = Put(local, opera + @"Default\Cache\Cache_Data\entry");
            var gxEntry = Put(local, gx + @"Cache\entry");
            Put(roaming, firefox + "prefs.js");
            Put(roaming, opera + @"Default\Preferences");
            Put(roaming, gx + "Preferences");
            Put(roaming, gx + "Cookies");
            void Run(bool busy) => CleanupEngine.CleanBrowserCaches(new MaintenanceResult(), default, local, roaming, _ => busy);
            Run(true);
            check(File.Exists(nested) && File.Exists(fox) && File.Exists(op), "open browsers keep all cache files");
            Run(false);
            check(!File.Exists(nested) && !File.Exists(flat) && !File.Exists(fox) && !File.Exists(op),
                "closed Brave flat and nested caches, Firefox and Opera split roots");
            check(File.Exists(signed) && File.Exists(protectedCache) && File.Exists(unknown) && File.Exists(gxEntry),
                "signed in, ambiguous and Opera GX roaming cookie profiles keep even temporary files");
            Put(local, firefox + @"cache2\entries\entry");
            Put(roaming, firefox + "cookies.sqlite");
            Run(false);
            check(File.Exists(fox), "Firefox roaming sign-in evidence protects local cache");
            var opRoam = Put(roaming, opera + @"Default\Cache\entry");
            Put(local, opera + @"Default\Network\Cookies");
            Run(false);
            check(File.Exists(opRoam), "Opera profile protection applies in both directions");

            var closed = true;
            var reopened = new MaintenanceResult();
            var inUse = Put(local, brave + @"Default\Cache\Cache_Data\test.cache");
            using (File.Open(inUse, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                CleanupEngine.CleanBrowserCaches(reopened, default, local, roaming, _ => !closed);
            closed = false;
            reopened.Caches.Retry(reopened, default, true);
            check(File.Exists(inUse) && reopened.Caches.OnCloseCount == 0 && reopened.Caches.PendingCount == 0,
                "running browser prevents retries even if its file allowed shared deletion");
            var allowed = new MaintenanceResult();
            using (File.Open(inUse, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                CleanupEngine.CleanBrowserCaches(allowed, default, local, roaming, _ => false);
            allowed.Caches.Retry(allowed, default, true);
            check(!File.Exists(inUse) && allowed.DeletedFiles == 1, "safe browser retry still succeeds after unlock");

            var pending = new MaintenanceResult();
            var retry = Put(local, brave + @"Default\Cache\Cache_Data\retry");
            using (File.Open(retry, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                CleanupEngine.CleanBrowserCaches(pending, default, local, roaming, _ => false);
            check(pending.Caches.PendingCount == 1, "browser cache lock reproduced");
            Put(local, brave + @"Default\Network\Cookies");
            pending.Caches.Retry(pending, default, true);
            check(File.Exists(retry) && pending.DeletedFiles == 0,
                "a new session before retry protects the entire browser cache");
        }
        finally { root.Delete(true); }
    }
}
