using IdleCare.Desktop;
using System.IO;
using System.Text.Json;

internal static class SmartCleanupTests
{
    internal static void Run(Action<bool, string> check)
    {
        var result = new MaintenanceResult { ReclaimedBytes = 100, DeletedFiles = 1 };
        check(result.Summary.Contains("Silinen boyut") && !result.Summary.Contains("alan açıldı"),
            "logical file size is not measured free space");
        var before = new Dictionary<string, long> { ["c"] = 100, ["d"] = 200 };
        var after = new Dictionary<string, long> { ["c"] = 200, ["d"] = 50 };
        check(DiskSpaceSnapshot.Delta(before, after) == -50 && DiskSpaceSnapshot.Delta(after, before) == 50,
            "net disk difference includes writes and other drives");
        check(DiskSpaceSnapshot.Delta(null, after) is null && DiskSpaceSnapshot.Delta(before, new() { ["c"] = 200 }) is null &&
            DiskSpaceSnapshot.Delta(before, new() { ["c"] = 200, ["e"] = 50 }) is null, "missing or replaced drives do not fake a gain");
        check(DiskSpaceSnapshot.Delta(before, before) == 0 && DiskSpaceSnapshot.Format(0) != "—", "zero is a measured value");
        check(DiskSpaceSnapshot.Capture() is { Count: > 0 }, "Windows local fixed disk reading available");
        result.NetBytes = -50;
        foreach (var language in new[] { "tr-TR", "en-US", "ru-RU" })
            check(result.SummaryForLanguage(language).Contains("−50") && result.SummaryForLanguage(language).Contains("100"),
                "signed net and deleted size shown in " + language);
        var now = DateTimeOffset.Now;
        var old = JsonSerializer.Deserialize<MaintenanceHistoryEntry>("""{"Summary":"old","Details":[],"Status":"Tamamlandı"}""")! with { At = now };
        var recent = old with { NetBytes = -50, ReclaimedBytes = 100 };
        var report = MaintenanceReport.Create([old, recent, old with { NetBytes = 12 }, old with { At = now.AddDays(-31), NetBytes = 12 }], now);
        check(old.NetDisplay == "—" && report is { NetBytes: -38, NetSessions: 2, Bytes: 100 },
            "old and expired history does not inflate measured sessions");
        check(MaintenanceReport.Create([old], now).NetBytes is null && DiskSpaceSnapshot.Format(long.MinValue).StartsWith("−"),
            "unmeasured history stays unknown and invalid extreme values cannot crash display");
    }
}
