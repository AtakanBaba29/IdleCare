using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace IdleCare.Desktop;

internal static class StoreAppUpdates
{
    internal const string Source = "Microsoft Store";
    private const string StoreFamily = "Microsoft.WindowsStore_8wekyb3d8bbwe";
    private static readonly TimeSpan QueryLimit = TimeSpan.FromSeconds(60);
    private static readonly string ToolPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "store.exe");
    internal sealed record Package(string Id, string Name, string Version, string Status, string? ProductId);

    private static List<Package> Read(string command, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken token, bool applying = false)
    {
        token.ThrowIfCancellationRequested();
        if (timeout <= TimeSpan.Zero) throw new TimeoutException("Microsoft Store işlemi zaman sınırını aştı.");
        if (!File.Exists(ToolPath)) throw new FileNotFoundException("Microsoft Store komut satırı aracı bulunamadı.");
        var output = SystemMaintenanceSteps.RunCapture(ToolPath, args, timeout, token);
        return Parse(output, command, applying);
    }

    internal static List<Package> Parse(SystemMaintenanceSteps.ProcessOutput output, string command, bool applying)
    {
        var packages = new List<Package>();
        var completed = false;
        var sawCompletion = false;
        var count = -1;
        string? error = null;
        try
        {
            foreach (var line in output.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                using var doc = JsonDocument.Parse(line);
                var row = doc.RootElement;
                if (row.GetProperty("schemaVersion").GetInt32() != 1 || row.GetProperty("command").GetString() != command)
                    throw new InvalidDataException("Microsoft Store yanıtı doğrulanamadı.");
                var data = row.GetProperty("data");
                switch (row.GetProperty("type").GetString())
                {
                    case "item":
                    case "result":
                        if (sawCompletion) throw new InvalidDataException("Microsoft Store yanıtı doğrulanamadı.");
                        // Some apply results only describe the operation. A separate query verifies the installed version.
                        if (applying) break;
                        var id = data.GetProperty("packageId").GetString();
                        if (!ValidFamily(id))
                            throw new InvalidDataException("Microsoft Store paket kimliği veya sürümü okunamadı.");
                        string? Field(string key) => data.TryGetProperty(key, out var value) &&
                            value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                        var version = Field("version");
                        var status = Field("status");
                        if (!Version.TryParse(version, out _) || string.IsNullOrWhiteSpace(status))
                        {
                            // Count a defective list row, but never install from it. A single-package
                            // response must still be complete before it can verify an installation.
                            if (command != "updates") throw new InvalidDataException("Microsoft Store yanıtı doğrulanamadı.");
                            status = "";
                        }
                        var productId = Field("storeId")?.Trim();
                        packages.Add(new(id!, Field("displayName") ?? id!, version ?? "", status,
                            string.IsNullOrEmpty(productId) ? null : productId));
                        break;
                    case "error":
                        // An error event can lack a message even when the process exits with zero.
                        error ??= "";
                        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("message", out var message) &&
                            message.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(message.GetString()))
                            error = message.GetString();
                        break;
                    case "completed":
                        if (sawCompletion) throw new InvalidDataException("Microsoft Store yanıtı doğrulanamadı.");
                        sawCompletion = true;
                        completed = data.GetProperty("status").GetString() == "succeeded" && !data.GetProperty("partial").GetBoolean();
                        count = data.GetProperty("count").GetInt32();
                        if (applying && data.TryGetProperty("operationStatus", out var operation) &&
                            operation.GetString() is { } state && Regex.IsMatch(state, "fail|error|cancel", RegexOptions.IgnoreCase))
                            error = string.IsNullOrWhiteSpace(error) ? state : error;
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("Microsoft Store yanıtı doğrulanamadı.", ex);
        }
        if (output.ExitCode != 0 || !completed || error is not null || (!applying && count != packages.Count))
        {
            var detail = string.IsNullOrWhiteSpace(error) ? output.Error.Trim() : error.Trim();
            if (detail.Length == 0 && output.ExitCode != 0) detail = $"({output.ExitCode})";
            throw new InvalidOperationException("Microsoft Store işlemi tamamlanamadı." + (detail.Length > 0 ? " " + detail : ""));
        }
        return packages;
    }

    private static bool ValidFamily(string? id) => id is not null && Regex.IsMatch(id, @"\A[A-Za-z0-9.-]+_[A-Za-z0-9]{13}\z", RegexOptions.CultureInvariant);

    private static Package Query(string id, TimeSpan timeout, CancellationToken token)
    {
        var rows = Read("update", ["update", id, "--format", "jsonl"], timeout, token);
        if (rows.Count == 1 && string.Equals(rows[0].Id, id, StringComparison.OrdinalIgnoreCase)) return rows[0];
        throw new InvalidDataException("Microsoft Store paket kimliği doğrulanamadı.");
    }

    internal static List<WingetUpgradeEntry> Scan(bool needProductIds, IReadOnlyCollection<PackageKey>? requested,
        CancellationToken token, out HashSet<string> unavailable)
    {
        var packages = Read("updates", ["updates", "--format", "jsonl"], QueryLimit, token);
        return Collect(packages, needProductIds, requested, id => Query(id, QueryLimit, token), token, out unavailable);
    }

    internal static List<WingetUpgradeEntry> Collect(IEnumerable<Package> packages, bool needProductIds,
        IReadOnlyCollection<PackageKey>? requested, Func<string, Package> query, CancellationToken token, out HashSet<string> unavailable)
    {
        var updates = new List<WingetUpgradeEntry>();
        unavailable = new(StringComparer.OrdinalIgnoreCase);
        token.ThrowIfCancellationRequested();
        foreach (var family in packages.GroupBy(item => item.Id, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (requested != null && !requested.Contains(new PackageKey(family.Key, Source))) continue;
            // A duplicate may supply a missing Store ID. Conflicting identities,
            // versions or statuses cannot authorize an update by row order.
            var row = family.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.ProductId)) ?? family.First();
            if (family.Any(p => p.Version != row.Version || p.Status != row.Status ||
                !string.IsNullOrWhiteSpace(p.ProductId) && !string.Equals(p.ProductId, row.ProductId, StringComparison.OrdinalIgnoreCase)))
            {
                unavailable.Add(row.Id);
                continue;
            }
            if (row.Status == "AlreadyUpToDate") continue;
            if (row.Status != "StoreUpdateAvailable")
            {
                unavailable.Add(row.Id);
                continue;
            }
            try
            {
                var item = needProductIds && string.IsNullOrWhiteSpace(row.ProductId) ? query(row.Id) : row;
                if (item.Status == "AlreadyUpToDate") continue;
                if (item.Status != "StoreUpdateAvailable" || item.Version != row.Version
                    || !item.Id.Equals(row.Id, StringComparison.OrdinalIgnoreCase)
                    || needProductIds && string.IsNullOrWhiteSpace(item.ProductId))
                {
                    unavailable.Add(row.Id);
                    continue;
                }
                updates.Add(new(item.Id, item.Name, item.Version, "Latest", Source, StoreProductId: item.ProductId));
            }
            catch (Exception ex) when (SystemMaintenanceSteps.IsUpdateSourceError(ex))
            {
                token.ThrowIfCancellationRequested();
                unavailable.Add(row.Id);
            }
        }
        token.ThrowIfCancellationRequested();
        return updates;
    }

    internal static string Details(string id, CancellationToken token)
    {
        var item = Query(id, QueryLimit, token);
        return $"{item.Name}\n{Source} · {item.Version}\n{item.Id}\n{item.ProductId}".TrimEnd();
    }

    internal static (string Status, string Detail, string Version) Apply(WingetUpgradeEntry update, MaintenanceSettings settings, CancellationToken token)
    {
        var timeout = TimeSpan.FromMinutes(settings.UygulamaZamanAsimiDakika);
        var clock = Stopwatch.StartNew();
        var requested = false;
        var applied = false;
        try
        {
            var before = Query(update.Id, QueryLimit, token);
            if (before.Status == "AlreadyUpToDate") return ("Skipped", "Microsoft Store uygulaması zaten güncel.", before.Version);
            if (!MatchesOffer(update, before))
                return ("Skipped", "Store paketi taramadan sonra değişti. Yeniden denetleyin.", before.Version);
            var protectedApp = update.Matches(settings.KapatilmayacakUygulamalar) || update.Id.Equals(StoreFamily, StringComparison.OrdinalIgnoreCase);
            if ((protectedApp || !settings.AcikUygulamalariKapat) && PackageIsRunning(update.Id))
                return ("Skipped", "Uygulama açık. Microsoft Store güncellemesi ertelendi.", update.Available);

            requested = true;
            // Updating the Store can replace store.exe before it emits its final JSON record.
            var selfUpdate = update.Id.Equals(StoreFamily, StringComparison.OrdinalIgnoreCase);
            string? applyError = null;
            var stillPending = false;
            try
            {
                Read("update", ["update", update.Id, "--apply", "--format", "jsonl"], timeout - clock.Elapsed, token, applying: true);
                applied = true;
            }
            catch (Exception ex) when (selfUpdate && SystemMaintenanceSteps.IsUpdateSourceError(ex))
            {
                applyError = ex.Message;
            }
            var verificationDeadline = clock.Elapsed + TimeSpan.FromSeconds(selfUpdate ? 90 : 45);
            if (verificationDeadline > timeout) verificationDeadline = timeout;
            while (clock.Elapsed < verificationDeadline)
            {
                try
                {
                    var after = Query(update.Id, verificationDeadline - clock.Elapsed, token);
                    stillPending = after.Status == "StoreUpdateAvailable" && after.Version == before.Version;
                    if (after.Status == "AlreadyUpToDate" && Version.Parse(after.Version) > Version.Parse(before.Version))
                        return ("Updated", "Microsoft Store kurulu sürümü doğruladı. " + before.Version + " → " + after.Version, after.Version);
                }
                catch (Exception ex) when (selfUpdate && SystemMaintenanceSteps.IsUpdateSourceError(ex))
                {
                    // The Store CLI may be briefly unavailable while its package is replaced.
                }
                var left = verificationDeadline - clock.Elapsed;
                if (left <= TimeSpan.Zero) break;
                if (token.WaitHandle.WaitOne(left < TimeSpan.FromSeconds(3) ? left : TimeSpan.FromSeconds(3)))
                    token.ThrowIfCancellationRequested();
            }
            if (applyError is not null) return (stillPending ? "Failed" : "Unverified", applyError + " Yeni sürüm doğrulanamadı.", update.Available);
            return ("Unverified", "Microsoft Store güncelleme isteğini aldı. Yeni kurulu sürüm henüz doğrulanamadı.", update.Available);
        }
        catch (Exception ex) when (SystemMaintenanceSteps.IsUpdateSourceError(ex))
        {
            return (applied || (requested && ex is TimeoutException) ? "Unverified" : "Failed", ex.Message, update.Available);
        }
    }

    internal static bool MatchesOffer(WingetUpgradeEntry offer, Package current) =>
        current.Status == "StoreUpdateAvailable" && current.Version == offer.Current
        && current.Id.Equals(offer.Id, StringComparison.OrdinalIgnoreCase)
        && (offer.StoreProductId is null || current.ProductId is null
            || offer.StoreProductId.Equals(current.ProductId, StringComparison.OrdinalIgnoreCase));

    // Query the package identity, rather than matching unrelated processes with the same display name.
    private static bool PackageIsRunning(string family)
    {
        using var self = Process.GetCurrentProcess();
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (process.SessionId != self.SessionId) continue;
                    if (family.Equals(StoreFamily, StringComparison.OrdinalIgnoreCase) &&
                        !process.ProcessName.Equals("WinStore.App", StringComparison.OrdinalIgnoreCase) && process.MainWindowHandle == IntPtr.Zero) continue;
                    using var handle = OpenProcess(0x1000, false, process.Id);
                    if (handle.IsInvalid) continue;
                    uint length = 256;
                    var buffer = new StringBuilder((int)length);
                    if (GetPackageFamilyName(handle, ref length, buffer) == 0 && family.Equals(buffer.ToString(), StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            }
            return false;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackageFamilyName(SafeProcessHandle handle, ref uint length, StringBuilder family);
}
