namespace IdleCare.Desktop;

// Preview, execution and the time estimate must agree on which steps are active.
internal static class MaintenancePlan
{
    internal static bool HeavyDue(MaintenanceSettings settings, bool manual, DateTimeOffset now, DateTimeOffset? last) =>
        settings.EskiBilesenleriTemizle && ((manual && settings.ResetBase)
            || (settings.HaftalikAgirIsler && (last is null || now - last.Value >= TimeSpan.FromDays(7))));

    internal static bool Includes(string name, MaintenanceSettings settings, bool heavyDue) => name switch
    {
        "AgirIsler" => heavyDue,
        "GeriYukleme" => settings.GeriYuklemeNoktasi,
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
