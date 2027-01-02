using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using IdleCare.Desktop;

internal static class CycleTests
{
    internal static void Run(Action<bool, string> check)
    {
        var now = DateTimeOffset.Now;
        var settings = new MaintenanceSettings { BostaDakika = 16, BakimAraligiSaat = 24, DusukPildeBakimiErtele = false };
        var signature = AutomaticCycle.Signature(settings);
        string[] done = ["GeriYukleme", "Temp", "Indirilenler", "Onbellek", "Disk", "Olaylar",
            "Kullanilmayanlar", "DefenderGuncelle", "DefenderTarama"];
        var checkpoint = new CycleCheckpoint(now.AddHours(-23), signature, done, null);
        bool Valid(CycleCheckpoint item) => AutomaticCycle.CanResume(item, signature, now);
        check(Valid(checkpoint), "resume within 24 hours");
        var heavyCheckpoint = checkpoint with { Completed = ["AgirIsler"] };
        check(Valid(heavyCheckpoint) && Valid(heavyCheckpoint with { HeavyCompletedAt = now }),
            "old weekly checkpoints and a valid completion time both resume");
        check(!Valid(heavyCheckpoint with { HeavyCompletedAt = now.AddMinutes(1) }) &&
            !Valid(heavyCheckpoint with { HeavyCompletedAt = checkpoint.Created.AddSeconds(-1) }) &&
            !Valid(checkpoint with { HeavyCompletedAt = now }), "unrelated or impossible cleanup timestamps are rejected");
        check(!Valid(checkpoint with { Created = now.AddHours(-24) }) && !Valid(checkpoint with { Created = now.AddSeconds(1) }),
            "expired and future plans rejected");
        check(!Valid(checkpoint with { Completed = ["Disk", "Disk"] }) && !Valid(checkpoint with { Completed = ["fake"] })
            && !Valid(checkpoint with { Completed = null! }), "invalid step lists rejected");
        settings.TempEskiGun++;
        check(!AutomaticCycle.CanResume(checkpoint, AutomaticCycle.Signature(settings), now), "settings invalidate an old plan");
        settings.TempEskiGun--;
        var folder = Directory.CreateTempSubdirectory("IdleCareCycleTest-");
        var path = folder.FullName;
        var signal = Path.Combine(path, "cancel.request");
        var defer = new AutomaticMaintenancePause(path);
        var cost = new Dictionary<string, double> { ["Uygulamalar"] = 4, ["WinUpdate"] = 40, ["Suruculer"] = 8 };
        var steps = MonitorStatusReader.Steps.Where(s => s.Name is not ("Ram" or "DosyaYedegi")).ToArray();
        var all = steps.Select(s => s.Name).Where(s => s != "GeriYukleme").ToArray();
        try
        {
            CheckBackupResume(path, check);
            var fourHours = now.AddHours(4);
            check(defer.TryChange(null, fourHours, now) && defer.ActiveUntil(now) == fourHours,
                "tray can defer automatic maintenance four hours");
            check(!defer.TryChange(null, now.AddHours(1), now) && !defer.TryChange(now.AddHours(1), null, now)
                && defer.ActiveUntil(now) == fourHours, "stale editor or menu cannot shorten or discard a newer deferral");
            check(defer.TryChange(fourHours, null, now) && defer.ActiveUntil(now) == null,
                "the displayed deferral can be resumed");
            defer.DeferUntil(fourHours);
            AutomaticCycle.CancelPlan(path, new MaintenanceSettings { BakimAraligiSaat = 1 }, now);
            check(defer.ActiveUntil(now) == fourHours, "cancelling a plan preserves a longer deferral");
            AutomaticCycle.CancelPlan(path, settings, now);
            check(defer.ActiveUntil(now) == now.AddHours(24), "cancellation still extends a shorter wait to the normal interval");
            defer.Resume();
            var weekly = new MaintenanceSettings { HaftalikAgirIsler = true, EskiBilesenleriTemizle = true,
                LastHeavyMaintenanceAt = now.AddDays(-8) };
            var pass = new AutomaticCycle(path, cost) { UserReturned = true };
            pass.Begin(weekly);
            var completedAt = DateTimeOffset.UtcNow;
            var afterCleanup = new MaintenanceResult { LastHeavyMaintenanceAt = completedAt };
            afterCleanup.CompletedSteps.AddRange(["GeriYukleme", "AgirIsler"]);
            pass.Pause(afterCleanup);
            var follow = new AutomaticCycle(path, cost);
            follow.Begin(weekly);
            var resumedWeekly = new MaintenanceResult { LastHeavyMaintenanceAt = weekly.LastHeavyMaintenanceAt };
            var left = follow.Prepare(weekly, resumedWeekly, ["AgirIsler"], CancellationToken.None);
            check(left.Length == 0 && resumedWeekly.LastHeavyMaintenanceAt == completedAt &&
                !MaintenancePlan.HeavyDue(weekly, false, completedAt.AddDays(1), resumedWeekly.LastHeavyMaintenanceAt),
                "pause after successful weekly cleanup preserves its completion time and interval");
            follow.UserReturned = true;
            follow.Pause(resumedWeekly);
            check(AutomaticCycle.Pending(path, weekly)?.HeavyCompletedAt == completedAt,
                "a second pause keeps the original weekly completion date");
            AutomaticCycle.Clear(path);
            var unsuccessful = new AutomaticCycle(path, cost) { UserReturned = true };
            unsuccessful.Begin(weekly);
            var failedScan = new MaintenanceResult { LastHeavyMaintenanceAt = weekly.LastHeavyMaintenanceAt };
            failedScan.CompletedSteps.Add("AgirIsler");
            unsuccessful.Pause(failedScan);
            check(AutomaticCycle.Pending(path, weekly) is { HeavyCompletedAt: null },
                "a processed but unsuccessful cleanup does not advance the weekly interval");
            AutomaticCycle.Clear(path);
            var restoreWarning = checkpoint with { WarningSteps = ["GeriYukleme"] };
            File.WriteAllText(Path.Combine(path, "maintenance-resume.json"), JsonSerializer.Serialize(restoreWarning));
            var confirmed = new AutomaticCycle(path, cost) { UserReturned = true };
            confirmed.Begin(settings);
            var newProtection = new MaintenanceResult();
            newProtection.CompleteStep("GeriYukleme", 0);
            confirmed.Prepare(settings, newProtection, all, CancellationToken.None);
            confirmed.Pause(newProtection);
            check(AutomaticCycle.Pending(path, settings) is { WarningSteps.Length: 0 },
                "a rechecked step that succeeded does not regain an old warning at the next pause");
            AutomaticCycle.Clear(path);
            var first = new AutomaticCycle(path, cost);
            first.Begin(settings);
            var interrupted = new MaintenanceResult();
            interrupted.CompletedSteps.AddRange(done[..^1]);
            interrupted.SummaryLines.Add("Defender|W|Tarama başlatılamadı.");
            interrupted.CompleteStep(done[^1], 0);
            interrupted.RestartPending = true;
            check(!interrupted.MeasuredSteps.Contains("DefenderTarama"), "failed scan is processed but cannot train ETA");
            first.Pause(interrupted);
            check(AutomaticCycle.Pending(path, settings) is null, "ordinary cancellation does not save a checkpoint");
            first.UserReturned = true;
            first.Pause(interrupted);
            var saved = AutomaticCycle.Pending(path, settings)!;
            check(saved.Completed.SequenceEqual(done), "nine completed stages persisted");
            check(saved.RestartReported, "resume checkpoint requests a fresh reboot status check");
            var blocked = new AutomaticCycle(path, cost);
            blocked.Begin(settings);
            var safetyStop = new MaintenanceResult { Cycle = blocked };
            safetyStop.StopForRestore("Restore point unavailable");
            blocked.PreserveAfterSafetyStop(safetyStop);
            var retryPlan = AutomaticCycle.Pending(path, settings);
            check(!blocked.Paused && retryPlan?.Created == saved.Created && retryPlan.Completed.SequenceEqual(done)
                && retryPlan.RestartReported && retryPlan.WarningSteps!.Contains("DefenderTarama"),
                "safety stop preserves pending work and original expiry without reporting a keyboard pause");
            var second = new AutomaticCycle(path, cost);
            second.Begin(settings);
            check(AutomaticCycle.Pending(path, settings) is null, "checkpoint consumed once");
            var resumed = new MaintenanceResult();
            resumed.CompletedSteps.Add("GeriYukleme");
            var rest = second.Prepare(settings, resumed, all, CancellationToken.None);
            check(rest.SequenceEqual(["Uygulamalar", "WinUpdate", "Suruculer", "AgirIsler"]), "only four pending stages run in learned order");
            check(resumed.WarningSteps.Contains("DefenderTarama") && resumed.Outcome is "Warnings" or "RestartRequired" && !resumed.RebootRequired,
                "retained step warning survives resume without authorizing restart");
            var displayed = MonitorStatusReader.ApplyOrder(steps, resumed.StageOrder);
            var active = new MonitorStatusReader.Status("Bakim", "", rest[0], "", 16, 16, now.LocalDateTime, now.LocalDateTime, Environment.ProcessId, false, null, null);
            active = active with { Apps = new(1, 0, 0, now, 4, 0) { HasHistory = true, QueueKnown = true, StartedTick = 1000 } };
            var eta = MonitorStatusReader.EstimateRemaining(active, displayed, resumed.CompletedSteps, cost, now.LocalDateTime, 1000);
            var remainingOnly = MonitorStatusReader.EstimateRemaining(active, displayed[9..], [], cost, now.LocalDateTime, 1000);
            check(eta is { Processed: 9, Seconds: 202, WaitingForCurrent: false } && eta.Seconds == remainingOnly.Seconds,
                "ETA contains only the four pending stages");
            second.UserReturned = true;
            second.Pause(resumed);
            check(AutomaticCycle.Pending(path, settings)?.Created == saved.Created, "a second pause never extends expiry");
            AutomaticCycle.CancelPlan(path, settings, now);
            check(AutomaticCycle.Pending(path, settings) is null && defer.ActiveUntil(now) == now.AddHours(24), "cancel paused run and preserve normal interval");
            defer.Resume();
            File.WriteAllText(signal, "cancel");
            File.WriteAllText(Path.Combine(path, "maintenance-resume.json"), JsonSerializer.Serialize(saved));
            var cancel = new AutomaticCycle(path, cost) { UserReturned = true };
            cancel.Begin(settings);
            cancel.PreserveAfterSafetyStop(safetyStop);
            check(AutomaticCycle.Pending(path, settings) is null, "an explicit cancel never restores the consumed plan after a safety stop");
            cancel.Pause(interrupted);
            check(!cancel.Paused && AutomaticCycle.Pending(path, settings) is null, "explicit cancellation takes priority over keyboard activity");
            File.WriteAllText(Path.Combine(path, "maintenance-resume.json"), "{");
            cancel.Begin(settings);
            check(cancel.InitialOrder().SequenceEqual(["GeriYukleme"]), "unreadable plan triggers normal safety checks");
        }
        finally
        {
            AutomaticCycle.Clear(path);
            File.Delete(signal);
            defer.Resume();
            folder.Delete();
        }
        check(AutomaticCycle.Order(["AgirIsler", "DefenderTarama", "DefenderGuncelle", "WinUpdate", "Disk"],
            new Dictionary<string,double> { ["DefenderTarama"] = 4, ["DefenderGuncelle"] = 6 })
            .SequenceEqual(["Disk", "DefenderGuncelle", "DefenderTarama", "WinUpdate", "AgirIsler"]), "dependencies before shortest task preference");
        check(BackgroundMonitor.WaitBeforeSampling(settings, now, TimeSpan.FromMinutes(15), null, null)?.Delay == TimeSpan.FromMinutes(1)
            && BackgroundMonitor.WaitBeforeSampling(settings, now, TimeSpan.FromMinutes(16), null, null) is null, "idle threshold preserved");

        var failure = new AppUpdateOutcome(now.AddHours(-2), "Example.App", "Example", "1", "2", "Failed", "", "winget");
        var prior = failure with { At = now.AddDays(-1), Status = "Unverified" };
        var backoff = new UpdateBackoff([failure, failure with { Status = "Skipped" }, prior], now);
        check(backoff.Until("example.app", "WinGet", "1", "2") == failure.At.AddHours(48), "same version held for 48 hours");
        check(backoff.Until("Example.App", "msstore", "1", "2") is null && backoff.Until("Example.App", "winget", "1", "3") is null
            && backoff.Until("Example.App", "winget", "1.5", "2") is null, "new version or different source remains eligible");
        bool Held(params AppUpdateOutcome[] items) => new UpdateBackoff(items, now).Until("Example.App", "winget", "1", "2") is not null;
        var absent = failure with { Status = "NotAvailable", CurrentVersion = "", AvailableVersion = "" };
        check(Held(absent, failure, prior) && Held(failure, absent, prior),
            "an empty rescan does not clear the automatic retry delay for two failures");
        check(!Held(failure) && !Held(failure, failure with { Status = "Updated" }, prior), "one failure or success resets the streak");
        check(!Held(failure with { At = now.AddHours(2), Status = "Updated" }, failure, prior)
            && !Held(failure, failure with { At = now.AddDays(-8), Status = "Updated" }, prior),
            "clock changes cannot revive a superseded pair of failures");
        check(!Held(failure with { At = now.AddHours(-48) }, prior with { At = now.AddDays(-3) })
            && !Held(failure, prior with { At = now.AddDays(-7) }) && !Held(failure with { At = now.AddHours(2) }, prior), "stale or future attempts never hold updates");

        var entry = new MaintenanceHistoryEntry(now, "Tamamlandı", 2, 150, 0, "", [], ActiveSeconds: 20);
        var report = MaintenanceReport.Create([entry, entry with { Status = "Duraklatıldı", ActiveSeconds = 3 },
            entry with { ActiveSeconds = null }, entry with { At = now.AddDays(-30) }, entry with { Legacy = true }, entry with { At = now.AddHours(1) }], now);
        check(report is { Completed: 2, Bytes: 450, Measured: 2, Sessions: 3 } && report.Active.TotalSeconds == 23,
            "30-day report uses actual work across sessions and omits missing times");
        check(MaintenanceReport.Create([], now).Measured == 0, "empty report has no invented time");
        CheckUpdates(check);
    }

    private static void CheckBackupResume(string path, Action<bool, string> check)
    {
        // The checkpoint is synthetic. Never start a real backup or cleanup.
        var settings = new MaintenanceSettings
        {
            Backup = new() { Enabled = true, Keep = 1 },
            IndirilenlerGun = 7,
            GeriDonusumGun = 7
        };
        var costs = new Dictionary<string, double> { ["DosyaYedegi"] = 500 };
        string[] plan = ["DosyaYedegi", "Temp", "Indirilenler", "Disk"];
        (string[] Pending, MaintenanceResult Result, AutomaticCycle Cycle) Resume(string[] done, bool changed = false)
        {
            var pass = new AutomaticCycle(path, costs) { UserReturned = true };
            pass.Begin(settings);
            pass.DownloadsChanged = changed;
            var before = new MaintenanceResult();
            before.CompletedSteps.AddRange(done);
            pass.Pause(before);
            var resumed = new AutomaticCycle(path, costs);
            resumed.Begin(settings);
            var initial = resumed.InitialOrder();
            var after = new MaintenanceResult();
            after.CompletedSteps.Add("GeriYukleme");
            var pending = resumed.Prepare(settings, after, plan, default);
            check(resumed.Resuming && initial.Contains("DosyaYedegi") == after.CompletedSteps.Contains("DosyaYedegi"),
                "validation and resumed progress agree on completed backup");
            return (pending, after, resumed);
        }

        var beforeBackup = Resume(["GeriYukleme"]);
        check(beforeBackup.Pending[0] == "DosyaYedegi", "pause before backup still schedules it first");
        var beforeCleanup = Resume(["GeriYukleme", "DosyaYedegi"]);
        check(beforeCleanup.Pending[0] == "DosyaYedegi" && !beforeCleanup.Result.CompletedSteps.Contains("DosyaYedegi"),
            "a pre-cleanup pause requires a fresh backup before any deletion");
        var downloads = Resume(["GeriYukleme", "DosyaYedegi", "Temp"]);
        check(downloads.Pending[0] == "DosyaYedegi" && downloads.Pending.Contains("Indirilenler"),
            "pending downloads cannot use an earlier backup to authorize deletion");
        var afterCleanup = Resume(["GeriYukleme", "DosyaYedegi", "Indirilenler", "Temp"]);
        check(afterCleanup.Pending.SequenceEqual(["Disk"]) && afterCleanup.Result.CompletedSteps.Contains("DosyaYedegi"),
            "resuming diagnostics preserves the sole pre-cleanup file backup");
        var remainingTemp = Resume(["GeriYukleme", "DosyaYedegi", "Indirilenler"], changed: true);
        check(remainingTemp.Pending.Contains("Temp") && !remainingTemp.Pending.Contains("DosyaYedegi")
            && !new BackupGuard(settings.Backup, path).AllowsCleanup(false),
            "remaining cache work cannot replace the pre-deletion backup or authorize recycle cleanup");
        var partial = Resume(["GeriYukleme", "DosyaYedegi", "Temp"], changed: true);
        check(partial.Cycle.DownloadsChanged && !partial.Pending.Contains("DosyaYedegi")
            && partial.Pending.Contains("Indirilenler") && !new BackupGuard(settings.Backup, path).AllowsCleanup(true),
            "an interrupted download cleanup retains the original backup and reaches the guarded skip");
        partial.Cycle.UserReturned = true;
        partial.Cycle.Pause(partial.Result);
        check(AutomaticCycle.Pending(path, settings)?.DownloadsChanged == true, "a second pause keeps the download change marker");
        AutomaticCycle.Clear(path);
        settings.IndirilenlerGun = 0;
        plan = ["DosyaYedegi", "Temp", "Disk"];
        check(Resume(["GeriYukleme", "DosyaYedegi"]).Pending[0] == "DosyaYedegi",
            "recycle-only cleanup still requires a fresh backup when resuming");
        settings.GeriDonusumGun = 0;
        check(!Resume(["GeriYukleme", "DosyaYedegi"]).Pending.Contains("DosyaYedegi"),
            "ordinary cache and diagnostics work does not rotate a completed backup");
        settings.Backup.Enabled = false;
        plan = ["Temp", "Disk"];
        check(Resume(["GeriYukleme"]).Pending.Length == 2 && new BackupGuard(settings.Backup, path).AllowsCleanup(false),
            "Standard resume does not add a backup or block normal cleanup");
    }

    private static void CheckUpdates(Action<bool, string> check)
    {
        var bytes = new byte[] { 1, 2, 3 };
        var digest = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes));
        var asset = new { name = "IdleCare-5.0.0-Setup.exe", size = bytes.Length, digest,
            browser_download_url = "https://github.com/AtakanBaba29/IdleCare/releases/download/v5.0.0/IdleCare-5.0.0-Setup.exe" };
        var data = new { tag_name = "v5.0.0", draft = false, prerelease = false, assets = new[] { asset } };
        IdleCareRelease? Parse(object item) => IdleCareUpdates.Parse(JsonSerializer.Serialize(item), new Version(4,6,0));
        bool Reject(Action action)
        {
            try { action(); return false; }
            catch (InvalidDataException) { return true; }
        }
        var release = Parse(data)!;
        var minor = JsonSerializer.Serialize(data).Replace("5.0.0", "4.10.0", StringComparison.Ordinal);
        check(IdleCareUpdates.Parse(minor, new Version(4, 9, 0))?.Version == new Version(4, 10, 0)
            && IdleCareUpdates.Parse(minor, new Version(4, 10, 0)) == null
            && IdleCareUpdates.Parse(minor, new Version(4, 10, 1)) == null,
            "4.10.0 is newer than 4.9.0 and cannot reinstall or downgrade");
        check(IdleCareUpdates.Installed >= new Version(4, 10, 0) && IdleCareUpdates.Parse(minor, IdleCareUpdates.Installed) == null,
            "a tray-style build must not offer the 4.10.0 installer as an update to itself");
        var patch = JsonSerializer.Serialize(data).Replace("5.0.0", "4.10.1", StringComparison.Ordinal);
        check(IdleCareUpdates.Parse(patch, new Version(4, 10, 0))?.Version == new Version(4, 10, 1)
            && IdleCareUpdates.Installed >= new Version(4, 10, 1)
            && IdleCareUpdates.Parse(patch, IdleCareUpdates.Installed) == null,
            "4.10.0 sees the 4.10.1 update and 4.10.1 or newer will not reinstall it");
        check(release.Version == new Version(5,0,0) && release.Size == 3, "official release selected");
        check(Parse(data with { tag_name = "v4.6.0" }) is null && Parse(data with { tag_name = "v4.5.11" }) is null
            && Parse(data with { draft = true }) is null && Parse(data with { prerelease = true }) is null, "no downgrade, duplicate install, draft or preview");
        check(Reject(() => Parse(data with { assets = [asset with { browser_download_url = "https://invalid.example/file.exe" }] }))
            && Reject(() => Parse(data with { assets = [asset with { name = "other.exe" }] })), "wrong download origin or filename refused");
        check(Reject(() => Parse(data with { assets = [asset with { digest = "" }] }))
            && Reject(() => Parse(data with { assets = [asset with { size = int.MaxValue }] })), "missing digest or oversized file refused");
        check(IdleCareUpdates.AllowedRedirect(new Uri("https://release-assets.githubusercontent.com/path"))
            && !IdleCareUpdates.AllowedRedirect(new Uri("https://github.com.example.org"))
            && !IdleCareUpdates.AllowedRedirect(new Uri("http://github.com")), "redirect policy");
        void Verify(byte[] content) => IdleCareUpdates.VerifyAsync(new MemoryStream(content), release, CancellationToken.None).GetAwaiter().GetResult();
        Verify(bytes);
        check(Reject(() => Verify([1,2,4])) && Reject(() => Verify([1,2])), "altered and truncated installer refused");
        void Copy(int size) => IdleCareUpdates.WriteAsync(new MemoryStream(bytes), new MemoryStream(), size, CancellationToken.None).GetAwaiter().GetResult();
        Copy(3);
        check(Reject(() => Copy(4)) && Reject(() => Copy(2)), "strict stream size check");
        CheckLimitedUpdates(check, JsonSerializer.Serialize(data), release);
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1800000000);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestServer(Func<Uri, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(reply(request.RequestUri!));
        }
    }

    private static void CheckLimitedUpdates(Action<bool, string> check, string json, IdleCareRelease release)
    {
        const string asset = "https://github.com/AtakanBaba29/IdleCare/releases/latest/download/IdleCare-update.json";
        var clock = new Clock();
        int api = 0, manifests = 0;
        HttpResponseMessage Json() => new(HttpStatusCode.OK) { Content = new StringContent(json) };
        Func<HttpResponseMessage> fallback = Json;
        Func<HttpResponseMessage> primary = () =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
            response.Headers.Add("X-RateLimit-Remaining", "0");
            response.Headers.Add("X-RateLimit-Reset", clock.Now.AddMinutes(5).ToUnixTimeSeconds().ToString());
            return response;
        };
        using var client = new HttpClient(new TestServer(uri =>
        {
            if (uri.AbsoluteUri == asset) { manifests++; return fallback(); }
            if (uri.AbsoluteUri != "https://api.github.com/repos/AtakanBaba29/IdleCare/releases/latest")
                throw new InvalidOperationException("unexpected update request");
            api++;
            return primary();
        }));
        var checker = new IdleCareUpdates.ReleaseChecker(client, clock);
        IdleCareRelease? Read(Version? installed = null) =>
            checker.CheckAsync(installed ?? new Version(4,8,1), CancellationToken.None).GetAwaiter().GetResult();
        check(Read() == release && api == 1 && manifests == 1, "403 quota uses official release manifest");
        primary = Json;
        clock.Now = clock.Now.AddMinutes(4);
        check(Read(release.Version) == null && api == 1 && manifests == 2, "no API retry or reinstall during quota window");
        clock.Now = clock.Now.AddMinutes(1);
        check(Read() == release && api == 2 && manifests == 2, "normal check resumes at server reset");
        primary = () => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            { Headers = { RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(90)) } };
        fallback = () => new HttpResponseMessage(HttpStatusCode.NotFound);
        bool blocked = false;
        try { Read(); }
        catch (UpdateLimitException ex) { blocked = ex.RetryAt == clock.Now.AddSeconds(90); }
        check(blocked, "429 and missing manifest report Retry-After instead of claiming current");
        fallback = () => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(json.Replace("sha256:", "invalid:")) };
        bool rejected = false;
        try { Read(); } catch (InvalidDataException) { rejected = true; }
        check(rejected && api == 3, "rate limit cannot bypass digest validation");
        fallback = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
        rejected = false;
        try { Read(); } catch (InvalidDataException) { rejected = true; }
        check(rejected, "invalid manifest structure is a verification failure");
        fallback = () => new HttpResponseMessage(HttpStatusCode.Found)
            { Headers = { Location = new Uri("https://example.org/fake.json") } };
        rejected = false;
        try { Read(); } catch (InvalidDataException) { rejected = true; }
        check(rejected, "manifest cannot redirect off GitHub");
        clock.Now = clock.Now.AddSeconds(90);
        primary = () => new HttpResponseMessage(HttpStatusCode.Forbidden);
        var prior = manifests;
        rejected = false;
        try { Read(); } catch (HttpRequestException ex) { rejected = ex.StatusCode == HttpStatusCode.Forbidden; }
        check(rejected && manifests == prior, "ordinary access denial is not a rate limit");
        primary = () => new HttpResponseMessage(HttpStatusCode.Forbidden) { ReasonPhrase = "rate limit exceeded" };
        fallback = Json;
        check(Read() == release, "403 rate limit reason without reset header uses manifest");
    }
}
