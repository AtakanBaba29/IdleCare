using System.Text.RegularExpressions;

namespace IdleCare.Desktop;

internal sealed record WingetUpgradeEntry(string Id, string Name, string Current, string Available, string Source, bool RequiresExplicitUpgrade = false, string? StoreProductId = null)
{
    public bool Matches(IEnumerable<string> ids) => ids.Any(id => id.Equals(Id, StringComparison.OrdinalIgnoreCase)
        || (Source == StoreAppUpdates.Source && Id.StartsWith(id + "_", StringComparison.OrdinalIgnoreCase))
        || (StoreProductId is not null && id.Equals(StoreProductId, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>Reads WinGet's human-readable tables without relying on fixed console column widths.</summary>
internal static class WingetTableParser
{
    private static readonly Regex AnsiEscape = new(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07]*(?:\x07|\x1B\\))", RegexOptions.Compiled);
    private static readonly Regex DottedPackageId = new(@"^[A-Za-z0-9][A-Za-z0-9_+-]*(?:\.[A-Za-z0-9][A-Za-z0-9_+-]*)+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex StorePackageId = new(@"^[A-Za-z0-9]{10,20}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NumericVersionOnly = new(@"^\d+(?:\.\d+)+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex VersionToken = new(@"^[A-Za-z0-9][A-Za-z0-9._+-]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static List<InstalledAppEntry> Parse(string output, MaintenanceSettings settings, string defaultSource = "winget")
    {
        var tables = ReadTables(output);

        var excluded = settings.UygulamaHaricListesi.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var protectedApps = settings.KapatilmayacakUygulamalar.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<(PackageKey Package, string Version)>();
        var rows = new List<InstalledAppEntry>();

        foreach (var table in tables)
        {
            foreach (var line in table.Rows)
            {
                var hasTarget = table.HasAvailable && !table.EmptyTarget(line);
                if (!TryReadRow(line, hasTarget, table.HasSource, out var row) || !IsPackageId(row.Id) || !IsInstalledVersion(row.Current))
                {
                    // WinGet leaves Available blank for installed packages that are already current.
                    if (hasTarget && TryReadRow(line, false, table.HasSource, out var alternate)
                        && IsPackageId(alternate.Id) && IsInstalledVersion(alternate.Current))
                        row = alternate;
                    // A truncated version is still a registration. Losing it could let a
                    // second, up-to-date row falsely confirm the whole package.
                    else if (row is not null && IsPackageId(row.Id)) row = row with { Current = "Unknown" };
                    else continue;
                }
                var source = table.HasSource ? row.Source : defaultSource;
                if (!seen.Add((new PackageKey(row.Id, source), row.Current))) continue;
                rows.Add(new InstalledAppEntry
                {
                    Name = row.Name, Id = row.Id, Version = row.Current, Available = row.Available, Source = source,
                    Update = !excluded.Contains(row.Id), Close = !protectedApps.Contains(row.Id)
                });
            }
        }

        return rows
            .OrderBy(row => string.IsNullOrEmpty(row.Available) ? 1 : 0)
            .ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    internal static bool HasUpgradeTable(string output) => ReadTables(output).Any(table => table.HasAvailable && table.HasSource);

    public static List<WingetUpgradeEntry> ParseUpgrades(string output, out bool tableFound, out int rejectedRows)
    {
        tableFound = false;
        rejectedRows = 0;
        var entries = new List<WingetUpgradeEntry>();
        var offers = new List<Row>();
        var blocked = new HashSet<PackageKey>();
        var explicitOnly = new HashSet<PackageKey>();
        foreach (var table in ReadTables(output))
        {
            if (!table.HasSource || (!table.HasAvailable && table.Section == UpgradeSection.Regular)) continue;
            tableFound |= table.HasAvailable;
            foreach (var line in table.Rows)
            {
                var hasTarget = table.HasAvailable && !table.EmptyTarget(line);
                if (!TryReadRow(line, hasTarget, true, out var row)) continue;
                // Restrictions identify a package even if the target version is missing.
                if (table.Section != UpgradeSection.Regular && IsPackageId(row.Id) && IsSource(row.Source))
                {
                    var key = new PackageKey(row.Id, row.Source);
                    if (table.Section == UpgradeSection.Blocked) blocked.Add(key);
                    else explicitOnly.Add(key);
                }
                if (table.Section == UpgradeSection.Blocked || !hasTarget) continue;
                if (!IsPackageId(row.Id) || !IsInstalledVersion(row.Current) || !IsVersion(row.Available)
                    || row.Available.Equals("Unknown", StringComparison.OrdinalIgnoreCase) || !IsSource(row.Source))
                {
                    if (IsPackageId(row.Id) || IsVersion(row.Current) || IsVersion(row.Available)) rejectedRows++;
                    continue;
                }
                offers.Add(row);
            }
        }
        // An exact upgrade command addresses one ID and source, even when
        // WinGet lists multiple registrations or repeats a package under a pin.
        foreach (var group in offers.GroupBy(item => new PackageKey(item.Id, item.Source)))
        {
            if (blocked.Contains(group.Key)) continue;
            var row = group.First();
            if (group.Any(item => !row.Current.Equals(item.Current, StringComparison.OrdinalIgnoreCase)
                || !row.Available.Equals(item.Available, StringComparison.OrdinalIgnoreCase)))
            {
                rejectedRows += group.Count();
                continue;
            }
            // Only suppress an exact match. "< 4.0" can still upgrade to 4.0.
            if (row.Current.Equals(row.Available, StringComparison.OrdinalIgnoreCase)) continue;
            entries.Add(new(row.Id, row.Name, row.Current, row.Available, row.Source, explicitOnly.Contains(group.Key)));
        }
        return entries;
    }

    private enum UpgradeSection { Regular, Explicit, Blocked }
    private sealed record Table(string[] Rows, bool HasAvailable, bool HasSource, UpgradeSection Section, int TargetWidth)
    {
        // Splitting on whitespace loses an empty Available cell. Count back from Source
        // using this table's header, so wide characters in the app name don't shift the test.
        internal bool EmptyTarget(string line)
        {
            if (TargetWidth == 0) return false;
            var row = line.AsSpan().TrimEnd();
            var source = row.LastIndexOfAny(' ', '\t') + 1;
            return source >= TargetWidth && row[(source - TargetWidth)..source].IsWhiteSpace();
        }
    }
    private sealed record Row(string Name, string Id, string Current, string Available, string Source);

    private static IEnumerable<Table> ReadTables(string output)
    {
        var lines = AnsiEscape.Replace(output, string.Empty).ReplaceLineEndings("\n").Split('\n');
        bool foundTable = false;
        for (int i = 0; i < lines.Length; i++)
        {
            if (!TryReadHeader(lines[i], out var available, out var source)) continue;
            int separator = i + 1;
            while (separator < lines.Length && string.IsNullOrWhiteSpace(lines[separator])) separator++;
            if (separator == lines.Length || !IsSeparator(lines[separator])) continue;

            int caption = i - 1;
            while (caption >= 0 && string.IsNullOrWhiteSpace(lines[caption])) caption--;
            string preceding = caption >= 0 ? lines[caption] : "";
            var section = ClassifySection(preceding, foundTable);
            int start = separator + 1, end = start;
            while (end < lines.Length && !string.IsNullOrWhiteSpace(lines[end]) && !IsHeader(lines[end])) end++;
            var targetWidth = available && source ? Regex.Match(lines[i], @"(\S+\s+)\S+\s*$").Groups[1].Length : 0;
            yield return new Table(lines[start..end], available, source, section, targetWidth);
            foundTable = true;
            i = end - 1;
        }
    }

    private static UpgradeSection ClassifySection(string caption, bool followingTable)
    {
        if (Regex.IsMatch(caption, @"require explicit targeting|требуется явный выбор|açıkça hedef|açık hedefleme", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return UpgradeSection.Explicit;
        if (followingTable || Regex.IsMatch(caption, @"pin that needs to be removed|закрепление, которое необходимо удалить|sabit(lemenin|lemeyi|leme).*kaldır", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return UpgradeSection.Blocked;
        return UpgradeSection.Regular;
    }

    private static bool TryReadHeader(string line, out bool hasAvailable, out bool hasSource)
    {
        var fields = SplitFields(line);
        hasAvailable = fields.Any(field => IsOneOf(field, "Available", "Kullanılabilir", "Доступно"));
        hasSource = fields.Any(field => IsOneOf(field, "Source", "Kaynak", "Источник"));
        return fields.Length >= 3 &&
               IsOneOf(fields[0], "Name", "Ad", "Имя") &&
               IsOneOf(fields[1], "Id", "Kimlik", "ИД") &&
               IsOneOf(fields[2], "Version", "Sürüm", "Версия");
    }

    private static bool TryReadRow(string line, bool hasAvailable, bool hasSource, out Row row)
    {
        row = null!;
        if (string.IsNullOrWhiteSpace(line) || IsSeparator(line)) return false;

        var fields = SplitFields(line);
        var tailCount = 2 + (hasAvailable ? 1 : 0) + (hasSource ? 1 : 0); // Id, current, optional available and source.
        if (fields.Length <= tailCount) return false;

        var tail = fields.Length - tailCount;
        // WinGet can print an approximate installed version as two fields, e.g. "< 1.1".
        var separateQualifier = fields[tail] is "<" or ">";
        var idIndex = separateQualifier ? tail - 1 : tail;
        if (idIndex < 1) return false;
        var name = string.Join(' ', fields.Take(idIndex)).Trim();
        var id = fields[idIndex];
        var current = separateQualifier ? fields[tail] + " " + fields[tail + 1] : fields[tail + 1];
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

    private static bool IsInstalledVersion(string value)
    {
        if (value.StartsWith('<') || value.StartsWith('>'))
        {
            var boundary = value[1..].TrimStart();
            return IsConcreteVersion(boundary);
        }
        return IsVersion(value);
    }

    private static bool IsVersion(string value) =>
        value.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("Latest", StringComparison.OrdinalIgnoreCase) ||
        IsConcreteVersion(value);

    private static bool IsConcreteVersion(string value) =>
        !value.Contains("...", StringComparison.Ordinal) && VersionToken.IsMatch(value) && value.Any(char.IsDigit);

    private static bool IsSource(string source) =>
        source.Length > 0 && source.Length <= 64 &&
        source.All(character => char.IsLetterOrDigit(character) || character is '.' or '_' or '-');

    private static bool IsOneOf(string value, params string[] candidates) =>
        candidates.Any(candidate => value.Equals(candidate, StringComparison.OrdinalIgnoreCase));
}
