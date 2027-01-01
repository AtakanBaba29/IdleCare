namespace IdleCare.Desktop;

// Preview, execution and the time estimate must agree on which steps are active.
internal static class MaintenancePlan
{
    internal const string InvalidLastRun = "Son bakım tarihi geçersiz. Otomatik bakım bekletiliyor.";

    internal static DateTimeOffset ApplyDeferral(DateTimeOffset due, DateTimeOffset now, DateTimeOffset? until) =>
        until is { } end && end > now && end > due ? end.ToLocalTime() : due;

    internal static DateTimeOffset? NextRun(DateTimeOffset lastRun, int intervalHours)
    {
        // Both the status view and the worker must use elapsed hours across clock changes.
        var interval = TimeSpan.FromHours(Math.Clamp(intervalHours, 1, 720));
        var utc = lastRun.ToUniversalTime();
        if (DateTimeOffset.MaxValue - utc < interval) return null;
        return (utc + interval).ToLocalTime();
    }

    internal static bool HeavyDue(MaintenanceSettings settings, bool manual, DateTimeOffset now, DateTimeOffset? last) =>
        settings.EskiBilesenleriTemizle && ((manual && settings.ResetBase)
            || (settings.HaftalikAgirIsler && (last is null || (manual && last > now) || now - last.Value >= TimeSpan.FromDays(7))));

    internal static bool Includes(string name, MaintenanceSettings settings, bool heavyDue) => name switch
    {
        "Ram" => MemoryCleanup.Selected(settings).Any(),
        "AgirIsler" => heavyDue,
        "GeriYukleme" => settings.GeriYuklemeNoktasi,
        "DosyaYedegi" => settings.Backup.Enabled,
        "Temp" => settings.ClearTemporaryFiles || settings.WindowsGunlukleriniTemizle
            || settings.KucukResimOnbellegiTemizle || settings.DirectXShaderOnbellegiTemizle
            || settings.TarayiciOnbellegiTemizle || settings.TarayiciGecmisiniTemizle || settings.TarayiciOturumlariniTemizle
            || settings.EkUygulamaOnbellegiTemizle || settings.SonKullanilanlariTemizle
            || settings.GeriDonusumGun > 0 || settings.PanoGecmisiniTemizle,
        "Indirilenler" => settings.IndirilenlerGun > 0,
        "Onbellek" => settings.DnsOnbellegiTemizle || settings.StoreOnbellegiTemizle || settings.TeslimOptimizasyonuTemizle,
        "Olaylar" => settings.OlayTaramasi,
        "WinUpdate" => settings.WindowsGuncelle != "kapali",
        "Suruculer" => settings.SurucuGuncelle != "kapali",
        "Uygulamalar" => settings.UygulamalariOtomatikGuncelle,
        "Kullanilmayanlar" => settings.KullanilmayanUygulamalariTara && settings.KullanilmayanUygulamaGun > 0,
        _ => true
    };
}
