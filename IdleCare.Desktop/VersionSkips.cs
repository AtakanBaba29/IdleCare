namespace IdleCare.Desktop;

public sealed record SkippedVersion(string Id, string Source, string Version);

internal static class VersionSkips
{
    internal static bool CanSkip(string? version) =>
        version is { Length: > 0 and <= 256 } && version.Any(char.IsAsciiDigit)
        && !version.Contains("...", StringComparison.Ordinal)
        && version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '+');

    private static bool SamePackage(SkippedVersion entry, string id, string source) =>
        string.Equals(entry.Id, id, StringComparison.OrdinalIgnoreCase)
        && string.Equals(entry.Source, source, StringComparison.OrdinalIgnoreCase);

    internal static bool IsSkipped(MaintenanceSettings settings, WingetUpgradeEntry app) =>
        settings.AtlananSurumler.Count > 0 && CanSkip(app.Available)
        && settings.AtlananSurumler.Any(entry => SamePackage(entry, app.Id, app.Source)
            && string.Equals(entry.Version, app.Available, StringComparison.OrdinalIgnoreCase));

    internal static List<SkippedVersion> Normalize(List<SkippedVersion>? saved) =>
        (saved ?? []).Where(entry => entry is not null && !string.IsNullOrWhiteSpace(entry.Id)
            && !string.IsNullOrWhiteSpace(entry.Source) && CanSkip(entry.Version))
            .DistinctBy(entry => new PackageKey(entry.Id, entry.Source)).ToList();

    internal static void Apply(MaintenanceSettings settings, IEnumerable<InstalledAppEntry> changes)
    {
        foreach (var row in changes.Where(row => row.CanSkipVersion))
        {
            settings.AtlananSurumler.RemoveAll(entry => SamePackage(entry, row.Id, row.Source)
                && (row.SkipVersion || string.Equals(entry.Version, row.Available, StringComparison.OrdinalIgnoreCase)));
            if (row.SkipVersion) settings.AtlananSurumler.Add(new(row.Id, row.Source, row.Available));
        }
    }
}
