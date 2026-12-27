using IdleCare.Desktop;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

internal static class WindowsCompatibilityTests
{
    internal static void Run(Action<bool, string> check)
    {
        string[] headers = ["Sürücü", "Tür", "Durum", "Sıcaklık", "Yıpranma", "Hatalar", "Kapasite"];
        string[] expected = ["Drive", "Type", "Status", "Temperature", "Wear", "Errors", "Capacity"];
        check(headers.Select(h => UiTranslations.Translate(h, "en-US")).SequenceEqual(expected),
            "drive headings in English without partial word replacements");
        check(headers.Select(h => UiTranslations.Translate(h, "ru-RU")).SequenceEqual(
            ["Диск", "Тип", "Состояние", "Температура", "Износ", "Ошибки", "Ёмкость"]),
            "drive headings in Russian");
        check(UiTranslations.Translate("Hatalar", "tr-TR") == "Hatalar" &&
            UiTranslations.Translate("Türkçe", "en-US") != "Typekçe", "short column labels never change other words");
        check(UiTranslations.Translate("Geri yükleme noktası oluşturulamadı; bakım güvenlik için durduruldu.", "en-US") ==
              "Could not create a restore point. Maintenance stopped for safety.", "old safety stop notes are fully localized");
        check(UiTranslations.Translate("Defender hızlı taraması başarısız oldu.", "en-US") ==
              "Microsoft Defender quick scan failed.", "old Defender failure notes are fully localized");

        check(UiTranslations.Translate(DiagnosticsService.JoinMetrics("0", "0"), "en-US") == "Read: 0 · Write: 0",
            "equal drive error counts retain both translated labels");
        WinGet(check);
        Defender(check);
        Restore(check);
    }

    private static void Restore(Action<bool, string> check)
    {
        var delayed = new SystemMaintenanceSteps.RestorePointInfo(17, "IdleCare Bakım test");
        int reads = 0;
        check(SystemMaintenanceSteps.VerifyNewRestorePoint(delayed.Description,
                () => ++reads < 6 ? [] : [delayed], default, 0)?.Single() == delayed,
            "a delayed Windows restore point is still confirmed after the old four-poll deadline");
        int calls = 0;
        var verified = SystemMaintenanceSteps.CreateVerifiedPoint(delayed.Description,
            () => ++calls == 1 ? 0x80042316u : 0u, () => calls == 1 ? [] : [delayed], default, 0);
        check(verified?.Single() == delayed && calls == 2, "busy shadow copy service recovers without skipping verification");
        calls = 0;
        verified = SystemMaintenanceSteps.CreateVerifiedPoint(delayed.Description,
            () => { calls++; return 0x80070425; }, () => [delayed], default, 0);
        check(calls == 1 && verified?.Single() == delayed, "a late successful creation cannot cause a duplicate request");
        calls = 0;
        verified = SystemMaintenanceSteps.CreateVerifiedPoint(delayed.Description,
            () => { calls++; return 0; }, () => [], default, 0);
        check(calls == 1 && verified == null, "a throttled success cannot authorize maintenance or trigger repeated creation");
        calls = reads = 0;
        try
        {
            verified = SystemMaintenanceSteps.CreateVerifiedPoint(delayed.Description,
                () => { calls++; return 0x80042316; },
                () => ++reads == 1 ? throw new System.Runtime.InteropServices.COMException("Busy", unchecked((int)0x8001010A)) : [delayed],
                default, 0);
        }
        catch (System.Runtime.InteropServices.COMException) { verified = null; }
        check(calls == 1 && reads == 2 && verified?.Single() == delayed,
            "retry a temporary read failure before making another restore request");
        var denied = new MaintenanceResult();
        calls = 0;
        try
        {
            SystemMaintenanceSteps.CreateVerifiedPoint(delayed.Description,
                () => { calls++; return 0x80070005; }, () => [delayed], default, 0);
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            denied.StopForRestore(SystemMaintenanceSteps.RestoreIssue(unchecked((uint)ex.ErrorCode)));
        }
        check(calls == 1 && denied.Outcome == "SafetyStopped" && denied.SummaryLines.Single().Contains("0x80070005")
            && UiTranslations.Translate(denied.RestoreMessage, "en-US").Contains("administrator"),
            "permission failure retains Windows code and specific localized remedy");
        check(UiTranslations.Translate(SystemMaintenanceSteps.RestoreIssue(0x8004231F), "en-US").Contains("space"),
            "insufficient restore storage has a distinct action");
        var cancelled = new CancellationTokenSource();
        bool stopped = false;
        try
        {
            SystemMaintenanceSteps.CreateVerifiedPoint(delayed.Description,
                () => { cancelled.Cancel(); return 0x80042316; }, () => [delayed], cancelled.Token, 0);
        }
        catch (OperationCanceledException) { stopped = true; }
        check(stopped, "cancellation during restore retry does not permit cleanup");
    }

    private static void WinGet(Action<bool, string> check)
    {
        var old = MonitorStatusReader.ResultDescription(@"WinGet: An error occurred trying to start process 'C:\Users\demo\AppData\Local\Microsoft\WindowsApps\winget.exe' with working directory 'C:\Windows\system32'. Erişim engellendi.");
        check(!old.Contains("demo") && UiTranslations.Translate(old, "en-US").Contains("App Installer"),
            "saved WinGet alias errors are localized without user paths");
        var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "winget.exe");
        const string registered = @"D:\WindowsApps\Microsoft.DesktopAppInstaller_1.27.10.0_x64__8wekyb3d8bbwe\winget.exe";
        var start = new ProcessStartInfo(alias) { ArgumentList = { "upgrade", "--id", "Vendor.App" } };
        var paths = new List<string>();
        string Launch(ProcessStartInfo info)
        {
            paths.Add(info.FileName);
            if (info.FileName == alias) throw new Win32Exception(5, "Access denied");
            return string.Join(" ", info.ArgumentList);
        }
        var args = WinGetLauncher.Start(start, Launch, () => registered);
        check(paths.SequenceEqual([alias, registered]) && args == "upgrade --id Vendor.App" && start.FileName == alias,
            "WindowsApps alias access denied retries the registered executable with identical arguments");
        check(WinGetLauncher.Start(start, _ => 5, () => throw new Exception()) == 5,
            "a process that actually ran cannot trigger a second installation");
        bool denied = false;
        try { WinGetLauncher.Start(start, Launch, () => null); }
        catch (InvalidOperationException e) { denied = e.Message == WinGetLauncher.Denied && !e.Message.Contains(alias); }
        check(denied, "missing registered fallback yields a localized explanation without profile paths");
        var other = new ProcessStartInfo(@"C:\Tools\winget.exe");
        bool untouched = false;
        try { WinGetLauncher.Start<int>(other, _ => throw new Win32Exception(5), () => throw new Exception()); }
        catch (Win32Exception) { untouched = true; }
        check(untouched, "only the Windows App Installer alias permits fallback");
    }

    private static void Defender(Action<bool, string> check)
    {
        var service = SystemMaintenanceSteps.DefenderFailure(2, "CmdTool: Failed with hr = 0x800106BA.");
        check(service.Contains("0x800106BA") && UiTranslations.Translate(service, "en-US").Contains("service"),
            "Defender service error is more useful than generic exit 2");
        check(UiTranslations.Translate(SystemMaintenanceSteps.DefenderFailure(2, ""), "en-US").Contains("Protection history"),
            "Defender exit 2 is not reported as a clean scan");
        var root = Directory.CreateTempSubdirectory("IdleCare-Defender-");
        try
        {
            var legacy = Path.Combine(root.FullName, "MpCmdRun.exe");
            File.WriteAllText(legacy, "");
            var platform = root.CreateSubdirectory("Platform");
            string Tool(string dir)
            {
                var path = Path.Combine(platform.CreateSubdirectory(dir).FullName, "MpCmdRun.exe");
                File.WriteAllText(path, "");
                return path;
            }
            var latest = Tool("4.18.26110.10-0");
            Tool("4.18.26110.5-0");
            Tool("Temp");
            platform.CreateSubdirectory("4.18.26111.1-0");
            check(SystemMaintenanceSteps.FindDefenderTool(platform.FullName, legacy) == latest,
                "prefer newest complete Defender version, not folder timestamps or a partial download");
            var active = Tool("CurrentVersion");
            check(SystemMaintenanceSteps.FindDefenderTool(platform.FullName, legacy) == active,
                "use the active Defender platform first");
            check(SystemMaintenanceSteps.FindDefenderTool(Path.Combine(root.FullName, "missing"), legacy) == legacy,
                "legacy Defender executable still works without a platform folder");
        }
        finally { root.Delete(true); }
    }
}
