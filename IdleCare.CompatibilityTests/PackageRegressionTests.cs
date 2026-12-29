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
            check(found && rejected == 0 && offers is [{ Id: "Vendor.Editor", Available: "2.0" }],
                "an empty target cannot turn a display name into an upgrade " + fields[0]);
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
    }
}
