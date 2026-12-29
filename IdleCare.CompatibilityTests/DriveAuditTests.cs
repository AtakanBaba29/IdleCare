using System.Text.Json;
using IdleCare.Desktop;

internal static class DriveAuditTests
{
    internal static void Run(Action<bool, string> check)
    {
        var disks = DiagnosticsService.ParseDiskHealth("""
            [
              {"Temperature":" ", "Wear":false, "ReadErrors":{}, "WriteErrors":[]},
              {"Temperature":true, "Wear":-1, "ReadErrors":-1, "WriteErrors":0},
              {"Temperature":37, "Wear":"0", "ReadErrors":"1", "WriteErrors":18446744073709551615},
              {"Temperature":"", "Wear":"unavailable", "ReadErrors":"", "WriteErrors":null, "Denied":true}
            ]
            """);
        const string missing = "Sürücü bildirmiyor";
        const string denied = "Yönetici izni gerekli";
        check(disks[0] is { Temperature: missing, Wear: missing, Errors: missing },
            "non-numeric disk measurements cannot become a bare unit or a JSON fragment");
        check(disks[1] is { Temperature: missing, Wear: missing } &&
            disks[1].Errors == DiagnosticsService.JoinMetrics(missing, "0"),
            "negative disk counters are unavailable without discarding a reported zero");
        check(disks[2] is { Temperature: "37 °C", Wear: "0 %" } &&
            disks[2].Errors == DiagnosticsService.JoinMetrics("1", "18446744073709551615"),
            "valid zero wear and 64-bit error counts retain their exact values");
        check(disks[3] is { Temperature: denied, Wear: denied, Errors: denied },
            "a denied measurement keeps its reason even with malformed fields");

        static bool Catalog(string versions) => DiagnosticsService.HasCatalogVersions(
            JsonSerializer.Deserialize<JsonElement>("{\"Data\":{\"ServerSupportedVersions\":" + versions + "}}"));
        check(!Catalog("null") && !Catalog("[]"), "an empty REST version list cannot confirm catalog connectivity");
        check(!Catalog("false") && !Catalog("[null,\"   \",{},\"unavailable\"]"),
            "malformed REST version values are not a valid catalog response");
        check(Catalog("[\"1.0.0\",\"1.1.0\"]"), "an advertised REST version confirms the catalog response");
    }
}
