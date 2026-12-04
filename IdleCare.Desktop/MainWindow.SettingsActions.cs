using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace IdleCare.Desktop;

// Reads, validates, saves, and resets the settings shown by MainWindow.Settings.cs.
public partial class MainWindow
{
    private static string SettingLabel(string key) => key switch
    {
        "BostaDakika" => "Bilgisayar bu kadar dakika hareketsiz kalınca bakım başlasın", "BakimAraligiSaat" => "İki bakım arasında en az", "CpuEsigiYuzde" => "İşlemci (CPU) kullanımı bunun üstündeyse başlama (oyun, render vb.)", "AgEsigiKBs" => "Ağ trafiği bunun üstündeyse başlama (büyük indirme devam ediyorsa)",
        "OyunModuAcikTut" => "Windows Oyun Modu kapalıysa otomatik aç", "KullanilmayanUygulamalariTara" => "Uzun süredir kullanılmayan uygulama ve oyunları bulup kaldırmayı sor", "KullanilmayanUygulamaGun" => "Uygulama bu kadar gündür açılmadıysa aday göster (0 = tarama kapalı)", "Bildirim" => "Bakım tamamlanınca masaüstünde Windows bildirimi göster", "DusukPildeBakimiErtele" => "Pil düzeyi düşükken otomatik bakımı ertele", "MinimumPilYuzdesi" => "Otomatik bakım için en az pil düzeyi", "GuvenliYenidenBaslat" => "Windows güncellemesi yeniden başlatma isterse otomatik yeniden başlatma başlat", "YenidenBaslatmaHemen" => "Boşta kalmayı beklemeden başlat (5 dakikalık iptal sayacı uygulanır)", "OlculuAgKontrolu" => "Windows ölçülü/roaming ağlarında Windows, sürücü, uygulama ve Defender indirmelerini durdur", "EkOlculuAglar" => "Hotspot/ölçülü Wi-Fi profil adları (noktalı virgülle ayırın)", "OlayTaramasi" => "Sistem olay günlüğünü tara (beklenmedik kapanma, mavi ekran, disk arızası)", "HaftalikAgirIsler" => "Haftada bir DISM bileşen deposu taraması ve derin temizliği yap",
        "TempEskiGun" => "Geçici dosyalar (Temp) kaç günden eskiyse silinsin", "DnsOnbellegiTemizle" => "DNS önbelleğini temizle (ipconfig /flushdns)", "StoreOnbellegiTemizle" => "Microsoft Store önbelleğini sıfırla (WSReset & LocalCache)", "TeslimOptimizasyonuTemizle" => "Teslim İyileştirme (Delivery Optimization) önbellek dosyalarını temizle", "TarayiciOnbellegiTemizle" => "Kurulu Chrome, Edge, Brave, Opera ve Firefox tarayıcılarının önbelleğini temizle (tarayıcı kapalıysa)", "KucukResimOnbellegiTemizle" => "Windows küçük resim ve simge önbelleklerini temizle (ilk açılışta yeniden oluşturulur)", "DirectXShaderOnbellegiTemizle" => "DirectX shader önbelleğini temizle (oyunların ilk açılışı uzayabilir)", "EkUygulamaOnbellegiTemizle" => "Kullanıcı profillerindeki uygulama önbelleklerini ve günlüklerini tara, temizle (çalıştığı algılanan uygulamalar atlanır)", "WindowsGunlukleriniTemizle" => "Eski Windows CBS/DISM bakım günlüklerini temizle (sorun incelemesi için varsayılan kapalı)",
        "SonKullanilanlariTemizle" => "Windows Son Kullanılanlar listesini temizle", "PanoGecmisiniTemizle" => "Windows pano içeriğini temizle", "TarayiciGecmisiniTemizle" => "Chrome, Edge ve Brave geçmişini temizle (tarayıcı kapalıysa; oturum/parolalar silinmez)", "TarayiciOturumlariniTemizle" => "Chrome, Edge ve Brave oturum/sekme geri yükleme verilerini temizle (son oturumdaki sekmeler geri alınamaz)",
        "IndirilenlerGun" => "İndirilenler klasöründeki dosyalar kaç günden eskiyse silinsin (0 = kapalı)", "IndirilenlerGeriDonusumeGonder" => "İndirilenler klasöründeki eski dosyaları kalıcı silmek yerine Geri Dönüşüm Kutusu'na gönder", "GeriDonusumGun" => "Geri Dönüşüm Kutusu'nda kaç günden eski öğeler kalıcı silinsin (0 = dokunma)",
        "WindowsGuncelle" => "Windows Güncellemeleri", "SurucuGuncelle" => "Sürücü Güncellemeleri (Windows Update)", "EskiBilesenleriTemizle" => "Eski Windows bileşenlerini temizle (DISM /StartComponentCleanup - Yer açar)", "ResetBase" => "ResetBase: ağır bakımda çalıştır (eski Windows güncellemeleri kaldırılamaz)",
        "UygulamalariOtomatikGuncelle" => "Uygulamaları otomatik güncelle", "MicrosoftUygulamalari" => "Microsoft ve Store uygulamalarını da güncelle", "AcikUygulamalariKapat" => "Güncellenecek uygulama açıksa kapat", "ZorlaKapat" => "Kapanmazsa zorla kapat", "GuncellemedenSonraYenidenAc" => "Güncellemeden sonra kapatılan uygulamayı yeniden aç", "GuncellemeSonrasiAcilanUygulamalariKapat" => "Güncelleme sonrası açılan uygulamaları kapat", "BilinmeyenSurumluleriDeGuncelle" => "Kurulu sürüm Unknown olsa da güncellemeyi dene", "UygulamaZamanAsimiDakika" => "Bir uygulama güncellemesi en fazla", "KapatilmayacakUygulamalar" => "Güncelleme sırasında kapatılmayacak paket kimlikleri (noktalı virgülle ayırın)", _ => key
    };

    private static string SettingUnit(string key) => key switch
    {
        "BostaDakika" => "dakika", "BakimAraligiSaat" => "saat beklesin", "CpuEsigiYuzde" or "MinimumPilYuzdesi" => "%", "AgEsigiKBs" => "KB/sn", "TempEskiGun" or "IndirilenlerGun" or "GeriDonusumGun" or "GeriYuklemeAraligiGun" or "KullanilmayanUygulamaGun" => "gün", "UygulamaZamanAsimiDakika" => "dakika", _ => string.Empty
    };

    private static readonly IReadOnlyDictionary<string, (int Min, int Max)> NumericRanges = new Dictionary<string, (int, int)>(StringComparer.Ordinal)
    {
        ["BostaDakika"] = (1, 240), ["BakimAraligiSaat"] = (1, 720), ["CpuEsigiYuzde"] = (5, 100),
        ["AgEsigiKBs"] = (50, 100000), ["MinimumPilYuzdesi"] = (10, 60), ["TempEskiGun"] = (1, 365), ["UygulamaZamanAsimiDakika"] = (1, 120),
        ["GeriDonusumGun"] = (0, 365), ["IndirilenlerGun"] = (0, 3650), ["GeriYuklemeAraligiGun"] = (1, 90),
        ["KullanilmayanUygulamaGun"] = (0, 365)
    };

    private bool TryReadSettingsFromUi(out MaintenanceSettings settings)
    {
        settings = CloneSettings(_settings);
        foreach (var property in typeof(MaintenanceSettings).GetProperties())
        {
            if (!_settingEditors.TryGetValue(property.Name, out var editor)) continue;
            if (editor is CheckBox check) property.SetValue(settings, check.IsChecked == true);
            else if (editor is ComboBox combo) property.SetValue(settings, combo.SelectedValue?.ToString() ?? "kur");
            else if (editor is TextBox text)
            {
                if (property.PropertyType == typeof(int))
                {
                    var range = NumericRanges.GetValueOrDefault(property.Name, (Min: 0, Max: 1000000));
                    if (!int.TryParse(text.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var number) || number < range.Min || number > range.Max)
                    {
                        ShowValidationError($"'{SettingLabel(property.Name)}' için {range.Min:N0} ile {range.Max:N0} arasında tam sayı girin.");
                        return false;
                    }
                    property.SetValue(settings, number);
                }
                else if (property.PropertyType == typeof(List<string>))
                    property.SetValue(settings, text.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
                else if (property.PropertyType == typeof(string))
                    property.SetValue(settings, text.Text.Trim());
            }
        }
        if (LanguageCombo.SelectedValue is string language) settings.Language = language;
        return true;
    }

    private static MaintenanceSettings CloneSettings(MaintenanceSettings source)
    {
        var clone = JsonSerializer.Deserialize<MaintenanceSettings>(JsonSerializer.Serialize(source, SettingsStore.JsonOptions), SettingsStore.JsonOptions)!;
        clone.LastMaintenanceAt = source.LastMaintenanceAt;
        clone.LastHeavyMaintenanceAt = source.LastHeavyMaintenanceAt;
        return clone;
    }

    private async void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadSettingsFromUi(out var settings)) return;
        try
        {
            ApplyAppRowsToSettings(settings);
            _settings = settings;
            await _settingsStore.SaveAsync(_settings);
            if (_settingsStore.LastLoadWarning is not null && !_settingsStore.AcknowledgeSettingsReview())
            {
                ShowValidationError(T(_settingsStore.LastLoadWarning ?? "Ayar kurtarma uyarısı kaldırılamadı. Klasör izinlerini kontrol edin."));
                return;
            }
            ApplySettingsToUi();
            SettingsStatusText.Text = T("Ayarlar kaydedildi.");
            FooterText.Text = T("Ayarlar kaydedildi.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowValidationError(T("Ayarlar kaydedilemedi. Klasör izinlerini kontrol edin."));
        }
    }

    private void ShowValidationError(string message)
    {
        MaintenanceStatusText.Text = message;
        SettingsStatusText.Text = message;
        FooterText.Text = message;
    }

    private async void ResetDefaults_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, T("Tüm ayarları varsayılan fabrika ayarlarına döndürmek istiyor musunuz?"), T("Varsayılana Dön"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        _settings = new MaintenanceSettings();
        ApplySettingsToUi();
        ApplyLanguage();
        if (_appListLoaded)
        {
            var excluded = _settings.UygulamaHaricListesi.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var protectedApps = _settings.KapatilmayacakUygulamalar.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var row in _appRows) { row.Update = !excluded.Contains(row.Id); row.Close = !protectedApps.Contains(row.Id); }
        }
        try
        {
            ApplyAppRowsToSettings(_settings);
            await _settingsStore.SaveAsync(_settings);
            if (_settingsStore.LastLoadWarning is not null && !_settingsStore.AcknowledgeSettingsReview())
            {
                ShowValidationError(T(_settingsStore.LastLoadWarning ?? "Ayar kurtarma uyarısı kaldırılamadı. Klasör izinlerini kontrol edin."));
                return;
            }
            SettingsStatusText.Text = T("Varsayılan ayarlar uygulandı ve kaydedildi.");
            FooterText.Text = SettingsStatusText.Text;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowValidationError(T("Varsayılan ayarlar yüklendi ancak kaydedilemedi:") + " " + exception.Message);
        }
    }
}
