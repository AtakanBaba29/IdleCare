using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using IdleCare.Desktop;

// Read-only checks. No maintenance, registry edits, installer launches or account changes.
var count = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
    count++;
}

Console.WriteLine($"{RuntimeInformation.OSDescription} / {RuntimeInformation.OSArchitecture} / {RuntimeInformation.FrameworkDescription}");
Check(OperatingSystem.IsWindowsVersionAtLeast(10) && RuntimeInformation.OSArchitecture == Architecture.X64 &&
    RuntimeInformation.ProcessArchitecture == Architecture.X64, "Windows x64 host");
Check(WindowsContext.SystemVolume(Environment.SystemDirectory) == Path.GetPathRoot(Environment.SystemDirectory),
    "actual Windows volume");
Check(WindowsContext.SameAccount(WindowsContext.CurrentUserSid()), "same user");
Check(!WindowsContext.SameAccount(null) && !WindowsContext.SameAccount("invalid"), "no cross-account maintenance");
Check(IdleCarePaths.UserStateDirectory == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IdleCare"), "current profile");
Check(WindowsContext.SystemVolume(@"D:\Windows\System32") == @"D:\", "Windows installed on D");
Check(WindowsContext.SystemVolume(@"E:\WinNT\System32") == @"E:\", "alternate system folder");
foreach (var path in new[] { "", @"System32", @"D:Windows", @"\\server\Windows\System32" })
{
    try { WindowsContext.SystemVolume(path); throw new Exception("Accepted invalid system path"); }
    catch (InvalidOperationException) { Check(true, "invalid volume refused"); }
}

foreach (var local in new[]{@"C:\Users\İrem Ağca\AppData\Local", @"E:\Профили\Пользователь\Local"})
{
    var alias = Path.Combine(local, @"Microsoft\WindowsApps\winget.exe");
    Check(WindowsContext.ResolveWinget(local, null, p => p == alias) == alias, "Unicode user app alias");
    Check(WindowsContext.ResolveWinget(local, "tools;.;", _ => false) is null, "missing WinGet");
    Check(WindowsContext.ResolveWinget(local, "tools;.;\"D:\\Package Manager\"", p => p!=alias) == @"D:\Package Manager\winget.exe",
        "absolute quoted PATH entry, ignoring relative entries");
}

const string publisher = "Epic Games, Inc.";
Check(EpicPreviewUpdates.Registration(null, null, null) is null, "absent launcher");
Check(EpicPreviewUpdates.Registration(publisher, "1.3.210.0", @"D:\Apps") is null, "legacy launcher remains separate");
Check(EpicPreviewUpdates.Registration("Other", "0.130.0", @"D:\Apps") is null, "unrelated installation");
const string custom = @"E:\Kullanıcı Arşivi\Игры\Epic";
var install = EpicPreviewUpdates.Registration(publisher, "0.125.7", "\"" + custom + "\\\"")!;
Check(install.Folder == custom && install.Launcher == custom + @"\EpicGamesLauncher.exe"
    && install.Version == new Version(0,125,7), "custom Unicode folder from registration");
Check(EpicPreviewUpdates.InstallerArguments(false, custom) == "--silent --update --skip-autolaunch --install-dir \""+custom+"\"",
    "update in place and keep a closed app closed");
Check(!EpicPreviewUpdates.InstallerArguments(true,custom).Contains("--skip-autolaunch"), "allow an open launcher to reopen");
foreach(var bad in new[]{"", "relative", @"C:\", @"\\server\share\App", @"\\?\C:\Apps", @"D:\..\App", "C:\\Apps\" --uninstall", @"C:\App:stream"})
    Check(EpicPreviewUpdates.NormalizeFolder(bad) is null, "invalid install folder refused");

var fresh = new MaintenanceSettings();
Check(!fresh.PanoGecmisiniTemizle && !fresh.TarayiciGecmisiniTemizle && !fresh.SonKullanilanlariTemizle &&
    !fresh.TarayiciOturumlariniTemizle && fresh.IndirilenlerGun == 0 && fresh.GeriDonusumGun == 0, "preserve personal data by default");
Check(!fresh.AcikUygulamalariKapat && !fresh.ZorlaKapat && !fresh.ResetBase && !fresh.GuvenliYenidenBaslat, "safe new profile");
Check(fresh.UygulamalariOtomatikGuncelle && fresh.MicrosoftUygulamalari, "new profile checks for updates");
var saved = JsonSerializer.Deserialize<MaintenanceSettings>("""{"Language":"ru-RU","IndirilenlerGun":45,"AcikUygulamalariKapat":true,"ZorlaKapat":true,"ResetBase":true,"TarayiciGecmisiniTemizle":true}""")!;
Check(saved is { Language: "ru-RU", IndirilenlerGun: 45, AcikUygulamalariKapat: true, ZorlaKapat: true,
    ResetBase: true, TarayiciGecmisiniTemizle: true }, "existing choices retained");
foreach(var (input,expected) in new[]{("tr-TR","tr-TR"),("ru-RU","ru-RU"),("en-GB","en-US"),("en-US","en-US"),("fr-FR","en-US")})
    Check(MaintenanceSettings.DefaultLanguage(new CultureInfo(input)) == expected,"Windows language "+input);

Check(saved.ClearTemporaryFiles, "legacy settings retain temporary file cleanup");
var disabled = new MaintenanceSettings
{
    ClearTemporaryFiles = false, WindowsGunlukleriniTemizle = false, KucukResimOnbellegiTemizle = false,
    DirectXShaderOnbellegiTemizle = false, TarayiciOnbellegiTemizle = false, TarayiciGecmisiniTemizle = false,
    TarayiciOturumlariniTemizle = false, EkUygulamaOnbellegiTemizle = false, SonKullanilanlariTemizle = false,
    PanoGecmisiniTemizle = false, GeriDonusumGun = 0, IndirilenlerGun = 0,
    UygulamaHaricListesi = ["Example.Package"], UygulamalariOtomatikGuncelle = false,
    EskiBilesenleriTemizle = true, HaftalikAgirIsler = true, ResetBase = false
};
var restored = JsonSerializer.Deserialize<MaintenanceSettings>(JsonSerializer.Serialize(disabled))!;
Check(!restored.ClearTemporaryFiles && !CleanupEngine.BuildTargets(restored, DateTime.Now).Any(),
    "saved opt-out has no file targets");
Check(new WingetUpgradeEntry("example.package","Demo","1","2","winget").Matches(restored.UygulamaHaricListesi),
    "package exclusion survives saving and ignores case");
foreach(var step in new[]{"Temp","Indirilenler","Uygulamalar","AgirIsler"})
    Check(!MaintenancePlan.Includes(step, restored, false), "disabled maintenance step "+step);
var now = DateTimeOffset.Now;
Check(!MaintenancePlan.HeavyDue(restored, true, now, now.AddDays(-6)), "weekly work not due");
Check(MaintenancePlan.HeavyDue(restored, false, now, now.AddDays(-7)), "weekly work due");
Check(MaintenancePlan.HeavyDue(restored, false, now, null), "first weekly run");
restored.WindowsGunlukleriniTemizle = true;
Check(MaintenancePlan.Includes("Temp", restored, false), "Windows logs remain independent");
restored.HaftalikAgirIsler = false;
restored.ResetBase = true;
Check(MaintenancePlan.HeavyDue(restored, true, now, now) && !MaintenancePlan.HeavyDue(restored, false, now, now),
    "manual component cleanup does not enable automatic cleanup");
restored.EskiBilesenleriTemizle = false;
Check(!MaintenancePlan.HeavyDue(restored, true, now, null), "disabled component cleanup overrides stale options");

Check(!CleanupScope.CanScan(Path.GetPathRoot(Environment.SystemDirectory)!), "volume root protected");
Check(!CleanupScope.CanScan(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), "home folder protected");
Check(!CleanupScope.CanScan(Directory.GetParent(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))!.FullName),
    "profile parent protected");
Check(!CleanupScope.CanScan(@"\\server\share\Temp"), "remote folder not traversed");
foreach(var folder in new[]{"DXCache","GPUCache","GLCache","Thumbnails","Temp","Microsoft.WindowsStore_8wekyb3d8bbwe","IdleCare"})
    Check(CleanupScope.SkipAppFolder(Path.Combine(custom, folder), disabled), "cache sweep respects "+folder);
Check(!CleanupScope.SkipAppFolder(Path.Combine(custom, "Cache"), disabled), "unrelated caches still eligible");

var header = new byte[24];
var cutoff = new DateTime(2025, 5, 5, 12, 0, 0, DateTimeKind.Local);
Check(!CleanupEngine.ExpiredRecycleEntry(header,cutoff) && !CleanupEngine.ExpiredRecycleEntry(header.AsSpan(0, 23),cutoff),
    "missing recycle dates do not expire");
void SetRecycleDate(long date) => System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(16),date);
SetRecycleDate(long.MaxValue);
Check(!CleanupEngine.ExpiredRecycleEntry(header,cutoff), "invalid recycle date rejected");
SetRecycleDate(cutoff.ToFileTime());
Check(!CleanupEngine.ExpiredRecycleEntry(header,cutoff), "recycle retention boundary preserved");
SetRecycleDate(cutoff.AddDays(-1).ToFileTime());
Check(CleanupEngine.ExpiredRecycleEntry(header,cutoff), "older recycle entry eligible");

AppUpdateOutcome Attempt(string id, string status, string source = "winget") =>
    new(now, id, id, "1", "2", status, "", source);
var summary = new AppUpdateSummary([
    Attempt("A", "Failed"), Attempt("a", "Updated", "WinGet"), Attempt("A", "WindowsRestartRequired", "msstore"),
    Attempt("B", "NotAvailable"), Attempt("C", "Unverified"), Attempt("D", "ApplicationOpenRequired"), Attempt("E","Failed")
]);
Check(summary.Latest.Length == 6 && summary.Updated == 2 && summary.Failed == 1, "retry replaces only same package and source");
Check(summary.Restart == 1 && summary.Reopen == 1 && summary.Skipped == 1 && summary.Unverified == 1,
    "restart, reopen, skipped and unverified totals");
foreach(var language in new[]{"tr-TR","en-US","ru-RU"})
{
    var line = summary.Format(language);
    Check(line.Contains("2/6") && (language == "tr-TR" || (!line.Contains("başarısız") && !line.Contains("Güncellenen")
        && !line.Contains("doğrulanamadı") && !line.Contains("atlandı") && !line.Contains("gerekli") && !line.Contains("açılmalı"))),
        "localized retry totals "+language);
}
Console.WriteLine($"{count} checks passed");
