using IdleCare.Desktop;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using static IdleCare.Desktop.SystemMaintenanceSteps;

internal static class DiagnosticTests
{
    internal static void Run(Action<bool, string> check)
    {
        static ProcessOutput Exit(uint code) => new(unchecked((int)code), "", "");
        static string En(string text) => UiTranslations.Translate(text, "en-US");
        var calls = new List<string>();
        var none = new ProcessOutput(0, "No available upgrade found.", "");
        var result = ReadUpgradeList("alias", true, (exe, args) =>
        {
            calls.Add(exe + " " + string.Join(" ", args));
            return exe == "alias" ? Exit(1) : none;
        }, () => "registered", out var warning, out var client);
        check(calls.Count == 2 && calls[1].StartsWith("registered upgrade ") && calls.All(c => !c.Contains("--all"))
            && warning == null && result == none, "Win10 silent alias retries the registered executable for listing only");
        var package = new WingetUpgradeEntry("Vendor.Test", "Test", "1", "2", "winget");
        check(client.Path == "registered" && client.UpgradeArgs(package).Contains("--include-unknown")
            && client.VerifyArgs(package).Contains("--disable-interactivity"), "working WinGet client survives through upgrade and verification");
        var englishTable = new ProcessOutput(0, "Name Id Version Available Source\n--------------------------------\nTest Vendor.Test 1 2 winget", "");
        var unsupportedTable = new ProcessOutput(0, "Nom Id Version Disponible Source\n--------------------------------\nTest Vendor.Test 1 2 winget", "");
        result = ReadUpgradeList("winget", true, (_, args) => args.Contains("--output-locale") ? englishTable : unsupportedTable,
            () => null, out _, out var localized);
        check(result == englishTable && localized.VerifyArgs(package).TakeLast(2).SequenceEqual(["--output-locale", "en-US"])
            && !client.VerifyArgs(package).Contains("--output-locale"),
            "a successful English listing fallback also applies to version verification in that batch");
        calls.Clear();
        result = ReadUpgradeList("winget", true, (_, args) =>
        {
            calls.Add(string.Join(" ", args));
            return calls.Count <= 2 ? Exit(0x8A150002) : none;
        }, () => null, out warning, out var legacy);
        check(calls.Count == 3 && calls[2] == "upgrade --accept-source-agreements" && result == none,
            "older App Installer can list updates without unsupported flags");
        check(!legacy.UpgradeArgs(package).Contains("--include-unknown") && !legacy.VerifyArgs(package).Contains("--disable-interactivity")
            && legacy.UpgradeArgs(package).Contains("--exact") && legacy.UpgradeArgs(package).Contains("--version"),
            "legacy WinGet keeps exact target but omits rejected switches");
        ReadUpgradeList("winget", true, (_, args) => args.Contains("--disable-interactivity") ? Exit(0x8A150002) : none,
            () => null, out _, out var partial);
        check(partial.IncludeUnknown && !partial.DisableInteractivity && client.DisableInteractivity,
            "only rejected switches are removed and unrelated batches are unchanged");
        foreach (var code in new uint[] { 0x8A150014, 0x8A15002B })
        {
            var count = 0;
            result = ReadUpgradeList("winget", false, (_, _) => { count++; return Exit(code); }, () => null, out warning, out _);
            check(result.ExitCode == 0 && count == 1 && warning == null, $"WinGet no matches 0x{code:X8} does not cause a failure");
        }
        result = ReadUpgradeList("winget", false, (_, args) => args.Contains("--source") ? none : Exit(0x8A15001B),
            () => null, out warning, out _);
        check(result == none && warning != null && En(warning).Contains("Only the winget source") && warning.Contains("0x8A15001B"),
            "unavailable Store allows public catalog check without hiding partial coverage");
        try
        {
            ReadUpgradeList("winget", false, (_, _) => Exit(0x80004005), () => null, out _, out _);
            check(false, "silent failure must not be treated as no updates");
        }
        catch (InvalidOperationException ex)
        {
            check(En(ex.Message).Contains("App Installer") && ex.Message.Contains("0x80004005"),
                "silent WinGet failure preserves the original numeric error and recovery action");
        }
        check(En("WinGet hata ayrıntısı döndürmedi.") == "WinGet returned no error details.", "legacy WinGet warning is localized");
        check(En(ListingFailure(Exit(0))).Contains("no update list") && !ListingFailure(Exit(0)).Contains("0x00000000"),
            "empty WinGet output does not display success code as an error");
        check(En(ListingFailure(Exit(0x80072EE2))).Contains("temporarily unavailable"),
            "silent network timeout still includes connectivity guidance");
        var deniedReads = 0;
        try
        {
            ReadUpgradeList("winget", false, (_, _) => ++deniedReads == 1 ? Exit(5) : none, () => null, out _, out _);
            check(false, "permission failure cannot turn into an empty catalog");
        }
        catch (InvalidOperationException ex)
        {
            check(deniedReads == 1 && ex.Message.Contains("0x00000005"), "permission failure keeps its code without retrying unrelated sources");
        }
        calls.Clear();
        var sources = DiagnosticsService.ReadWinGetSourcesAsync("alias", () => "registered", (path, args, timeout, _) =>
        {
            calls.Add(path + " " + string.Join(" ", args));
            return Task.FromResult(path == "alias" ? new DiagnosticsService.ProcessOutput(1, "", "")
                : args.Contains("--disable-interactivity") ? new DiagnosticsService.ProcessOutput(unchecked((int)0x8A150002), "", "")
                : new DiagnosticsService.ProcessOutput(0, "test", ""));
        }, default).GetAwaiter().GetResult();
        check(sources.Output == "test" && calls.Count == 3 && calls[2] == "registered source export",
            "network diagnostics use the working client and respect legacy source export syntax");
        using var canceled = new CancellationTokenSource();
        try
        {
            DiagnosticsService.ReadWinGetSourcesAsync("alias", () => "registered", (_, _, _, _) =>
            {
                canceled.Cancel();
                return Task.FromResult(new DiagnosticsService.ProcessOutput(1, "", ""));
            }, canceled.Token).GetAwaiter().GetResult();
            check(false, "canceled source check cannot retry");
        }
        catch (OperationCanceledException) { check(true, "source fallback respects cancellation"); }
        var disks = DiagnosticsService.ParseDiskHealth("""[{"Health":1,"Media":4},{"Health":3,"Media":3}]""");
        check(disks[0] is { Health: "Warning", Media: "SSD" } && disks[1] is { Health: "Unknown", Media: "HDD" },
            "numeric Windows drive states are distinguished from media types");

        foreach (var full in new[] { false, true })
        {
            string? script = null;
            var verified = DefenderScan.Run(full, "tool", (exe, args, _) =>
            {
                if (exe == "tool") return new(2, "CmdTool error 0x80004005", "");
                script = args.Last();
                return new(0, "VERIFIED\r\n", "");
            });
            var mode = full ? "FullScan" : "QuickScan";
            check(verified.Success && script!.Contains("Start-MpScan -ScanType " + mode)
                && script.Contains(mode + "EndTime") && En(verified.Message).Contains(full ? "full scan" : "quick scan"),
                "Defender alternate path verifies the matching scan type " + mode);
        }
        foreach (var (status, expected) in new[] { ("OFF", "service"), ("ACTIVE", "already running"), ("", "Could not confirm") })
        {
            var unknown = DefenderScan.Run(false, "tool", (exe, _, _) => exe == "tool" ? Exit(0x80004005) : new(0, status, ""));
            check(!unknown.Success && unknown.Message.Contains("0x80004005") && En(unknown.Message).Contains(expected, StringComparison.OrdinalIgnoreCase),
                "unconfirmed Defender scan remains a warning " + expected);
        }
        foreach (var code in new uint[] { 2, 5, 0x80070422, 0x80070005 })
        {
            var count = 0;
            var blocked = DefenderScan.Run(false, "tool", (_, _, _) => { count++; return Exit(code); });
            check(!blocked.Success && count == 1, $"Defender service, detection or access error 0x{code:X8} is not retried");
        }
        var denied = DefenderScan.Run(false, "tool", (_, _, _) => throw new Win32Exception(5));
        check(!denied.Success && denied.Message.Contains("0x00000005"), "access denied remains a scan warning");
        foreach (var (exit, output) in new[]
        {
            (unchecked((int)0x80070005), "Failed with 0x80004005"),
            (2, "Generic 0x80004005, reason 0x80070005")
        })
        {
            var attempts = 0;
            var conflict = DefenderScan.Run(false, "tool", (_, _, _) =>
            {
                attempts++;
                return new(exit, output, "");
            });
            check(!conflict.Success && attempts == 1 && conflict.Message.Contains("0x80070005"),
                $"specific Defender error takes priority over generic failure ({exit})");
        }
        var timedOut = DefenderScan.Run(false, "tool", (exe, _, _) =>
            exe == "tool" ? Exit(0x80004005) : throw new TimeoutException());
        check(!timedOut.Success && timedOut.Message.Contains("zaman aşımına") && timedOut.Message.Contains("0x80004005"),
            "Defender fallback timeout preserves the original failure and identifies the timeout");
        try
        {
            DefenderScan.Run(false, "tool", (exe, _, _) => exe == "tool" ? Exit(0x80004005) : throw new OperationCanceledException());
            check(false, "Defender must propagate cancellation");
        }
        catch (OperationCanceledException) { check(true, "Defender preserves cancellation during fallback"); }

        var lines = new List<RepairLine>();
        var files = new List<string>();
        void Repair(Func<string, string[], int> run, Func<bool>? restart = null)
        {
            files.Clear();
            lines.Clear();
            RepairTools.RunRepair((file, args) => { files.Add(file + " " + string.Join(' ', args)); return run(file, args); },
                restart ?? (() => false), lines.Add);
        }
        Repair((_, _) => 0);
        check(files.Count == 7 && files.Where(x => x.StartsWith("dism")).All(x => x.Contains("/NoRestart"))
            && lines.Count(x => x.Status == "Komut tamamlandı.") == 7, "repair reports each completed command without automatic restart");
        Repair((_, args) => args.Contains("/RestoreHealth") ? 5 : 0);
        check(files.Count == 3 && lines.Any(x => x.Code == 5) && lines.Last().Status.Contains("durduruldu"),
            "failed component repair stops subsequent commands");
        Repair((f, _) => f == "sfc.exe" ? 1 : 0);
        check(!files.Any(x => x.Contains("StartComponentCleanup")) && lines.Any(x => x.Status.Contains("atlandı")),
            "component cleanup is skipped if system file verification fails");
        Repair((_, _) => 3010);
        check(files.Count == 1 && lines.Last().Code == 3010, "repair stops for requested restart");
        Repair((_, _) => 0, () => files.Count > 0);
        check(files.Count == 1 && lines.Last().Status.Contains("yeniden"), "pending reboot is checked again between repair steps");
        var rows = new Dictionary<string, RepairLine>();
        RepairTools.UpdateRows(rows, new("DISM", "Komut tamamlandı."));
        RepairTools.UpdateRows(rows, new("SFC", "Çalışıyor…"));
        RepairTools.UpdateRows(rows, new("", "Araç sonucu doğrulanamadı.", 5));
        check(rows.Count == 2 && rows["SFC"].Code == 5 && rows["DISM"].Status == "Komut tamamlandı.",
            "worker disconnect finalizes only the interrupted row");
        check(RepairTools.Worker(["--diagnostics-action", "other", "sid", Guid.NewGuid().ToString("N")]) == 1 &&
            RepairTools.Worker(["--diagnostics-action", "repair", "sid", "bad"]) == 1, "repair helper rejects unknown actions and malformed pipe names");
        TestToolProgress(check);
        TestPartialResults(check);
    }

    private static void TestPartialResults(Action<bool, string> check)
    {
        const string listing = """
            {"schemaVersion":1,"command":"updates","type":"item","data":{"packageId":"Good_123456789abcd","version":"2.0","status":"StoreUpdateAvailable"}}
            {"schemaVersion":1,"command":"updates","type":"item","data":{"packageId":"Bad_123456789abcd","version":null,"status":"StoreUpdateAvailable"}}
            {"schemaVersion":1,"command":"updates","type":"item","data":{"packageId":"Other_123456789abcd","version":"1.0","status":"StoreUpdateAvailable"}}
            {"schemaVersion":1,"command":"updates","type":"completed","data":{"status":"succeeded","partial":false,"count":3}}
            """;
        var parsed = StoreAppUpdates.Parse(new(0, listing, ""), "updates", false);
        var good = StoreAppUpdates.Collect(parsed, false, null, _ => throw new Exception(), default, out var rejected);
        check(good.Count == 2 && rejected.SetEquals(["Bad_123456789abcd"]),
            "bad version in a complete Store list only blocks the invalid row");
        try
        {
            StoreAppUpdates.Parse(new(0, listing.Replace("false", "true"), ""), "updates", false);
            check(false, "partial catalog must still be rejected");
        }
        catch (InvalidOperationException) { check(true, "a partial Store catalog cannot drive updates"); }
        try
        {
            StoreAppUpdates.Parse(new(0, listing.Replace("updates", "update"), ""), "update", false);
            check(false, "invalid verification row must never count as installed");
        }
        catch (InvalidDataException) { check(true, "Store verification still rejects unreadable package versions"); }
        StoreAppUpdates.Package[] items = new[] { "A", "B", "C", "D" }.Select(id =>
            new StoreAppUpdates.Package(id, id, "1.0", "StoreUpdateAvailable", null)).ToArray();
        StoreAppUpdates.Package Query(string id) => id == "B" ? throw new TimeoutException()
            : new(id, id, "1.0", id == "D" ? "Unknown" : "StoreUpdateAvailable", "store-" + id);
        var updates = StoreAppUpdates.Collect(items, true, null, Query, default, out var warning);
        check(updates.Select(x => x.Id).SequenceEqual(["A", "C"]) && warning.SetEquals(["B", "D"]),
            "unreadable or unrecognized Store items leave other offers available");
        var scan = new AppUpdateScan(updates, null, null) { UnavailableStorePackages = warning };
        check(scan.StoreErrorFor("b") != null && scan.StoreErrorFor("other") == null && scan.Warnings.Any(),
            "a Store package error cannot mark unrelated packages as failed");
        updates = StoreAppUpdates.Collect(items, true, [new PackageKey("C", StoreAppUpdates.Source)],
            id => id == "C" ? Query(id) : throw new Exception("unrequested lookup"), default, out warning);
        check(updates is [{ Id: "C" }] && warning.Count == 0, "Store retry only queries selected families");
        try
        {
            StoreAppUpdates.Collect(items, true, null, _ => throw new OperationCanceledException(), default, out _);
            check(false, "Store cancellation must propagate");
        }
        catch (OperationCanceledException) { check(true, "Store cancellation does not become a package warning"); }
        check(ProcessMayBeRunning(() => throw new Win32Exception(5)) && !ProcessMayBeRunning(() => true),
            "an inaccessible process is not mistaken for an exited one");
        var open = true;
        var gate = new MaintenanceGate("IdleCare.Test." + Guid.NewGuid().ToString("N"), () => false, () => false, () => open);
        var blocked = false;
        try { gate.Run<bool>(() => throw new Exception("unexpected work")); }
        catch (MaintenanceBlockedException ex) { blocked = ex.Message == MaintenanceGate.MemoryBusy; }
        open = false;
        check(blocked && gate.Run(() => true), "memory diagnostic blocks conflicting work only while open");
        var temp = Directory.CreateTempSubdirectory("IdleCare-BatteryTest-");
        try
        {
            var result = DiagnosticsService.ReadBatteryHealthAsync(temp.FullName, (_, args, _, _) =>
            {
                if (args.Contains("/xml")) throw new Win32Exception(5);
                File.WriteAllText(args.Last(), "sample report");
                return Task.FromResult(new DiagnosticsService.ProcessOutput(0, "", ""));
            }, default).GetAwaiter().GetResult();
            check(result.HealthPercent == null && File.ReadAllText(result.ReportPath) == "sample report",
                "Windows battery report remains available when optional XML generation fails");
            check(UiTranslations.Translate(result.Summary, "en-US").StartsWith("Windows could not read") &&
                UiTranslations.Translate(result.Summary, "ru-RU").Contains("аккумулятора"),
                "unavailable battery capacity message is fully localized");
        }
        finally { temp.Delete(true); }
    }

    private static void TestToolProgress(Action<bool, string> check)
    {
        var messages = new List<RepairLine>();
        Process? StartStub(ProcessStartInfo request)
        {
            check(request.Verb == "runas" && request.ArgumentList is ["--diagnostics-action", "repair", _, _],
                "repair asks for elevation once using a fixed action");
            var script = """
                $ErrorActionPreference='Stop'
                $p=[IO.Pipes.NamedPipeClientStream]::new('.', 'IdleCare-Tools-IDPLACEHOLDER', 'Out', 'None', 'Identification')
                $p.Connect(3000)
                $w=[IO.StreamWriter]::new($p)
                $w.WriteLine('{"Step":"SFC","Status":"Çalışıyor…"}')
                $w.WriteLine('{"Step":"SFC","Status":"Komut hata döndürdü.","Code":5}')
                $w.Dispose()
                $p.Dispose()
                """.Replace("IDPLACEHOLDER", request.ArgumentList[3]);
            // Only the unprivileged test script runs. It sends two synthetic results, never an OS command.
            return Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,
                "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "-NoProfile", "-NonInteractive", "-EncodedCommand",
                    Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)) }
            });
        }
        RepairTools.RunAsync(false, messages.Add, StartStub).GetAwaiter().GetResult();
        check(messages is [{ Status: "Çalışıyor…" }, { Step: "SFC", Code: 5 }],
            "repair progress and error codes reach the UI over a local worker connection");
    }
}
