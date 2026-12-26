using IdleCare.Desktop;
using System.IO;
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

        var point = new SystemMaintenanceSteps.RestorePointInfo(45, "IdleCare Bakım 20261226-120000 " + Guid.NewGuid().ToString("N"));
        check(SystemMaintenanceSteps.OwnedPoints([point, point with { SequenceNumber = 46 },
            point with { Description = "IdleCare Bakım elle" }], [point.Ticket]).SequenceEqual([point]),
            "only exact registered restore point is managed, never another point with identical name or sequence");
        check(!SystemMaintenanceSteps.OwnedPoints([point], []).Any(), "missing ownership record keeps all restore points");

        static XElement Battery(long design, long full) => new("Battery", new XElement("DesignCapacity", design),
            new XElement("FullChargeCapacity", full));
        static double? Health(params XElement[] cells) => DiagnosticsService.BatteryCapacity(
            new XDocument(new XElement("BatteryReport", new XElement("Batteries", cells))))?.Percent;
        check(Health(Battery(70070, 50400)) == 71.9 && Health(Battery(10000, 10000), Battery(30000, 15000)) == 62.5,
            "battery health uses rated capacity weighting and one decimal place");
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

        BrowserProfiles(check);
        var toast = XElement.Parse(WindowsNotificationService.ToastXml("A & B", "<message>"));
        check(toast.Descendants("text").Select(t => t.Value).SequenceEqual(["A & B", "<message>"]),
            "native Windows toast escapes user text");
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
        }
        finally { root.Delete(true); }
    }
}
