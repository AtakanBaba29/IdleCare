using IdleCare.Desktop;

internal static class MaintenanceOutcomeTests
{
    internal static void Run(Action<bool, string> check)
    {
        var failures = new List<string>();
        void Expect(bool ok, string message)
        {
            if (!ok) failures.Add(message);
            else check(ok, message);
        }
        var now = DateTimeOffset.Now;
        AppUpdateOutcome Attempt(string status) => new(now, "Vendor.App", "App", "1", "2", status, "", "winget");
        var failed = new MaintenanceResult();
        var full = new MaintenanceResult();
        full.CompletedSteps.AddRange(["GeriYukleme", "Temp", "Disk", "Uygulamalar", "DefenderTarama"]);
        full.AppUpdateResults.Add(Attempt("Failed"));
        full.SkipFile("Cache", 5);
        full.SummaryLines.Add("Uygulamalar|W|0/1");
        Expect(full.Outcome == "Warnings" && MaintenanceHistoryStore.CreateEntry(full).Status == "Uyarılarla tamamlandı",
            "one failed update cannot mark a completed maintenance run as failed");
        full.AppUpdatesCancelled = true;
        Expect(full.Outcome == "Cancelled", "a real cancellation overrides completed steps");
        failed.AppUpdateResults.Add(Attempt("Failed"));
        failed.SummaryLines.Add("Uygulamalar|W|1 başarısız");
        var error = new MaintenanceResult();
        error.SummaryLines.Add("Temp|E|Hata");
        var pending = new MaintenanceResult { RestartPending = true };
        var warning = new MaintenanceResult();
        warning.WarningSteps.Add("Temp");
        var cancelled = new MaintenanceResult { AppUpdatesCancelled = true };
        foreach (var status in new[] { "Skipped", "NotAvailable" })
        {
            var skipped = new MaintenanceResult();
            skipped.AppUpdateResults.Add(Attempt(status));
            SystemMaintenanceSteps.ReportAppSummary(skipped, "tr-TR", null, false);
            skipped.CompleteStep("Uygulamalar", 0);
            Expect(skipped.Outcome == "Warnings" && !skipped.MeasuredSteps.Contains("Uygulamalar")
                && skipped.SummaryLines.Single().StartsWith("Uygulamalar|W|"),
                $"a {status} update cannot show a success checkmark or teach ETA");
        }
        var success = new MaintenanceResult();
        success.AppUpdateResults.Add(Attempt("Updated"));
        SystemMaintenanceSteps.ReportAppSummary(success, "tr-TR", null, false);
        success.CompleteStep("Uygulamalar", 0);
        Expect(success.MeasuredSteps.Contains("Uygulamalar") && success.Outcome == "Completed",
            "a verified update is a usable ETA measurement");
        var fatalPending = new MaintenanceResult { RestartPending = true };
        fatalPending.SummaryLines.Add("Temp|E|Hata");
        Expect(fatalPending.Outcome == "Failed", "a pending restart cannot hide a fatal maintenance error");
        var info = new MaintenanceResult();
        info.SummaryLines.Add("Uygulamalar|I|Demo |E| Test |W| 2.0");
        info.CompleteStep("Uygulamalar", 0);
        Expect(info.Outcome == "Completed" && MaintenanceHistoryStore.CreateEntry(info).Status == "Tamamlandı",
            "a severity marker in an application name is not a maintenance failure");
        var entries = new[] { failed, error, pending, warning, cancelled, new MaintenanceResult() }
            .Select(result => MaintenanceHistoryStore.CreateEntry(result)).ToArray();
        Expect(entries[0].Status == "Başarısız" && entries[1].Status == "Başarısız", "failed runs match engine status in history");
        Expect(entries[2].Status == "Yeniden başlatma bekleniyor.", "restart is not completed in history");
        Expect(entries[3].Status == "Uyarılarla tamamlandı" && entries[4].Status == "İptal edildi",
            "warnings and cancellations retain their status");
        Expect(MaintenanceReport.Create(entries, now.AddMinutes(1)).Completed == 2, "monthly completed count excludes failures and pending restarts");
        Expect(MaintenanceHistoryStore.CreateEntry(failed, "Duraklatıldı").Status == "Duraklatıldı",
            "explicit interruption status takes precedence");
        foreach (var language in new[] { "en-US", "ru-RU" })
            Expect(new[] { "Tamamlandı", "Güvenlik için durduruldu", "Önceki kayıt", "Başarısız", "Duraklatıldı" }
                .All(text => UiTranslations.Translate(text, language) != text), "history labels translated " + language);

        var settings = new MaintenanceSettings
        {
            UygulamaHaricListesi = ["Vendor.Excluded"], MicrosoftUygulamalari = false,
            BilinmeyenSurumluleriDeGuncelle = false, AtlananSurumler = [new("Vendor.Skip", "winget", "2")]
        };
        var item = new WingetUpgradeEntry("Vendor.App", "Demo", "1", "2", "winget");
        List<WingetUpgradeEntry> hidden = [item with { Id = "Vendor.Excluded" }, item with { Id = "Microsoft.Example" },
            item with { Id = "Vendor.Unknown", Current = "Unknown" }, item with { Id = "Vendor.Skip" }];
        var run = new MaintenanceResult();
        void Skipped(WingetUpgradeEntry app, string reason) =>
            run.AppUpdateResults.Add(Attempt("Skipped") with { Id = app.Id, Detail = reason });
        var selection = SystemMaintenanceSteps.SelectCandidates(settings, hidden, null, run, null, Skipped);
        Expect(selection.Updates.Length == 0 && run.AppUpdateResults.Count == 0 && run.Outcome == "Completed",
            "maintenance ignores configured exclusions without generating failed attempts");
        var mixed = SystemMaintenanceSteps.SelectCandidates(settings, [.. hidden, item], null, run, null, Skipped);
        run.AppUpdateResults.Add(Attempt("Failed"));
        Expect(mixed.Updates.SequenceEqual([item]) && run.Outcome == "Failed", "exclusions cannot hide an actual batch failure");
        run.AppUpdateResults.Clear();
        SystemMaintenanceSteps.SelectCandidates(settings, hidden, [new("Vendor.Skip", "winget")], run, null, Skipped);
        Expect(run.AppUpdateResults is [{ Id: "Vendor.Skip", Status: "Skipped" }] && run.Outcome == "Warnings",
            "a changed manual selection still reports why it was skipped");
        var notepad = SystemMaintenanceSteps.GetPackageProcessNames("Notepad++.Notepad++");
        Expect(notepad.SetEquals(["notepad++"]), "Notepad++ cannot target Windows Notepad");
        var editor = SystemMaintenanceSteps.GetPackageProcessNames("Vendor.Editor");
        Expect(!editor.Contains("code"), "display name tokens cannot target an unrelated process");
        Expect(SystemMaintenanceSteps.GetPackageProcessNames("Microsoft.Teams").Contains("MS-Teams"),
            "exact process matching retains punctuation and ignores case");
        Expect(!SystemMaintenanceSteps.MatchesLaunchName("Notepad", "Notepad++", "Notepad++")
            && !SystemMaintenanceSteps.MatchesLaunchName("Other Notepad++", "Notepad++", "Notepad++")
            && SystemMaintenanceSteps.MatchesLaunchName("NOTEPAD++", "Notepad++", "Notepad++"),
            "reopening requires an exact launcher name");
        var chrome = item with { Id = "Google.Chrome" };
        var auto = new MaintenanceSettings { ZorlaKapat = true, AcikUygulamalariKapat = false };
        Expect(!SystemMaintenanceSteps.ProcessPolicy(auto, chrome).Force, "disabled closing never forces an exit");
        foreach (var language in new[] { "tr-TR", "en-US", "ru-RU" })
        {
            var options = new MaintenanceSettings { Language = language, ZorlaKapat = true };
            var disabled = MainWindow.UpdateConfirmation(options);
            options.AcikUygulamalariKapat = true;
            var force = MainWindow.UpdateConfirmation(options);
            options.ZorlaKapat = false;
            var normal = MainWindow.UpdateConfirmation(options);
            Expect(new[] { disabled, force, normal }.Distinct().Count() == 3
                && (language == "tr-TR" || !string.Concat(disabled, force, normal).Contains("güncelleme", StringComparison.OrdinalIgnoreCase)),
                "localized confirmation reflects close permission " + language);
        }
        auto.AcikUygulamalariKapat = true;
        Expect(SystemMaintenanceSteps.ProcessPolicy(auto, chrome) == (true, true, true), "known application can be restored");
        auto.KapatilmayacakUygulamalar.Add("google.chrome");
        Expect(SystemMaintenanceSteps.ProcessPolicy(auto, chrome) == (false, false, false)
            && SystemMaintenanceSteps.ProcessPolicy(auto, item with { Id = "Vendor.Chrome" }) == (false, false, false),
            "protected and unknown applications are never closed");
        Expect(!SystemMaintenanceSteps.GetPackageProcessNames("Roblox.Roblox").Contains("RobloxStudioBeta"),
            "player update does not close the separate editor");
        var needsUser = new MaintenanceResult();
        needsUser.AppUpdateResults.Add(Attempt("ApplicationOpenRequired"));
        Expect(needsUser.Outcome == "Warnings" && needsUser.AppUpdateResults.Single().IsUpdated,
            "verified update with a failed reopen still needs attention");
        check(failures.Count == 0, "outcome regressions: " + string.Join(" / ", failures));
    }
}
