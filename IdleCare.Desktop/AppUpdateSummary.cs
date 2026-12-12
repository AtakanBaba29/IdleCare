namespace IdleCare.Desktop;

// Results arrive in execution order. A retry replaces just that package's previous result.
internal sealed class AppUpdateSummary
{
    internal AppUpdateOutcome[] Latest { get; }
    internal int Updated { get; }
    internal int Failed { get; }
    internal int Unverified { get; }
    internal int Skipped { get; }
    internal int Restart { get; }
    internal int Reopen { get; }

    internal AppUpdateSummary(IEnumerable<AppUpdateOutcome> attempts)
    {
        Latest = attempts.GroupBy(x => new PackageKey(x.Id, x.Source)).Select(g => g.Last()).ToArray();
        Updated = Latest.Count(x => x.IsUpdated);
        Failed = Latest.Count(x => x.Status == "Failed");
        Unverified = Latest.Count(x => x.Status == "Unverified");
        Skipped = Latest.Count(x => x.Status is "Skipped" or "NotAvailable");
        Restart = Latest.Count(x => x.Status is "WindowsRestartRequired" or "RestartRequired");
        Reopen = Latest.Count(x => x.Status == "ApplicationOpenRequired");
    }

    internal string Format(string language)
    {
        string T(string text) => UiTranslations.Translate(text, language);
        if (Latest.Length == 0) return T("Uygulanabilir güncelleme yok.");
        var parts = new List<string> { T("Güncellenen") + " " + AppBatchProgress.Ratio(Updated, Latest.Length, language) };
        void Add(int count, string description)
        {
            if (count > 0) parts.Add(count + T(" " + description));
        }
        Add(Failed, "başarısız");
        Add(Unverified, "doğrulanamadı");
        Add(Skipped, "atlandı");
        Add(Restart, "Windows yeniden başlatması gerekli");
        Add(Reopen, "uygulama elle açılmalı");
        return string.Join(" · ", parts);
    }
}
