using System.IO;
using IdleCare.Desktop;

internal static class PackageRegressionTests
{
    internal static void Run(Action<bool, string> check)
    {
        foreach (var heading in new[] { "Name Id Version Available Source", "Ad Kimlik Sürüm Kullanılabilir Kaynak", "Имя ИД Версия Доступно Источник" })
        {
            static string Line(string name, string id, string current, string available, string source) =>
                $"{name,-34} {id,-32} {current,-18} {available,-16} {source}";
            var fields = heading.Split(' ');
            const string runtime = "Microsoft.VCRedist.2015+.x64";
            var table = string.Join('\n', Line(fields[0], fields[1], fields[2], fields[3], fields[4]), new string('-', 110),
                Line("Visual C++ Redistributable", runtime, "14.52.0", "", "winget"),
                Line("Editor", "Vendor.Editor", "1.0", "2.0", "winget"));
            var installed = WingetTableParser.Parse(table, new MaintenanceSettings());
            check(installed.Count == 2 && installed.Any(row => row.Id == runtime && row.Version == "14.52.0"
                && row.Available == "" && row.Name == "Visual C++ Redistributable"),
                "WinGet verification retains the real ID and version when the target column is blank " + fields[0]);
            var offers = WingetTableParser.ParseUpgrades(table, out var found, out var rejected);
            var repeat = Line("Editor", "vendor.editor", "1.0", "2.0", "WinGet");
            var alternate = Line("Editor", "Vendor.Editor", "1.0", "3.0", "other");
            var duplicate = WingetTableParser.ParseUpgrades(string.Join('\n', table, repeat, alternate), out _, out var errors);
            check(duplicate.Count == 2 && errors == 0, "duplicate target retains distinct sources " + fields[0]);
            foreach (var mismatch in new[] { ("1.0", "3.0"), ("0.9", "2.0"), ("2.0", "2.0") })
            {
                var conflict = Line("Editor", "vendor.editor", mismatch.Item1, mismatch.Item2, "WinGet");
                var filtered = WingetTableParser.ParseUpgrades(string.Join('\n', table, conflict, repeat, alternate), out _, out errors);
                check(filtered is [{ Source: "other" }] && errors > 0, "conflicting WinGet versions cannot select the first row " + fields[0]);
            }
            var manual = WingetTableParser.ParseUpgrades(table + "\n\nPackages require explicit targeting:\n" + table, out _, out _);
            check(manual is [{ RequiresExplicitUpgrade: true }], "duplicate target keeps explicit-only restriction " + fields[0]);
            var pinned = WingetTableParser.ParseUpgrades(table + "\n\nPackages with a pin that needs to be removed:\n" + table, out _, out _);
            check(pinned.Count == 0, "duplicate target respects blocked section " + fields[0]);
            var header = string.Join('\n', table.Split('\n').Take(2));
            foreach (var target in new[] { "", "Unknown" })
            {
                var blocked = table + "\n" + alternate + "\n\nPackages with a pin that needs to be removed:\n"
                    + header + "\n" + Line("Editor", "Vendor.Editor", "1.0", target, "winget");
                check(WingetTableParser.ParseUpgrades(blocked, out _, out _) is [{ Source: "other" }],
                    "incomplete pin blocks only its source " + fields[0] + " " + target);
                var explicitOnly = blocked.Replace("with a pin that needs to be removed", "require explicit targeting");
                var restricted = WingetTableParser.ParseUpgrades(explicitOnly, out _, out _);
                check(restricted.Count == 2 && restricted.Single(x => x.Source == "winget").RequiresExplicitUpgrade
                    && !restricted.Single(x => x.Source == "other").RequiresExplicitUpgrade,
                    "a missing target cannot turn an explicit-only offer into an automatic update " + fields[0]);
            }
            var old = Line("Editor", "Vendor.Editor", "1.0", "", "winget");
            var current = Line("Editor", "vendor.editor", "2.0.0", "", "WinGet");
            var otherSource = Line("Editor", "Vendor.Editor", "2.0", "", "other");
            bool Confirm(params string[] rows) => SystemMaintenanceSteps.ConfirmsInstalledVersion(
                header + "\n" + string.Join('\n', rows), new MaintenanceSettings(), offers.Single());
            check(!Confirm(current, old) && !Confirm(old, current),
                "conflicting registrations cannot verify an update in either order " + fields[0]);
            var truncated = Line("Editor", "Vendor.Editor", "1.0…", "", "winget");
            check(!Confirm(current, truncated) && !Confirm(truncated, current) &&
                Confirm(current, Line("Other", "Vendor.Other", "1.0…", "", "winget")),
                "verification rejects a truncated registration only for the same package " + fields[0]);
            check(Confirm("Editor Company.Name Vendor.Editor 2.0 winget"),
                "a dotted display name cannot replace the real ID when Available is blank " + fields[0]);
            check(!Confirm(otherSource) && !Confirm(old, otherSource) && Confirm(current, current, alternate),
                "verification matches the requested source and accepts equivalent versions " + fields[0]);
            check(SystemMaintenanceSteps.ConfirmsInstalledVersion(
                string.Join(' ', fields.Take(3)) + "\n-------------------\nEditor Vendor.Editor 2.0",
                new MaintenanceSettings(), offers.Single() with { Source = "other" }),
                "source-filtered verification works with no source column " + fields[0]);
            var pinWithoutTargetColumn = table + "\n\nPackages with a pin that needs to be removed:\n"
                + string.Join(' ', fields.Take(3)) + " " + fields[4] + "\n-------------------\nEditor Vendor.Editor 1.0 winget";
            check(WingetTableParser.ParseUpgrades(pinWithoutTargetColumn, out _, out _).Count == 0,
                "incomplete pin without a target column still applies " + fields[0]);
            check(WingetTableParser.ParseUpgrades(pinWithoutTargetColumn.Replace("with a pin that needs to be removed",
                "require explicit targeting"), out _, out _) is [{ RequiresExplicitUpgrade: true }],
                "explicit-only section without an available column is respected " + fields[0]);
            check(found && rejected == 0 && offers is [{ Id: "Vendor.Editor", Available: "2.0" }],
                "an empty target cannot turn a display name into an upgrade " + fields[0]);
            var mixed = string.Join('\n', table,
                Line("Current", "Vendor.Current", "4.2.1", "4.2.1", "winget"),
                Line("Short", "Vendor.Short", "1.0", "2.0...", "winget"),
                Line("No target", "Vendor.Missing", "1.0", "Unknown", "winget"),
                Line("Approximate", "Vendor.Older", "< 4.0", "4.0", "winget"),
                Line("Unknown installed", "Vendor.Unknown", "Unknown", "3.0", "winget"));
            var checkedOffers = WingetTableParser.ParseUpgrades(mixed, out _, out rejected);
            check(checkedOffers.Select(x => x.Id).SequenceEqual(["Vendor.Editor", "Vendor.Older", "Vendor.Unknown"])
                && rejected == 2, "WinGet skips matching versions and rejects unusable targets " + fields[0]);
        }

        const string response = """
            {"schemaVersion":1,"command":"updates","type":"error","data":{"message":null}}
            {"schemaVersion":1,"command":"updates","type":"completed","data":{"status":"succeeded","partial":false,"count":0}}
            """;
        static string StoreError(string output, string stderr)
        {
            try { StoreAppUpdates.Parse(new(0, output, stderr), "updates", false); return ""; }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException) { return error.Message; }
        }
        var message = StoreError(response, "");
        check(message.Length > 0, "a Store error without a message cannot be counted as a successful empty scan");
        check(!message.Contains("(0)"), "a failed Store response does not advertise the success exit code as an error");
        check(StoreError(response, "Store test detail").Contains("Store test detail"),
            "an empty Store error message retains diagnostic output");
        check(StoreError(response.Replace("\"message\":null", ""), "Store test detail").Contains("Store test detail"),
            "a missing Store error message retains diagnostic output");
        var detailed = response.Split('\n')[0].Replace("null", "\"First diagnostic\"");
        check(StoreError(detailed + "\n" + response.Replace("null", "\"  \""), "").Contains("First diagnostic"),
            "empty follow-up Store errors do not hide a specific reason");
        var end = response.Split('\n')[1];
        check(StoreError(end.Replace("false", "true") + "\n" + end, "").Length > 0,
            "a second Store completion cannot turn a partial catalog into a successful scan");
        var offer = new StoreAppUpdates.Package("App_123456789abcd", "App", "1.0", "StoreUpdateAvailable", null);
        var other = offer with { Id = "Other_123456789abcd" };
        var identified = offer with { ProductId = "ABCDE1234567" };
        const string paddedStore = """
            {"schemaVersion":1,"command":"updates","type":"item","data":{"packageId":"App_123456789abcd","version":"1.0","status":"StoreUpdateAvailable","storeId":" ABCDE1234567 "}}
            {"schemaVersion":1,"command":"updates","type":"completed","data":{"status":"succeeded","partial":false,"count":1}}
            """;
        var parsed = StoreAppUpdates.Parse(new(0, paddedStore, ""), "updates", false);
        var storeOffer = StoreAppUpdates.Collect(parsed, true, null, _ => throw new Exception(), default, out _).Single();
        check(!SystemMaintenanceSteps.EligibleForPreview(new() { UygulamaHaricListesi = ["abcde1234567"] }, storeOffer)
            && storeOffer.Matches(["abcde1234567"]), "Store product exclusion survives surrounding whitespace");
        check(StoreAppUpdates.MatchesOffer(storeOffer, identified) && StoreAppUpdates.MatchesOffer(storeOffer, offer)
            && !StoreAppUpdates.MatchesOffer(storeOffer, identified with { ProductId = "OTHER1234567" })
            && !StoreAppUpdates.MatchesOffer(storeOffer, identified with { Version = "1.1" }),
            "Store verifies the previewed identity and version again before installing");
        var refreshed = StoreAppUpdates.Collect([offer, other], true, null,
            id => id == offer.Id ? identified with { Version = "2.0" } : other with { ProductId = "OTHER1234567" },
            default, out var conflicted);
        check(refreshed is [{ Id: "Other_123456789abcd" }] && conflicted.SetEquals([offer.Id]),
            "Store identity lookup cannot silently replace the listed version during a scan");
        var enriched = StoreAppUpdates.Collect([offer, identified], true, null, _ => throw new Exception(), default, out var issues);
        check(issues.Count == 0 && enriched is [{ StoreProductId: "ABCDE1234567" }],
            "an unambiguous duplicate Store row can fill a missing product ID");
        var ambiguous = StoreAppUpdates.Collect([identified, identified with { ProductId = "OTHER1234567" }],
            false, null, _ => throw new Exception(), default, out issues);
        check(ambiguous.Count == 0 && issues.SetEquals([offer.Id]), "conflicting Store identities must not bypass a product exclusion");
        foreach (var conflict in new[] { offer with { Status = "AlreadyUpToDate" }, offer with { Version = "2.0" } })
        {
            foreach (var rows in new[] { new[] { offer, conflict, other, other }, new[] { conflict, offer, other, other } })
            {
                var valid = StoreAppUpdates.Collect(rows, false, null, _ => throw new Exception(), default, out var blocked);
                check(valid is [{ Id: "Other_123456789abcd" }] && blocked.SetEquals([offer.Id]),
                    "conflicting Store rows cannot enable an update or mask a warning, regardless of order");
            }
        }
    }
}
