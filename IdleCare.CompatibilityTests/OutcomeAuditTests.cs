using IdleCare.Desktop;

internal static class OutcomeAuditTests
{
    internal static void Run(Action<bool, string> check)
    {
        var now = DateTimeOffset.UtcNow;
        var failed = new AppUpdateOutcome(now, "Vendor.App", "App", "1", "2", "Failed", "", "winget");
        foreach (var skipped in new[] { "Skipped", "NotAvailable" })
        {
            var other = failed with { Id = "Vendor.Other", Status = skipped };
            var batch = new MaintenanceResult();
            batch.AppUpdateResults.AddRange([failed, other]);
            SystemMaintenanceSteps.ReportAppSummary(batch, "tr-TR", null, false);
            check(batch.Outcome == "Failed" && MaintenanceHistoryStore.CreateEntry(batch).Status == "Başarısız",
                "a " + skipped + " package cannot make an entirely failed update batch look partially successful");
            check(new MaintenanceResult { AppUpdateResults = { failed } }.OutcomeWithPrevious([other]) == "Failed",
                "a failed retry keeps its failure when a different package was " + skipped);
            batch.AppUpdateResults.Add(failed with { Id = "Vendor.Third", Status = "Updated" });
            check(batch.Outcome == "Warnings", "a verified update keeps mixed results as warnings with " + skipped);
            batch.AppUpdateResults.RemoveAt(2);
            batch.CompletedSteps.Add("Temp");
            check(batch.Outcome == "Warnings", "completed cleanup is preserved alongside failed and " + skipped + " updates");
        }

        const string warning = "Temizlik geçmişi kaydedilemedi.";
        var missingHistory = new MaintenanceResult { HistoryWarning = warning };
        check(missingHistory.Outcome == "Warnings" && missingHistory.StatusPhase == "Warnings" &&
            missingHistory.Summary.Contains(warning), "an unsaved history record cannot produce a green completion status");
        var state = new MonitorStatusReader.State(now.LocalDateTime, DateTime.MinValue, [], [], new(),
            missingHistory.Outcome, missingHistory.Summary, UpdatedTick: 2000);
        var banner = MonitorStatusReader.Compose(new MaintenanceSettings { Language = "tr-TR" }, state,
            null, null, null, null, 4, now.LocalDateTime, 2001).Where(l => l.Group == MonitorGroup.Banner)
            .SelectMany(l => l.Segments).ToList();
        check(banner.Any(s => s.Text.Contains(warning)) &&
            !banner.Any(s => s.Text == MonitorStatusReader.FormatSpan(TimeSpan.Zero, "tr-TR")),
            "a history error appears in monitoring without a zero ETA");
        foreach (var language in new[] { "tr-TR", "en-US", "ru-RU" })
        {
            var notice = WindowsNotificationService.MaintenanceNotice(language, missingHistory);
            var idle = new MonitorStatusReader.Status("Idle", null, null, missingHistory.SummaryForLanguage(language),
                0, 0, null, now.LocalDateTime, 0, false, null, null);
            var screen = MonitorStatusReader.Compose(new MaintenanceSettings { Language = language }, state,
                null, idle, null, null, 4, now.LocalDateTime, 2001);
            check(screen.SelectMany(l => l.Segments).Count(s => s.Text == state.Cleanup || s.Text == idle.Info) == 1,
                "automatic maintenance summary appears once " + language);
            check(notice.Title == UiTranslations.Translate(MaintenanceResult.Title("Warnings"), language) &&
                notice.Message.Contains(UiTranslations.Translate(warning, language)),
                "Windows notification reports the same history warning in " + language);
        }
        missingHistory.RestartPending = true;
        check(missingHistory.Outcome == "RestartRequired", "a history warning preserves pending restart");
        missingHistory.AppUpdatesCancelled = true;
        check(missingHistory.Outcome == "Cancelled", "a history warning preserves cancellation");
    }
}
