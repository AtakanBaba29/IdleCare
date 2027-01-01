using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using IdleCare.Desktop;

// File tests use a private temporary directory. No maintenance, registry edits, installer launches or account changes.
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

var offer = new WingetUpgradeEntry("App.Id", "App", "1", "2", "winget");
var success = Attempt("APP.ID", "Updated", "WinGet");
bool Visible(WingetUpgradeEntry row, params AppUpdateOutcome[] newestFirst) =>
    SystemMaintenanceSteps.FilterRecentUpdates([row], newestFirst, now).Count == 1;
Check(!Visible(offer, success), "suppress a stale listing for a verified version");
foreach (var status in new[] { "NotAvailable", "Skipped" })
{
    var rescan = success with { Status = status };
    Check(!Visible(offer, rescan, success), "rescan preserves a verified update after " + status);
    Check(Visible(offer, rescan, success with { Status = "Failed" }, success),
        "rescan does not conceal a real failure after " + status);
}
Check(!Visible(offer, success with { Status = "ApplicationOpenRequired" }), "verified version awaiting app reopen");
Check(Visible(offer, success with { Status = "Failed" }, success), "new failure supersedes old success at the same timestamp");
Check(Visible(offer, success with { Status = "Unverified" }, success), "latest verification failure is visible");
Check(Visible(offer, success with { At = now.AddHours(3) }), "clock correction does not hide an update");
Check(Visible(offer, success with { At = now.AddHours(3), Status = "Failed" }, success),
    "clock rollback cannot revive a superseded success and hide a failed package");
Check(Visible(offer, success with { At = now.AddMinutes(-11) }), "known version cooldown expires");
Check(Visible(offer, success with { Source = "msstore" }), "different source never suppresses update");
Check(Visible(offer with { Available = "3" }, success), "new target bypasses cooldown");
Check(Visible(offer with { Current = "0.9" }, success), "changed installed version bypasses cooldown");
var unknownOffer = offer with { Current = "Unknown" };
Check(!Visible(unknownOffer, success with { At = now.AddDays(-6) }) &&
    Visible(unknownOffer, success with { At = now.AddDays(-8) }), "unknown version uses its own seven-day window");
foreach (var language in new[] { "tr-TR", "en-US", "ru-RU" })
    Check(new AppUpdateSummary([]).Format(language) == UiTranslations.Translate("Uygulanabilir güncelleme yok.", language),
        "no success percentage without results " + language);

var validJson = JsonSerializer.Serialize(success);
var missingSource = JsonSerializer.Serialize(success with { Source = null! });
Check(AppUpdateHistoryStore.ReadValid(["{", missingSource, "null", validJson], 1).Single() == success,
    "invalid rows do not use up the latest-result limit");
var newer = success with { Id = "Second" };
Check(AppUpdateHistoryStore.ReadValid([JsonSerializer.Serialize(newer), validJson], 1).Single() == newer,
    "newest valid outcome first");
var rowCost = System.Text.Encoding.UTF8.GetByteCount("Ğ" + Environment.NewLine);
Check(HistoryFile.Retain(["Ğ", "Ö", "A"], 3, 2 * rowCost).SequenceEqual(["Ö", "Ğ"]),
    "byte budget includes non-ASCII characters and both newlines");
Check(HistoryFile.Retain(["Ğ", "Ö"], 2, 2 * rowCost - 1).SequenceEqual(["Ğ"]),
    "one byte below threshold keeps only the most recent complete record");
Check(HistoryFile.Retain(["a","b","c"], 2, 100).SequenceEqual(["b","a"]), "history count bound and save order");
Check(HistoryFile.LimitDetail("abc😀def", 5) == "abc…", "detail limit preserves Unicode pairs");
var bounded = HistoryFile.LimitDetails([new string('ğ', 65535), "abc", "extra"]).ToArray();
Check(bounded.Length == 2 && bounded[1] == "…" && JsonSerializer.SerializeToUtf8Bytes(bounded).Length < HistoryFile.MaximumBytes,
    "detail limits apply across the whole entry");

JsonElement ManualRecord(int pid, DateTimeOffset start, bool apps = true) =>
    JsonSerializer.SerializeToElement(new { Phase = "Bakim", Manual = true, AppsOnly = apps, Pid = pid,
        StepName = "Uygulamalar", StepStarted = start });
Check(BackgroundMonitor.ParseManualStep(ManualRecord(Environment.ProcessId, now), true, now)?.Started == now,
    "manual step resumes in the same process");
Check(BackgroundMonitor.ParseManualStep(ManualRecord(-1, now), true, now) is null, "old worker cannot seed a new ETA");
Check(BackgroundMonitor.ParseManualStep(ManualRecord(Environment.ProcessId, now, false), true, now) is null,
    "standalone and full maintenance timers stay separate");
Check(BackgroundMonitor.ParseManualStep(ManualRecord(Environment.ProcessId, now.AddMinutes(1)), true, now) is null,
    "invalid future step start is ignored");
MonitorStatusReader.Step[] etaSteps = [new("Disk", "", 10), new("Olaylar", "", 20), new("AgirIsler", "", 30)];
var activeStage = new MonitorStatusReader.Status("Bakim", "", "Olaylar", "", 0, 16,
    now.LocalDateTime.AddSeconds(-5), now.LocalDateTime, Environment.ProcessId, true, null, null);
var etaHistory = new StepHistory();
etaHistory.Learn("Olaylar", 20);
etaHistory.Learn("Olaylar", 20);
var estimate = MonitorStatusReader.EstimateRemaining(activeStage, etaSteps, [], etaHistory, now.LocalDateTime);
Check(estimate is { Processed: 1, Seconds: 45, Percent: 25, WaitingForCurrent: false },
    "failed past stages are not counted again in remaining time");
Check(MonitorStatusReader.EstimateRemaining(activeStage, etaSteps, ["Disk", "Olaylar", "AgirIsler"],
    etaHistory, now.LocalDateTime) == estimate, "stale completion data cannot skip the current stage");
Check(MonitorStatusReader.EstimateRemaining(activeStage with { StepStarted = now.LocalDateTime.AddMinutes(-1) },
    etaSteps, ["Disk"], new Dictionary<string,double>(), now.LocalDateTime) is { Seconds: 30, WaitingForCurrent: true },
    "overrun reports waiting and time for later stages");

var plan = new MaintenanceSettings { BostaDakika = 16, BakimAraligiSaat = 24, DusukPildeBakimiErtele = false,
    LastMaintenanceAt = now.AddHours(-1), CpuEsigiYuzde = 30, AgEsigiKBs = 100 };
var idleEnough = TimeSpan.FromMinutes(16);
(TimeSpan Delay, string Reason)? Blocked(TimeSpan idle, DateTimeOffset? pause = null, DateTimeOffset? retry = null) =>
    BackgroundMonitor.WaitBeforeSampling(plan, now, idle, pause, retry);
Check(Blocked(idleEnough)?.Delay == TimeSpan.FromHours(23), "no system sampling before maintenance interval");
Check(Blocked(TimeSpan.Zero)?.Delay == TimeSpan.FromHours(23), "active use does not shorten the maintenance interval");
Check(Blocked(idleEnough, now.AddMinutes(12))?.Delay == TimeSpan.FromMinutes(12), "snooze expiration sets next check");
Check(Blocked(idleEnough, null, now.AddMinutes(10))?.Delay == TimeSpan.FromMinutes(10), "retry cooldown suspends measurement");
plan.LastMaintenanceAt = now.AddHours(-24);
Check(Blocked(TimeSpan.FromMinutes(15.75))?.Delay == TimeSpan.FromSeconds(15), "wake at the idle boundary");
Check(Blocked(idleEnough, now, now) == null, "sample load when both windows expire");
plan.LastMaintenanceAt = null;
Check(Blocked(TimeSpan.Zero)?.Delay == idleEnough, "first maintenance respects idle requirement");
Check(BackgroundMonitor.LoadReason(plan,null,0).Contains("ölçülüyor"), "first sample cannot start automatic maintenance");
Check(BackgroundMonitor.LoadReason(plan,31,0).StartsWith("İşlemci"), "busy CPU postpones maintenance");
Check(BackgroundMonitor.LoadReason(plan,2,101*1024).StartsWith("Ağ"), "busy network postpones maintenance");
Check(BackgroundMonitor.LoadReason(plan,30,100*1024).Contains("başlatılıyor"), "load at configured limits is accepted");
var networkMonitor = new SystemMonitor();
var initialRate = networkMonitor.MeasureNetwork(new() { ["wifi"] = (10_000_000, 1000), ["lan"] = (0, 0) }, 1000);
var busyRate = networkMonitor.MeasureNetwork(new() { ["lan"] = (600_000, 400_000) }, 6000);
Check(busyRate == 200_000 && BackgroundMonitor.LoadReason(plan, 1, busyRate).StartsWith("Ağ"),
    "disconnecting another adapter cannot hide an active transfer");
var connected = networkMonitor.MeasureNetwork(new() { ["lan"] = (600_000, 400_000), ["wifi"] = (90_000_000, 0) }, 7000);
var reset = networkMonitor.MeasureNetwork(new() { ["wifi"] = (10, 0) }, 8000);
Check(initialRate is null && connected is null && reset is null &&
    BackgroundMonitor.LoadReason(plan, 1, reset).Contains("ölçülüyor"),
    "new and reset adapter counters require fresh network samples before maintenance");
Check(networkMonitor.MeasureNetwork(new() { ["wifi"] = (100, 10) }, 10_000) == 50 &&
    networkMonitor.MeasureNetwork(new() { ["wifi"] = (100, 10) }, 10_000) is null,
    "network rate uses elapsed ticks and a zero sampling interval cannot authorize maintenance");
Check(BackgroundMonitor.LoadReason(plan,31,0) == BackgroundMonitor.LoadReason(plan,94,0),
    "sustained CPU load keeps a stable status");
Check(BackgroundMonitor.LoadReason(plan,1,101*1024) == BackgroundMonitor.LoadReason(plan,2,10240*1024),
    "sustained transfers keep a stable status");
foreach (var language in new[] { "en-US", "ru-RU" })
{
    var measuringNetwork = BackgroundMonitor.LoadReason(plan, 1, null);
    Check(UiTranslations.Translate(measuringNetwork, language) != measuringNetwork, "network samples translated " + language);
    foreach (var reason in new[] { BackgroundMonitor.LoadReason(plan,31,0),
                 BackgroundMonitor.LoadReason(plan,1,200*1024), "Pil düzeyi < %25. Otomatik bakım ertelendi." })
    {
        var translated = UiTranslations.Translate(reason, language);
        Check(!translated.Contains("ertelendi") && !translated.Contains("Pil düzeyi") && !translated.Contains("yüksek"),
            "translated standby condition " + language);
    }
}
using (var data = JsonDocument.Parse("""
    {"boSTaDaKiKa":34,"BakimAraligiSaat":48,"CpuEsigiYuzde":22,"AgEsigiKbs":344,
     "MinimumPilYuzdesi":32,"DusukPildeBakimiErtele":false,"OyunModuAcikTut":true,
     "DirectXShaderOnbellegiTemizle":false,"EkUygulamaOnbellegiTemizle":false,
     "Extra":{"BostaDakika":1},"TempEskiGun":43}
    """))
{
    var schedule = SettingsStore.ReadMonitorPlan(data.RootElement);
    Check(schedule.BostaDakika == 34 && schedule.BakimAraligiSaat == 48, "schedule reads case-insensitive top-level fields");
    Check(schedule.CpuEsigiYuzde == 22 && schedule.AgEsigiKBs == 344, "schedule load thresholds");
    Check(schedule.MinimumPilYuzdesi == 32 && !schedule.DusukPildeBakimiErtele && schedule.OyunModuAcikTut,
        "schedule power and game options");
    Check(!schedule.DirectXShaderOnbellegiTemizle && !schedule.EkUygulamaOnbellegiTemizle,
        "standby retry honors disabled shader and application cache cleanup");
    Check(schedule.AdditionalProperties is null && schedule.TempEskiGun == new MaintenanceSettings().TempEskiGun,
        "standby keeps only scheduling settings");
}
using (var data = JsonDocument.Parse("""{"BostaDakika":0,"BakimAraligiSaat":9999,"CpuEsigiYuzde":-1,"MinimumPilYuzdesi":2}"""))
{
    var schedule = SettingsStore.ReadMonitorPlan(data.RootElement);
    Check(schedule.BostaDakika == 1 && schedule.BakimAraligiSaat == 720 &&
        schedule.CpuEsigiYuzde == 5 && schedule.MinimumPilYuzdesi == 10, "same safety limits on the standby path");
}
using (var data = JsonDocument.Parse("""{"BostaDakika":"invalid"}"""))
{
    var rejected = false;
    try { SettingsStore.ReadMonitorPlan(data.RootElement); }
    catch (InvalidOperationException) { rejected = true; }
    Check(rejected, "invalid schedule requires full settings recovery");
}
var tick = new MaintenanceProgress("WinUpdate", "Windows", "Downloading", ["Temp"])
{
    WindowsUpdate = new WindowsUpdateProgress(false, 15, now, 60),
    UpdateSummary = ["WinUpdate|S|First"]
};
Check(!BackgroundMonitor.AutomaticProgress.SameSummary(null, tick), "first progress always writes a summary");
Check(BackgroundMonitor.AutomaticProgress.SameSummary(tick,
    tick with { Info = "Installing", WindowsUpdate = new WindowsUpdateProgress(true, 40, now, 80) }),
    "live progress does not rewrite the same summary");
Check(!BackgroundMonitor.AutomaticProgress.SameSummary(tick, tick with { UpdateSummary = ["WinUpdate|S|Next"] }),
    "summary changes with same number of entries are published");
Check(!BackgroundMonitor.AutomaticProgress.SameSummary(tick, tick with { CompletedSteps = ["Temp", "WinUpdate"] }),
    "completed steps are published");
Check(!BackgroundMonitor.AutomaticProgress.SameSummary(tick, tick with { StepName = "Suruculer" }),
    "stage transitions are published");
var durations = new StepHistory { ["GeriYukleme"] = 10 };
var automatic = new BackgroundMonitor.AutomaticProgress("test", plan, durations, now, 1000);
automatic.Finish(["GeriYukleme"], 21000);
automatic.Finish(["GeriYukleme"], 41000);
Check(Math.Abs(durations["GeriYukleme"] - 13.5) < .001, "ETA learns a completed stage only once");
foreach(var seconds in new[] { 1, 86401 })
{
    var invalid = new BackgroundMonitor.AutomaticProgress("test", plan, durations, now, 1000);
    invalid.Finish(["GeriYukleme"], 1000L + seconds * 1000L);
    Check(Math.Abs(durations["GeriYukleme"] - 13.5) < .001, "ignore implausible stage duration " + seconds);
}
Check(MaintenancePlan.NextRun(now, 24) - now == TimeSpan.FromHours(24), "24-hour interval preserved");
Check(MaintenancePlan.NextRun(now.ToOffset(TimeSpan.FromHours(-5)), 24) == now.AddHours(24),
    "schedule preserves elapsed hours across offset changes");
Check(MaintenancePlan.NextRun(DateTimeOffset.MaxValue, 24) is null, "invalid date cannot overflow next run");
plan.LastMaintenanceAt = DateTimeOffset.MaxValue;
Check(Blocked(idleEnough) is { Reason: MaintenancePlan.InvalidLastRun, Delay.TotalMinutes: 30 },
    "invalid timestamp defers maintenance safely");
plan.LastMaintenanceAt = null;
Check(Blocked(TimeSpan.Zero)?.Delay == TimeSpan.FromMinutes(16), "normal idle delay after invalid date correction");
Check(!MonitorStatusReader.IsWorkerName("PowerShell") && !MonitorStatusReader.IsWorkerName("IdleCareSetup"),
    "unrelated process cannot own an active maintenance record");
Check(MonitorStatusReader.IsWorkerName("idlecare"), "monitor process recognized");
foreach (var lang in new[] { "en-US", "ru-RU" })
    Check(UiTranslations.Translate(MaintenancePlan.InvalidLastRun, lang) != MaintenancePlan.InvalidLastRun,
        "invalid date warning localized " + lang);

Check(SettingsStore.MergeCompletion(DateTimeOffset.MaxValue, now, now) == now,
    "successful manual completion repairs an invalid future date");
Check(SettingsStore.MergeCompletion(now, now.AddHours(-2), now) == now,
    "delayed completion cannot roll a valid schedule back");
Check(SettingsStore.MergeCompletion(now, null, now) == now, "skipped heavy step keeps its previous date");
Check(SettingsStore.MergeCompletion(now, DateTimeOffset.MaxValue, now) == now,
    "stale future candidate cannot overwrite a valid time");
Check(SettingsStore.ParseTimestamp(now.ToString("O", CultureInfo.InvariantCulture)) == now,
    "exact timestamp and offset round trip");
foreach (var broken in new[] { "", "not a date", "2026-01-", "14:08:43", "2026-11-30" })
    Check(SettingsStore.ParseTimestamp(broken) is null, "incomplete maintenance time rejected " + broken);
var previousCulture = CultureInfo.CurrentCulture;
try
{
    CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
    Check(SettingsStore.ParseTimestamp("2026-07-01 +03:00") is null &&
        SettingsStore.ParseTimestamp("31.12.2025 -08:00") is null, "an offset cannot replace a missing time of day");
    Check(SettingsStore.ParseTimestamp("2026-07-01T00:00:00+03:00") ==
        new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.FromHours(3)), "explicit midnight remains valid");
    Check(SettingsStore.ParseTimestamp("03/05/2025 11:00:00") is { Day: 3, Month: 5 },
        "legacy local time interpreted consistently");
}
finally { CultureInfo.CurrentCulture = previousCulture; }
var invalidTime = new MaintenanceSettings { InvalidMaintenanceTimestamp = true };
plan.CopyMaintenanceTimes(invalidTime);
Check(Blocked(idleEnough)?.Reason == MaintenancePlan.InvalidLastRun,
    "invalid timestamp defers automatic maintenance even when idle");
plan.CopyMaintenanceTimes(new MaintenanceSettings { LastMaintenanceAt = now.AddHours(3) });
Check(Blocked(idleEnough)?.Reason == MaintenancePlan.InvalidLastRun, "clock correction has an explicit warning");
plan.CopyMaintenanceTimes(new MaintenanceSettings { LastMaintenanceAt = now });
Check(Blocked(idleEnough)?.Delay == TimeSpan.FromHours(24), "completed run restores original interval");
Check(plan.BostaDakika == 16 && plan.BakimAraligiSaat == 24, "refreshing timestamps preserves editor preferences");
var weekly = new MaintenanceSettings { HaftalikAgirIsler = true, EskiBilesenleriTemizle = true, ResetBase = false };
Check(!MaintenancePlan.HeavyDue(weekly, false, now, DateTimeOffset.MaxValue) &&
    MaintenancePlan.HeavyDue(weekly, true, now, DateTimeOffset.MaxValue),
    "invalid weekly marker can be recovered by a manual run");
Check(!MaintenancePlan.HeavyDue(weekly, true, now, now.AddDays(-6)) &&
    MaintenancePlan.HeavyDue(weekly, false, now, now.AddDays(-7)), "weekly boundary unchanged");
Check(IdleCarePaths.StateDirectories.SequenceEqual([IdleCarePaths.UserStateDirectory]),
    "live maintenance state is scoped to the current account");
Check(SafeRestartService.LostIdle(false, 16, TimeSpan.FromSeconds(1)), "activity cancels an idle-only restart");
Check(!SafeRestartService.LostIdle(false, 16, TimeSpan.FromMinutes(16)), "idle threshold is inclusive");
Check(!SafeRestartService.LostIdle(true, 16, TimeSpan.Zero), "immediate option is independent of idle input");
Check(SafeRestartService.LostIdle(false, 0, TimeSpan.Zero), "invalid threshold cannot bypass active input");
Check(MonitorStatusReader.RestartCountdown(TimeSpan.FromSeconds(119.6), "tr-TR").StartsWith("2 dk 0 sn "),
    "countdown rounds before splitting minutes and seconds");
Check(MonitorStatusReader.RestartCountdown(TimeSpan.FromSeconds(-2), "tr-TR").StartsWith("0 sn "),
    "countdown cannot go negative");
var cancelledRestart = new MaintenanceResult { RestartCancelled = true, DeletedFiles = 4 };
foreach (var language in new[] { "tr-TR", "en-US", "ru-RU" })
{
    var message = UiTranslations.Translate(SafeRestartService.CancelledMessage, language);
    var report = cancelledRestart.SummaryForLanguage(language);
    Check(report.EndsWith(message) && report.Contains("4") && !report.Contains(UiTranslations.Translate("Bakım iptal edildi.", language)),
        "restart cancellation preserves the completed maintenance result " + language);
    Check(language == "tr-TR" || !MonitorStatusReader.RestartCountdown(TimeSpan.FromSeconds(72), language).Contains("kaldı"),
        "countdown localized " + language);
}

var badBatch = new AppBatchProgress(2, 0, 0, null, 30, 40);
var downloadStage = activeStage with { StepName = "WinUpdate", Updated = null,
    StepStarted = now.LocalDateTime, WindowsUpdate = new(false, 50, now, 60) };
var downloadEta = MonitorStatusReader.EstimateRemaining(downloadStage, [new("WinUpdate", "", 60)],
    [], new Dictionary<string, double>(), now.LocalDateTime.AddSeconds(10));
Check(!badBatch.IsValid, "active package must have a start time");
Check((badBatch with { Started = now }).IsValid, "timed package accepted");
Check((badBatch with { CurrentSeconds = 0 }).IsValid, "between-package snapshot accepted");
Check(!(badBatch with { Processed = 2, Started = now }).IsValid, "completed queue has no active package");
Check(downloadEta.Seconds == 50, "missing sample time must not freeze Windows ETA");
Check(MonitorStatusReader.EstimateRemaining(downloadStage with { Updated = now.LocalDateTime.AddSeconds(5) },
    [new("WinUpdate", "", 60)], [], new Dictionary<string, double>(), now.LocalDateTime.AddSeconds(10)).Seconds == 55,
    "valid Windows progress retains its original sample time");
Check(SettingsStore.ParseTimestamp("14:08:43.100") is null && SettingsStore.ParseTimestamp("08:43:21 -03:00") is null,
    "fractional seconds and zone signs are not dates");
Check(SettingsStore.ParseTimestamp("2026-01-21T09:00:00+03:00") is { Month: 1, Day: 21 }, "ISO date without fractions accepted");

// Use an in-memory definition only. Never register or run a real task in this suite.
dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
scheduler.Connect();
dynamic taskDefinition = MonitoringTaskInstaller.BuildDefinition((object)scheduler, WindowsContext.CurrentUserSid());
Check((bool)!taskDefinition.Settings.DisallowStartIfOnBatteries, "battery logon allowed");
Check((bool)!taskDefinition.Settings.StopIfGoingOnBatteries, "unplugging does not terminate the monitor");
Check((string)taskDefinition.Settings.ExecutionTimeLimit == "PT0S", "no 72-hour timeout");
Check((int)taskDefinition.Actions.Count == 1 && (string)taskDefinition.Actions.Item(1).Arguments == "--background",
    "one background command");
Check((int)taskDefinition.Triggers.Count == 1 && (int)taskDefinition.Triggers.Item(1).Type == 9 &&
    !string.IsNullOrEmpty((string)taskDefinition.Triggers.Item(1).UserId), "account-specific logon trigger");
Check((int)taskDefinition.Principal.LogonType == 3 && (int)taskDefinition.Settings.MultipleInstances == 2,
    "interactive task ignores duplicate starts");
Check(MonitoringTaskInstaller.ApplyUpgradePolicy((object)taskDefinition, false)
    && !(bool)taskDefinition.Triggers.Item(1).Enabled && (bool)taskDefinition.Settings.Enabled
    && (bool)taskDefinition.Settings.AllowDemandStart,
    "manual-only upgrade turns off logon without preventing a later manual start");
Check(MonitoringTaskInstaller.ApplyUpgradePolicy((object)taskDefinition, true)
    && (bool)taskDefinition.Triggers.Item(1).Enabled, "a later upgrade can restore automatic logon");
dynamic unrelated = MonitoringTaskInstaller.BuildDefinition((object)scheduler, WindowsContext.CurrentUserSid());
unrelated.Actions.Item(1).Arguments = "--other";
Check(!MonitoringTaskInstaller.ApplyUpgradePolicy((object)unrelated, false) && (bool)unrelated.Triggers.Item(1).Enabled,
    "an unrelated command is never modified by monitor upgrade");
unrelated.Actions.Item(1).Arguments = "--background";
unrelated.Triggers.Create(1);
Check(!MonitoringTaskInstaller.ApplyUpgradePolicy((object)unrelated, false) && (bool)unrelated.Triggers.Item(1).Enabled,
    "a custom task with other triggers is preserved");
taskDefinition.Settings.Enabled = false;
taskDefinition.Settings.DisallowStartIfOnBatteries = true;
taskDefinition.Settings.StopIfGoingOnBatteries = true;
taskDefinition.Settings.ExecutionTimeLimit = "PT72H";
Check(MonitoringTaskInstaller.ApplyUpgradePolicy((object)taskDefinition, true), "a stopped monitor accepts policy refresh");
Check((bool)!taskDefinition.Settings.Enabled && (bool)!taskDefinition.Settings.DisallowStartIfOnBatteries &&
    (bool)!taskDefinition.Settings.StopIfGoingOnBatteries && (string)taskDefinition.Settings.ExecutionTimeLimit == "PT0S",
    "updating a disabled definition preserves its disabled state");
WindowsCompatibilityTests.Run(Check);
MaintenanceOptionsTests.Run(Check);
CycleTests.Run(Check);
TimingRegressionTests.Run(Check);
PackageRegressionTests.Run(Check);
OutcomeAuditTests.Run(Check);
DriveAuditTests.Run(Check);
CacheAuditTests.Run(Check);
CacheTests.Run(Check);
ShaderLockTests.Run(Check);
SmartCleanupTests.Run(Check);
MaintenanceOutcomeTests.Run(Check);
GamingSettingsTests.Run(Check);
PrivacyTests.Run(Check);
EtaTests.Run(Check);
BackupWindowsTests.Run(Check);
FileBackupStoreTests.Run(Check);
BackupIntegrationTests.Run(Check);
TrayTests.Run(Check);
Console.WriteLine($"{count} checks passed");
