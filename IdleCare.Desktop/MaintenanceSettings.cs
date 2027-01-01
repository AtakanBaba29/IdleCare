using System.Text.Json.Serialization;
using System.Text.Json;

namespace IdleCare.Desktop;

public sealed class MaintenanceSettings
{
    public BackupOptions Backup { get; set; } = new();
    // These names deliberately match the legacy IdleCare JSON file so existing settings can be imported.
    public int BostaDakika { get; set; } = 16;
    public int BakimAraligiSaat { get; set; } = 24;
    public int CpuEsigiYuzde { get; set; } = 35;
    public int AgEsigiKBs { get; set; } = 500;
    public bool RamTemizle { get; set; }
    public bool RamCalisma { get; set; }
    public bool RamSistem { get; set; }
    public bool RamDosya { get; set; }
    public bool RamDusuk { get; set; } = true;
    public bool RamBekleme { get; set; }
    public bool RamSayfa { get; set; }
    public bool RamKayit { get; set; }
    public bool RamBirlestir { get; set; }
    public int TempEskiGun { get; set; } = 7;
    public bool TarayiciOnbellegiTemizle { get; set; } = true;
    public bool KucukResimOnbellegiTemizle { get; set; } = true;
    public bool DirectXShaderOnbellegiTemizle { get; set; } = true;
    public bool EkUygulamaOnbellegiTemizle { get; set; } = true;
    public bool AkilliOnbellek { get; set; } = true;
    public bool WindowsGunlukleriniTemizle { get; set; }
    public bool SonKullanilanlariTemizle { get; set; }
    public bool PanoGecmisiniTemizle { get; set; }
    public bool TarayiciGecmisiniTemizle { get; set; }
    public bool TarayiciOturumlariniTemizle { get; set; }
    public bool DnsOnbellegiTemizle { get; set; } = true;
    public bool StoreOnbellegiTemizle { get; set; } = true;
    public bool TeslimOptimizasyonuTemizle { get; set; } = true;
    public int IndirilenlerGun { get; set; }
    public bool IndirilenlerGeriDonusumeGonder { get; set; } = true;
    public int GeriDonusumGun { get; set; }
    public bool GeriYuklemeNoktasi { get; set; } = true;
    public int GeriYuklemeAraligiGun { get; set; } = 1;
    public string WindowsGuncelle { get; set; } = "kur";
    public string SurucuGuncelle { get; set; } = "kur";
    public bool UygulamalariOtomatikGuncelle { get; set; } = true;
    public bool MicrosoftUygulamalari { get; set; } = true;
    public bool AcikUygulamalariKapat { get; set; }
    public bool ZorlaKapat { get; set; }
    public bool GuncellemedenSonraYenidenAc { get; set; } = true;
    public bool GuncellemeSonrasiAcilanUygulamalariKapat { get; set; } = true;
    public bool BilinmeyenSurumluleriDeGuncelle { get; set; } = true;
    public List<string> UygulamaHaricListesi { get; set; } = [];
    public List<SkippedVersion> AtlananSurumler { get; set; } = [];
    public List<string> KapatilmayacakUygulamalar { get; set; } = [];
    public int UygulamaZamanAsimiDakika { get; set; } = 20;
    public bool EskiBilesenleriTemizle { get; set; } = true;
    public bool ResetBase { get; set; }
    public bool HaftalikAgirIsler { get; set; } = true;
    public bool OlayTaramasi { get; set; } = true;
    public bool Bildirim { get; set; } = true;
    public bool DusukPildeBakimiErtele { get; set; } = true;
    public int MinimumPilYuzdesi { get; set; } = 25;
    public bool OyunModuAcikTut { get; set; }
    public bool ArkaPlanOyunKaydiniKapat { get; set; }
    public bool XboxGameBarKapat { get; set; }
    public bool KullanilmayanUygulamalariTara { get; set; } = true;
    public int KullanilmayanUygulamaGun { get; set; } = 90;
    public bool OlculuAgKontrolu { get; set; } = true;
    public List<string> EkOlculuAglar { get; set; } = [];
    public bool GuvenliYenidenBaslat { get; set; }
    public bool YenidenBaslatmaHemen { get; set; }
    public string Language { get; set; } = DefaultLanguage(System.Globalization.CultureInfo.CurrentUICulture);
    [JsonConverter(typeof(TrayStyleConverter))]
    public string TrayIconStyle { get; set; } = "tile";
    internal static string DefaultLanguage(System.Globalization.CultureInfo culture) =>
        culture.TwoLetterISOLanguageName switch { "tr" => "tr-TR", "ru" => "ru-RU", _ => "en-US" };
    public int AyarSurumu { get; set; } = 10;
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalProperties { get; set; }
    [JsonIgnore] public DateTimeOffset? LastMaintenanceAt { get; set; }
    [JsonIgnore] public DateTimeOffset? LastHeavyMaintenanceAt { get; set; }
    internal bool InvalidMaintenanceTimestamp { get; set; }
    // Per-editor baselines distinguish actual edits from a stale copy of a preference.
    internal string? SavedLanguage { get; set; }
    internal string? SavedTrayIconStyle { get; set; }
    internal (bool Recording, bool GameBar)? SavedGaming { get; set; }
    internal void RememberEditorValues()
    {
        SavedLanguage = Language;
        SavedTrayIconStyle = TrayIconStyle;
        SavedGaming = (ArkaPlanOyunKaydiniKapat, XboxGameBarKapat);
    }

    internal void CopyMaintenanceTimes(MaintenanceSettings current)
    {
        LastMaintenanceAt = current.LastMaintenanceAt;
        LastHeavyMaintenanceAt = current.LastHeavyMaintenanceAt;
        InvalidMaintenanceTimestamp = current.InvalidMaintenanceTimestamp;
    }

    // Internal C# names used by the first migrated maintenance features.
    [JsonIgnore] public bool AutomaticMaintenanceEnabled { get => BostaDakika > 0; set { if (!value) BostaDakika = 0; else if (BostaDakika <= 0) BostaDakika = 16; } }
    [JsonIgnore] public int IdleMinutesBeforeMaintenance { get => Math.Max(BostaDakika, 1); set => BostaDakika = value; }
    [JsonIgnore] public int MinimumHoursBetweenRuns { get => Math.Max(BakimAraligiSaat, 1); set => BakimAraligiSaat = value; }
    [JsonIgnore] public int TemporaryFilesAgeDays { get => TempEskiGun; set => TempEskiGun = value; }
    [JsonPropertyName("GeciciDosyalariTemizle")] public bool ClearTemporaryFiles { get; set; } = true;
    [JsonIgnore] public bool ClearShaderCaches { get => DirectXShaderOnbellegiTemizle; set => DirectXShaderOnbellegiTemizle = value; }
    [JsonIgnore] public bool ClearApplicationLogs { get => EkUygulamaOnbellegiTemizle; set => EkUygulamaOnbellegiTemizle = value; }
}

// Ignore malformed values only for this cosmetic field. The normal recovery
// path must still reject incomplete safety and maintenance settings.
internal sealed class TrayStyleConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return reader.GetString() ?? "tile";
        reader.Skip();
        return "tile";
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}
