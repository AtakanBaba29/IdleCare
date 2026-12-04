using System.Text.Json.Serialization;
using System.Text.Json;

namespace IdleCare.Desktop;

public sealed class MaintenanceSettings
{
    // These names deliberately match the legacy IdleCare JSON file so existing settings can be imported.
    public int BostaDakika { get; set; } = 16;
    public int BakimAraligiSaat { get; set; } = 24;
    public int CpuEsigiYuzde { get; set; } = 35;
    public int AgEsigiKBs { get; set; } = 500;
    public int TempEskiGun { get; set; } = 7;
    public bool TarayiciOnbellegiTemizle { get; set; } = true;
    public bool KucukResimOnbellegiTemizle { get; set; } = true;
    public bool DirectXShaderOnbellegiTemizle { get; set; } = true;
    public bool EkUygulamaOnbellegiTemizle { get; set; } = true;
    public bool WindowsGunlukleriniTemizle { get; set; } = true;
    public bool SonKullanilanlariTemizle { get; set; } = true;
    public bool PanoGecmisiniTemizle { get; set; } = true;
    public bool TarayiciGecmisiniTemizle { get; set; } = true;
    public bool TarayiciOturumlariniTemizle { get; set; } = true;
    public bool DnsOnbellegiTemizle { get; set; } = true;
    public bool StoreOnbellegiTemizle { get; set; } = true;
    public bool TeslimOptimizasyonuTemizle { get; set; } = true;
    public int IndirilenlerGun { get; set; } = 40;
    public bool IndirilenlerGeriDonusumeGonder { get; set; } = true;
    public int GeriDonusumGun { get; set; } = 30;
    public bool GeriYuklemeNoktasi { get; set; } = true;
    public int GeriYuklemeAraligiGun { get; set; } = 1;
    public string WindowsGuncelle { get; set; } = "kur";
    public string SurucuGuncelle { get; set; } = "kur";
    public bool UygulamalariOtomatikGuncelle { get; set; } = true;
    public bool MicrosoftUygulamalari { get; set; } = true;
    public bool AcikUygulamalariKapat { get; set; } = true;
    public bool ZorlaKapat { get; set; } = true;
    public bool GuncellemedenSonraYenidenAc { get; set; } = true;
    public bool GuncellemeSonrasiAcilanUygulamalariKapat { get; set; } = true;
    public bool BilinmeyenSurumluleriDeGuncelle { get; set; } = true;
    public List<string> UygulamaHaricListesi { get; set; } = [];
    public List<string> KapatilmayacakUygulamalar { get; set; } = [];
    public int UygulamaZamanAsimiDakika { get; set; } = 20;
    public bool EskiBilesenleriTemizle { get; set; } = true;
    public bool ResetBase { get; set; } = true;
    public bool HaftalikAgirIsler { get; set; } = true;
    public bool OlayTaramasi { get; set; } = true;
    public bool Bildirim { get; set; } = true;
    public bool DusukPildeBakimiErtele { get; set; } = true;
    public int MinimumPilYuzdesi { get; set; } = 25;
    public bool OyunModuAcikTut { get; set; }
    public bool KullanilmayanUygulamalariTara { get; set; } = true;
    public int KullanilmayanUygulamaGun { get; set; } = 90;
    public bool OlculuAgKontrolu { get; set; } = true;
    public List<string> EkOlculuAglar { get; set; } = [];
    public bool GuvenliYenidenBaslat { get; set; }
    public bool YenidenBaslatmaHemen { get; set; }
    public string Language { get; set; } = "tr-TR";
    public int AyarSurumu { get; set; } = 8;
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalProperties { get; set; }
    [JsonIgnore] public DateTimeOffset? LastMaintenanceAt { get; set; }
    [JsonIgnore] public DateTimeOffset? LastHeavyMaintenanceAt { get; set; }

    // Internal C# names used by the first migrated maintenance features.
    [JsonIgnore] public bool AutomaticMaintenanceEnabled { get => BostaDakika > 0; set { if (!value) BostaDakika = 0; else if (BostaDakika <= 0) BostaDakika = 16; } }
    [JsonIgnore] public int IdleMinutesBeforeMaintenance { get => Math.Max(BostaDakika, 1); set => BostaDakika = value; }
    [JsonIgnore] public int MinimumHoursBetweenRuns { get => Math.Max(BakimAraligiSaat, 1); set => BakimAraligiSaat = value; }
    [JsonIgnore] public int TemporaryFilesAgeDays { get => TempEskiGun; set => TempEskiGun = value; }
    [JsonIgnore] public bool ClearTemporaryFiles { get; set; } = true;
    [JsonIgnore] public bool ClearShaderCaches { get => DirectXShaderOnbellegiTemizle; set => DirectXShaderOnbellegiTemizle = value; }
    [JsonIgnore] public bool ClearApplicationLogs { get => EkUygulamaOnbellegiTemizle; set => EkUygulamaOnbellegiTemizle = value; }
}
