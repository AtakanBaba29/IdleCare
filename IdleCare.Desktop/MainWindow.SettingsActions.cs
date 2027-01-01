using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace IdleCare.Desktop;

// Reads, validates, saves, and resets the settings shown by MainWindow.Settings.cs.
public partial class MainWindow
{
    internal static string SettingLabel(string key) => key switch
    {
        "TrayIconStyle" => "Tepsi simgesi",
        "ArkaPlanOyunKaydiniKapat" => "Arka planda oyun videosu kaydını kapat",
        "XboxGameBarKapat" => "Xbox Game Bar’ı devre dışı bırak",
        "BostaDakika" => "Bilgisayar bu kadar dakika hareketsiz kalınca bakım başlasın", "BakimAraligiSaat" => "İki bakım arasında en az", "CpuEsigiYuzde" => "İşlemci (CPU) kullanımı bunun üstündeyse başlama (oyun, render vb.)", "AgEsigiKBs" => "Ağ trafiği bunun üstündeyse başlama (büyük indirme devam ediyorsa)",
        "OyunModuAcikTut" => "Windows Oyun Modu kapalıysa otomatik aç", "KullanilmayanUygulamalariTara" => "Uzun süredir kullanılmayan uygulama ve oyunları bulup kaldırmayı sor", "KullanilmayanUygulamaGun" => "Uygulama bu kadar gündür açılmadıysa aday göster (0 = tarama kapalı)", "Bildirim" => "Bakım tamamlanınca masaüstünde Windows bildirimi göster", "DusukPildeBakimiErtele" => "Pil düzeyi düşükken otomatik bakımı ertele", "MinimumPilYuzdesi" => "Otomatik bakım için en az pil düzeyi", "GuvenliYenidenBaslat" => "Windows güncellemesi yeniden başlatma isterse otomatik yeniden başlatma başlat", "YenidenBaslatmaHemen" => "Boşta kalmayı beklemeden başlat (5 dakikalık iptal sayacı uygulanır)", "OlculuAgKontrolu" => "Windows ölçülü/roaming ağlarında Windows, sürücü, uygulama ve Defender indirmelerini durdur", "EkOlculuAglar" => "Hotspot/ölçülü Wi-Fi profil adları (noktalı virgülle ayırın)", "OlayTaramasi" => "Sistem olay günlüğünü tara (beklenmedik kapanma, mavi ekran, disk arızası)", "HaftalikAgirIsler" => "Haftada bir DISM bileşen deposu taraması ve derin temizliği yap",
        "ClearTemporaryFiles" => "Geçici dosyaları ve çökme raporlarını temizle",
        "TempEskiGun" => "Geçici dosya ve günlük yaşı",
        "UygulamaHaricListesi" => "Güncellenmeyecek paket kimlikleri (noktalı virgülle ayırın)",
        "IndirilenlerGun" => "İndirilenler",
        "IndirilenlerGeriDonusumeGonder" => "Eski indirmeleri Geri Dönüşüm Kutusu’na taşı",
        "GeriDonusumGun" => "Geri Dönüşüm Kutusu",
        "DnsOnbellegiTemizle" => "DNS önbelleği",
        "StoreOnbellegiTemizle" => "Microsoft Store önbelleği",
        "TeslimOptimizasyonuTemizle" => "Windows Teslim İyileştirme dosyaları",
        "RamTemizle" => "Bakım sırasında RAM temizle",
        "RamCalisma" => "Çalışma kümeleri",
        "RamSistem" => "Sistem dosya önbelleği",
        "RamDosya" => "Değiştirilen dosyaları diske yaz",
        "RamDusuk" => "Bekleme listesi · yalnızca düşük öncelik",
        "RamBekleme" => "Bekleme listesi · tüm öncelikler",
        "RamSayfa" => "Değiştirilen bellek sayfalarını diske yaz",
        "RamKayit" => "Kayıt defteri önbelleği",
        "RamBirlestir" => "Aynı bellek sayfalarını birleştir",
        "KucukResimOnbellegiTemizle" => "Küçük resimler ve simgeler",
        "DirectXShaderOnbellegiTemizle" => "DirectX gölgelendirici önbelleği",
        "EkUygulamaOnbellegiTemizle" => "Uygulama önbellekleri ve günlükleri",
        "AkilliOnbellek" => "Akıllı önbellek temizliği",
        "WindowsGunlukleriniTemizle" => "Eski Windows bakım günlükleri (CBS ve DISM)",
        "SonKullanilanlariTemizle" => "Windows Son Kullanılanlar listesi",
        "PanoGecmisiniTemizle" => "Panodaki içerik",
        "TarayiciOnbellegiTemizle" => "Tarayıcı önbelleği",
        "TarayiciGecmisiniTemizle" => "Gezinme geçmişi",
        "TarayiciOturumlariniTemizle" => "Son oturumun sekme kayıtları",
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

    internal bool TryReadSettingsFromUi(out MaintenanceSettings settings)
    {
        settings = CloneSettings(_settings);
        foreach (var property in typeof(MaintenanceSettings).GetProperties())
        {
            if (!_settingEditors.TryGetValue(property.Name, out var editor)) continue;
            if (editor is CheckBox check) property.SetValue(settings, check.IsChecked == true);
            else if (editor is ComboBox combo && combo.SelectedValue is string selected) property.SetValue(settings, selected);
            else if (editor is TextBox text)
            {
                if (property.PropertyType == typeof(int))
                {
                    var range = NumericRanges.GetValueOrDefault(property.Name, (Min: 0, Max: 1000000));
                    if (!int.TryParse(text.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var number) || number < range.Min || number > range.Max)
                    {
                        if (!text.IsEnabled) continue;
                        RevealInvalidEditor(text);
                        string label = SettingLabel(property.Name);
                        ShowValidationError(() => string.Format(T("{0} için {1} ile {2} arasında tam sayı girin."), T(label), range.Min, range.Max));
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
        settings.ResetBase &= settings.EskiBilesenleriTemizle;
        settings.YenidenBaslatmaHemen &= settings.GuvenliYenidenBaslat;
        if (LanguageCombo.SelectedValue is string language) settings.Language = language;
        return TryReadBackupSettings(settings);
    }

    private void RevealInvalidEditor(TextBox editor)
    {
        for (DependencyObject? parent = editor; parent is not null; parent = LogicalTreeHelper.GetParent(parent))
        {
            if (parent is not TabItem tab) continue;
            MainTabs.SelectedItem = tab;
            break;
        }
        MainTabs.UpdateLayout();
        editor.BringIntoView();
        editor.Focus();
        editor.SelectAll();
    }

    private static MaintenanceSettings CloneSettings(MaintenanceSettings source)
    {
        var clone = JsonSerializer.Deserialize<MaintenanceSettings>(JsonSerializer.Serialize(source, SettingsStore.JsonOptions), SettingsStore.JsonOptions)!;
        clone.CopyMaintenanceTimes(source);
        clone.SavedLanguage = source.SavedLanguage;
        clone.SavedTrayIconStyle = source.SavedTrayIconStyle;
        clone.SavedGaming = source.SavedGaming;
        return clone;
    }

    private readonly Dictionary<string, string> _savedEditorValues = new();

    private void RememberSavedSettings(MaintenanceSettings settings)
    {
        foreach (var property in typeof(MaintenanceSettings).GetProperties())
        {
            if (!_settingEditors.ContainsKey(property.Name)) continue;
            var value = property.GetValue(settings);
            _savedEditorValues[property.Name] = value is List<string> list
                ? string.Join("; ", list)
                : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }
        RefreshSaveButton();
    }

    private long _settingsRevision;

    private void EditorChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _settingsRevision++;
        if (sender is CheckBox || _settingEditors.TryGetValue("IndirilenlerGun", out var days) && sender == days)
            ApplyDependencyRules();
        RefreshSaveButton();
    }

    private void RefreshSaveButton()
    {
        RefreshEditHints();
        SaveSettingsButton.IsEnabled = _settingsStore.LastLoadWarning is not null || HasUnsavedSettings();
    }

    private bool HasUnsavedSettings() =>
        BackupSettingsChanged() || _settingEditors.Any(pair => _savedEditorValues.TryGetValue(pair.Key, out var saved) &&
                saved != EditorValue(pair.Value));

    private static string EditorValue(FrameworkElement editor) => editor switch
    {
        CheckBox check => (check.IsChecked == true).ToString(),
        ComboBox combo => combo.SelectedValue as string ?? string.Empty,
        TextBox text => text.Text,
        _ => throw new InvalidOperationException()
    };

    private async Task SaveEditorSettingsAsync(MaintenanceSettings settings,
        IReadOnlyList<InstalledAppEntry>? versionChanges = null, bool resetVersions = false)
    {
        await _settingsStore.SaveAsync(settings, versionChanges, resetVersions);
        TrayBridge.NotifyIndicator(settingsChanged: true);
        var languageChanged = _settings.Language != settings.Language;
        _settings = settings;
        _settingsRevision++;
        _languageBeforeChange = null;
        ApplySettingsToUi();
        RememberSavedSettings(settings);
        if (languageChanged) ApplyLanguage();
    }

    private async void SaveSettings_Click(object sender, RoutedEventArgs e) => await TrySaveSettingsAsync();

    private async Task<bool> TrySaveSettingsAsync()
    {
        if (!TryReadSettingsFromUi(out var settings)) return false;
        try
        {
            await SaveEditorSettingsAsync(settings);
            if (_settingsStore.LastLoadWarning is not null && !_settingsStore.AcknowledgeSettingsReview())
            {
                var warning = _settingsStore.LastLoadWarning ?? "Ayar kurtarma uyarısı kaldırılamadı. Klasör izinlerini kontrol edin.";
                ShowValidationError(() => T(warning));
                return false;
            }
            RefreshSaveButton();
            SetStatus(FooterText, "Ayarlar kaydedildi.");
            return true;
        }
        catch (GamingSettingsException exception)
        {
            ShowValidationError(() => T(exception.Message));
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowValidationError(() => T("Ayarlar kaydedilemedi. Klasör izinlerini kontrol edin."));
            return false;
        }
    }

    private void ShowValidationError(Func<string> message)
    {
        SetStatus(MaintenanceStatusText, message);
        SetStatus(FooterText, message);
    }

    private async void ResetDefaults_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, T("Tüm ayarları varsayılan fabrika ayarlarına döndürmek istiyor musunuz?"), T("Tüm ayarları varsayılana döndür"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        try
        {
            var defaults = new MaintenanceSettings();
            await SaveEditorSettingsAsync(defaults, resetVersions: true);
            if (_settingsStore.LastLoadWarning is not null && !_settingsStore.AcknowledgeSettingsReview())
            {
                var warning = _settingsStore.LastLoadWarning ?? "Ayar kurtarma uyarısı kaldırılamadı. Klasör izinlerini kontrol edin.";
                ShowValidationError(() => T(warning));
                return;
            }
            RefreshSaveButton();
            SetStatus(FooterText, "Varsayılan ayarlar uygulandı ve kaydedildi.");
        }
        catch (GamingSettingsException exception)
        {
            ShowValidationError(() => T(exception.Message));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowValidationError(() => T("Varsayılan ayarlar kaydedilemedi:") + " " + exception.Message);
        }
    }
}
