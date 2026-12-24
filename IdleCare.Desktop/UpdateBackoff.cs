namespace IdleCare.Desktop;

internal sealed class UpdateBackoff
{
    private readonly Dictionary<PackageKey, AppUpdateOutcome> _held = [];

    internal static UpdateBackoff Load() => new(AppUpdateHistoryStore.ReadLatest(1000), DateTimeOffset.Now);

    internal UpdateBackoff(IEnumerable<AppUpdateOutcome> newestFirst, DateTimeOffset now)
    {
        foreach (var group in newestFirst.Where(a => a.At <= now && now - a.At < TimeSpan.FromDays(7)
            && a.Status != "Skipped").GroupBy(a => new PackageKey(a.Id, a.Source)))
        {
            var attempts = group.Take(2).ToArray();
            if (attempts.Length == 2 && attempts.All(a => a.Status is "Failed" or "Unverified")
                && now - attempts[0].At < TimeSpan.FromHours(48)
                && SameVersions(attempts[0], attempts[1].CurrentVersion, attempts[1].AvailableVersion))
                _held[group.Key] = attempts[0];
        }
    }

    private static bool SameVersions(AppUpdateOutcome attempt, string current, string target) =>
        string.Equals(attempt.CurrentVersion, current, StringComparison.OrdinalIgnoreCase)
        && string.Equals(attempt.AvailableVersion, target, StringComparison.OrdinalIgnoreCase);

    internal DateTimeOffset? Until(string id, string source, string current, string target) =>
        _held.TryGetValue(new(id, source), out var prior) && SameVersions(prior, current, target)
            ? prior.At.AddHours(48).ToLocalTime() : null;

    internal string Notice(string language, string name, DateTimeOffset until) => string.Format(
        UiTranslations.Translate("{0} · İki başarısız denemeden sonra otomatik güncelleme {1:g} tarihine kadar ertelendi. Elle deneyebilirsiniz.", language),
        name, until);
}
