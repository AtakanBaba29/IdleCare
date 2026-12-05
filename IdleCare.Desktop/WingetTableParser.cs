using System.Text.RegularExpressions;

namespace IdleCare.Desktop;

internal sealed record WingetUpgradeEntry(string Id, string Name, string Current, string Available, string Source);

/// <summary>Reads WinGet's human-readable tables without relying on fixed console column widths.</summary>
internal static class WingetTableParser
{
    private static readonly Regex AnsiEscape = new(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07]*(?:\x07|\x1B\\))", RegexOptions.Compiled);
    private static readonly Regex DottedPackageId = new(@"^[A-Za-z0-9][A-Za-z0-9_+-]*(?:\.[A-Za-z0-9][A-Za-z0-9_+-]*)+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex StorePackageId = new(@"^[A-Za-z0-9]{10,20}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NumericVersionOnly = new(@"^\d+(?:\.\d+)+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex VersionToken = new(@"^[A-Za-z0-9][A-Za-z0-9._+-]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static List<InstalledAppEntry> Parse(string output, MaintenanceSettings settings)
    {
        if (!TryFindTable(output, requireAvailable: false, requireSource: false, out var table)) return [];

        var excluded = settings.UygulamaHaricListesi.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var protectedApps = settings.KapatilmayacakUygulamalar.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<InstalledAppEntry>();

        foreach (var line in table.Lines.Skip(table.SeparatorIndex + 1))
        {
            if (!TryReadRow(line, table.HasAvailable, table.HasSource, out var row)) continue;
            if (!IsPackageId(row.Id) && !IsUnmanagedEntry(row.Id)) continue;
            if (IsUnmanagedEntry(row.Id) || !seen.Add(row.Id)) continue;
            rows.Add(new InstalledAppEntry
            {
                Name = row.Name,
                Id = row.Id,
                Version = row.Current,
                Available = row.Available,
                Update = !excluded.Contains(row.Id),
                Close = !protectedApps.Contains(row.Id)
            });
        }

        return rows
            .OrderBy(row => string.IsNullOrEmpty(row.Available) ? 1 : 0)
            .ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static List<WingetUpgradeEntry> ParseUpgrades(string output, out bool tableFound, out int rejectedRows)
    {
        tableFound = TryFindTable(output, requireAvailable: true, requireSource: true, out var table);
        rejectedRows = 0;
        if (!tableFound) return [];

        var entries = new List<WingetUpgradeEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in table.Lines.Skip(table.SeparatorIndex + 1))
        {
            if (string.IsNullOrWhiteSpace(line) || IsSeparator(line) || IsHeader(line)) continue;
            if (TryReadRow(line, hasAvailable: true, hasSource: true, out var row) &&
                IsPackageId(row.Id) && IsVersion(row.Current) && IsVersion(row.Available) && IsSource(row.Source))
            {
                if (seen.Add(row.Id)) entries.Add(new(row.Id, row.Name, row.Current, row.Available, row.Source));
                continue;
            }

            // Only count lines with enough fields to resemble a table row. This helps distinguish
            // malformed/truncated package rows from normal WinGet explanatory text.
            if (SplitFields(line).Length >= 5) rejectedRows++;
        }

        return entries;
    }

    private sealed record Table(string[] Lines, int HeaderIndex, int SeparatorIndex, bool HasAvailable, bool HasSource);
    private sealed record Row(string Name, string Id, string Current, string Available, string Source);

    private static bool TryFindTable(string output, bool requireAvailable, bool requireSource, out Table table)
    {
        var normalized = AnsiEscape.Replace(output ?? string.Empty, string.Empty).Replace('\r', '\n');
        var lines = normalized.Split('\n');
        Table? lastMatch = null;

        for (var headerIndex = 0; headerIndex < lines.Length; headerIndex++)
        {
            if (!TryReadHeader(lines[headerIndex], out var hasAvailable, out var hasSource) ||
                (requireAvailable && !hasAvailable) || (requireSource && !hasSource)) continue;

            var separatorIndex = headerIndex + 1;
            while (separatorIndex < lines.Length && string.IsNullOrWhiteSpace(lines[separatorIndex])) separatorIndex++;
            if (separatorIndex < lines.Length && IsSeparator(lines[separatorIndex]))
                lastMatch = new Table(lines, headerIndex, separatorIndex, hasAvailable, hasSource);
        }

        if (lastMatch is null)
        {
            table = null!;
            return false;
        }

        table = lastMatch;
        return true;
    }

    private static bool TryReadHeader(string line, out bool hasAvailable, out bool hasSource)
    {
        var fields = SplitFields(line);
        hasAvailable = fields.Any(field => IsOneOf(field, "Available", "Kullanılabilir"));
        hasSource = fields.Any(field => IsOneOf(field, "Source", "Kaynak"));
        return fields.Length >= 3 &&
               IsOneOf(fields[0], "Name", "Ad") &&
               fields[1].Equals("Id", StringComparison.OrdinalIgnoreCase) &&
               IsOneOf(fields[2], "Version", "Sürüm");
    }

    private static bool TryReadRow(string line, bool hasAvailable, bool hasSource, out Row row)
    {
        row = null!;
        if (string.IsNullOrWhiteSpace(line) || IsSeparator(line)) return false;

        var fields = SplitFields(line);
        var tailCount = 2 + (hasAvailable ? 1 : 0) + (hasSource ? 1 : 0); // Id, current, optional available and source.
        if (fields.Length <= tailCount) return false;

        var tail = fields.Length - tailCount;
        var name = string.Join(' ', fields.Take(tail)).Trim();
        var id = fields[tail];
        var current = fields[tail + 1];
        var available = hasAvailable ? fields[tail + 2] : string.Empty;
        var source = hasSource ? fields[^1] : "winget";
        if (name.Length == 0 || id.Length == 0) return false;

        row = new(name, id, current, available, source);
        return true;
    }

    private static string[] SplitFields(string line) =>
        Regex.Split(line.Trim(), @"\s+").Where(field => field.Length > 0).ToArray();

    private static bool IsHeader(string line) => TryReadHeader(line, out _, out _);
    private static bool IsSeparator(string line) => Regex.IsMatch(line, @"^\s*-{3,}");
    private static bool IsUnmanagedEntry(string id) =>
        id.StartsWith("ARP\\", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("MSIX\\", StringComparison.OrdinalIgnoreCase);

    internal static bool IsPackageId(string id)
    {
        if (id.Contains("...", StringComparison.Ordinal) || id.Contains('…') || IsUnmanagedEntry(id) || NumericVersionOnly.IsMatch(id)) return false;
        return DottedPackageId.IsMatch(id) || StorePackageId.IsMatch(id);
    }

    private static bool IsVersion(string value) =>
        value.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("Latest", StringComparison.OrdinalIgnoreCase) ||
        VersionToken.IsMatch(value) && value.Any(char.IsDigit);

    private static bool IsSource(string source) =>
        source.Length > 0 && source.Length <= 64 &&
        source.All(character => char.IsLetterOrDigit(character) || character is '.' or '_' or '-');

    private static bool IsOneOf(string value, params string[] candidates) =>
        candidates.Any(candidate => value.Equals(candidate, StringComparison.OrdinalIgnoreCase));
}
