using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace IdleCare.Desktop;

// Builds, localizes, and synchronizes the editable settings controls.
public partial class MainWindow
{
    private async void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _updatingUi || LanguageCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string language) return;

        var previousLanguage = _settings.Language;
        try
        {
            if (!TryReadSettingsFromUi(out var latest))
            {
                _updatingUi = true;
                try { LanguageCombo.SelectedValue = previousLanguage; }
                finally { _updatingUi = false; }
                return;
            }
            ApplyAppRowsToSettings(latest);
            _settings = latest;

            _settings.Language = language;
            ApplyLanguage();
            await _settingsStore.SaveAsync(_settings);
        }
        catch (Exception exception)
        {
            _settings.Language = previousLanguage;
            _updatingUi = true;
            try { LanguageCombo.SelectedValue = previousLanguage; }
            finally { _updatingUi = false; }

            try { ApplyLanguage(); }
            catch { }

            FooterText.Text = UiTranslations.Translate("Uygulama dili değiştirilemedi:", previousLanguage) + " " + exception.Message;
        }
    }

    private void ApplyLanguage()
    {
        var wasUpdating = _updatingUi;
        _updatingUi = true;
        try
        {
            DashboardTab.Header = "🚀 Genel";
            MonitoringTab.Header = "📊 İzleme";
            MaintenanceTab.Header = "🧹 Temizlik";
            SettingsTab.Header = "⚙️ Sistem & Güncellemeler";
            ApplicationsTab.Header = "📦 Uygulamalar";
            UpdateHistoryTab.Header = "🕘 Güncelleme Geçmişi";
            HealthHistoryTab.Header = "📈 Sağlık Geçmişi (Beta)";

            LocalizeTree(this);
            AboutLink.Inlines.Clear();
            AboutLink.Inlines.Add(new Run(T("IdleCare 4.2.8 · Hakkında")));
        }
        finally
        {
            _updatingUi = wasUpdating;
        }

        RefreshMonitoring();
        if (MainTabs.SelectedItem == UpdateHistoryTab) RefreshUpdateHistory();
    }

    private void LocalizeTree(DependencyObject root)
    {
        var pending = new Stack<DependencyObject>();
        var visited = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
        pending.Push(root);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!visited.Add(current) || ReferenceEquals(current, MonitorConsolePanel)) continue;

            LocalizeElement(current);
            foreach (var child in GetLogicalChildren(current).Reverse()) pending.Push(child);
        }
    }

    private void LocalizeElement(DependencyObject element)
    {
        if (element is TextBlock block && !block.Inlines.Any(inline => inline is Hyperlink))
            block.Text = T(GetOriginal(block, block.Text));
        if (element is Run run) run.Text = T(GetOriginal(run, run.Text));
        if (element is ContentControl content && content.Content is string text)
            content.Content = T(GetOriginal(content, text));
        if (element is TabItem tab && tab.Header is string header)
            tab.Header = T(GetOriginal(tab, header));
        if (element is DataGrid grid) LocalizeDataGridHeaders(grid);
    }

    private void LocalizeDataGridHeaders(DataGrid grid)
    {
        foreach (var column in grid.Columns)
        {
            if (column.Header is not string heading) continue;
            if (!_originalUiText.TryGetValue(column, out var original)) _originalUiText[column] = original = heading;
            column.Header = T(original);
        }
    }

    private static IEnumerable<DependencyObject> GetLogicalChildren(DependencyObject root)
    {
        try
        {
            return LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().ToArray();
        }
        catch
        {
            return [];
        }
    }

    private string GetOriginal(DependencyObject element, string value)
    {
        if (!_originalUiText.TryGetValue(element, out var original)) _originalUiText[element] = original = value;
        return original;
    }

    private void ApplySettingsToUi()
    {
        _updatingUi = true;
        try
        {
            LanguageCombo.SelectedValue = _settings.Language;
            foreach (var property in typeof(MaintenanceSettings).GetProperties())
            {
                if (!_settingEditors.TryGetValue(property.Name, out var editor)) continue;

                var value = property.GetValue(_settings);
                switch (editor)
                {
                    case CheckBox check:
                        check.IsChecked = value is true;
                        break;
                    case ComboBox combo:
                        combo.SelectedValue = value?.ToString();
                        break;
                    case TextBox text:
                        text.Text = value is List<string> items
                            ? string.Join("; ", items)
                            : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                        break;
                }
            }

            ApplyDependencyRules();
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private void BuildSettingsEditor()
    {
        ClearSettingsPanels();

        AddSection(GeneralSettingsPanel, "Zamanlama ve Başlama Koşulları", ["BostaDakika", "BakimAraligiSaat", "CpuEsigiYuzde", "AgEsigiKBs"]);
        AddSection(GeneralSettingsPanel, "Bildirim, Pil Koruması ve Tarama", ["OyunModuAcikTut", "KullanilmayanUygulamalariTara", "KullanilmayanUygulamaGun", "Bildirim", "DusukPildeBakimiErtele", "MinimumPilYuzdesi"]);
        AddSection(GeneralSettingsPanel, string.Empty, ["GuvenliYenidenBaslat", "YenidenBaslatmaHemen"]);
        AddInfo(GeneralSettingsPanel, string.Empty, "Yalnızca Windows güncellemesi yeniden başlatma gerektirdiğinde kullanılır.\nSayaç İzleme sekmesinden iptal edilebilir.");
        AddSection(GeneralSettingsPanel, string.Empty, ["OlculuAgKontrolu", "EkOlculuAglar", "OlayTaramasi", "HaftalikAgirIsler"]);

        AddSection(CleaningSettingsPanel, "Geçici Dosyalar ve Önbellekler", ["TempEskiGun", "DnsOnbellegiTemizle", "StoreOnbellegiTemizle", "TeslimOptimizasyonuTemizle", "TarayiciOnbellegiTemizle", "KucukResimOnbellegiTemizle", "DirectXShaderOnbellegiTemizle", "EkUygulamaOnbellegiTemizle", "WindowsGunlukleriniTemizle"]);
        AddSection(CleaningSettingsPanel, "Gizlilik ve Kullanım İzleri", ["SonKullanilanlariTemizle", "PanoGecmisiniTemizle", "TarayiciGecmisiniTemizle", "TarayiciOturumlariniTemizle"]);
        AddSection(CleaningSettingsPanel, "İndirilenler ve Geri Dönüşüm Kutusu", ["IndirilenlerGun", "IndirilenlerGeriDonusumeGonder", "GeriDonusumGun"]);

        AddSection(SystemSettingsPanel, "Windows Update & Sürücüler", ["WindowsGuncelle", "SurucuGuncelle"]);
        AddInfo(SystemSettingsPanel, "Sistem Geri Yükleme Noktası", "Sistem Koruması açık olmalı ve her bakım öncesi geri yükleme noktası oluşturulur. Yalnızca en eski IdleCare noktaları arasından son 5'i tutulur; Windows ve diğer uygulamaların noktaları silinmez.");
        AddSection(SystemSettingsPanel, "Windows Bileşen Deposu (DISM)", ["EskiBilesenleriTemizle", "ResetBase"]);
        AddInfo(SystemSettingsPanel, string.Empty, "ResetBase açılırsa el ile başlatılan ve haftalık ağır bakımda çalışır. Eski Windows güncellemeleri geri alınamaz hale gelir.");

        foreach (var name in ApplicationOptionNames)
            ApplicationsOptionsPanel.Children.Add(NewSettingCheck(name));

        AddInfo(ApplicationsOptionsPanel, string.Empty,
            "Güncelleme öncesinde açık olan uygulamalar yeniden açılır; önceden kapalı olanlar kapalı tutulur.");
        AddApplicationAdvancedSettings();
        ApplyDependencyRules();
    }

    private void ClearSettingsPanels()
    {
        GeneralSettingsPanel.Children.Clear();
        CleaningSettingsPanel.Children.Clear();
        SystemSettingsPanel.Children.Clear();
        ApplicationsOptionsPanel.Children.Clear();
        ApplicationsAdvancedSettingsPanel.Children.Clear();
        _settingEditors.Clear();
    }

    private void AddApplicationAdvancedSettings()
    {
        var timeoutRow = NewSettingRow(SettingLabel("UygulamaZamanAsimiDakika"), 84);
        var timeoutInput = new TextBox { MinHeight = 32, MaxHeight = 32, VerticalContentAlignment = VerticalAlignment.Center };
        Grid.SetColumn(timeoutInput, 1);
        timeoutRow.Children.Add(timeoutInput);

        var timeoutUnit = new TextBlock
        {
            Text = "dakika",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        Grid.SetColumn(timeoutUnit, 2);
        timeoutRow.Children.Add(timeoutUnit);
        _settingEditors["UygulamaZamanAsimiDakika"] = timeoutInput;
        ApplicationsAdvancedSettingsPanel.Children.Add(timeoutRow);

        var protectedLabel = new TextBlock
        {
            Text = SettingLabel("KapatilmayacakUygulamalar"),
            Margin = new Thickness(6, 5, 0, 3)
        };
        ApplicationsAdvancedSettingsPanel.Children.Add(protectedLabel);

        var protectedInput = new TextBox { Height = 32, Margin = new Thickness(6, 0, 8, 8), MinWidth = 300 };
        protectedInput.TextChanged += ProtectedApps_TextChanged;
        _settingEditors["KapatilmayacakUygulamalar"] = protectedInput;
        ApplicationsAdvancedSettingsPanel.Children.Add(protectedInput);
    }

    private void AddSection(Panel host, string title, string[] fields)
    {
        var panel = new StackPanel();
        if (!string.IsNullOrWhiteSpace(title))
            panel.Children.Add(CreateSectionHeading(title, 12));

        foreach (var name in fields)
        {
            var property = typeof(MaintenanceSettings).GetProperty(name)!;
            if (property.PropertyType == typeof(bool))
                panel.Children.Add(NewSettingCheck(name));
            else if (name is "WindowsGuncelle" or "SurucuGuncelle")
                panel.Children.Add(CreateUpdateModeSetting(name));
            else if (property.PropertyType == typeof(int))
                panel.Children.Add(CreateNumericSetting(name));
            else if (name == "EkOlculuAglar")
                AddMeteredNetworkSetting(panel, name);
        }

        host.Children.Add(CreateCard(panel, Brushes.White, Color.FromRgb(228, 234, 242), 12, new Thickness(18, 16, 18, 10)));
    }

    private Grid CreateUpdateModeSetting(string name)
    {
        var row = NewSettingRow(SettingLabel(name), 240);
        var combo = new ComboBox { Width = 230, Height = 32, HorizontalAlignment = HorizontalAlignment.Left, SelectedValuePath = "Tag" };
        combo.Items.Add(new ComboBoxItem { Content = "Otomatik İndir ve Kur", Tag = "kur" });
        combo.Items.Add(new ComboBoxItem { Content = "Sadece Listele", Tag = "listele" });
        combo.Items.Add(new ComboBoxItem { Content = "Kapalı", Tag = "kapali" });
        Grid.SetColumn(combo, 1);
        row.Children.Add(combo);
        _settingEditors[name] = combo;
        return row;
    }

    private Grid CreateNumericSetting(string name)
    {
        var row = NewSettingRow(SettingLabel(name));
        var text = new TextBox { MinHeight = 32, MaxHeight = 32, VerticalContentAlignment = VerticalAlignment.Center };
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        var unit = new TextBlock { Text = SettingUnit(name), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(unit, 2);
        row.Children.Add(unit);
        _settingEditors[name] = text;
        return row;
    }

    private void AddMeteredNetworkSetting(Panel panel, string name)
    {
        panel.Children.Add(new TextBlock { Text = SettingLabel(name), Margin = new Thickness(6, 5, 0, 3) });
        var box = new TextBox { Height = 32, Margin = new Thickness(6, 0, 0, 8) };
        panel.Children.Add(box);
        _settingEditors[name] = box;
    }

    private static Grid NewSettingRow(string label, double valueColumnWidth = 84)
    {
        var row = new Grid { Margin = new Thickness(6, 4, 0, 7), MinHeight = 34 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120 });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(valueColumnWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Black });
        return row;
    }

    private CheckBox NewSettingCheck(string name)
    {
        var check = new CheckBox { Content = SettingLabel(name), Margin = new Thickness(6, 5, 0, 8), MinHeight = 24 };
        _settingEditors[name] = check;
        if (name is "GuvenliYenidenBaslat" or "EskiBilesenleriTemizle")
        {
            check.Checked += (_, _) => ApplyDependencyRules();
            check.Unchecked += (_, _) => ApplyDependencyRules();
        }
        return check;
    }

    private void AddInfo(Panel host, string heading, string text)
    {
        var panel = new StackPanel();
        if (!string.IsNullOrWhiteSpace(heading))
            panel.Children.Add(CreateSectionHeading(heading, 8));
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(78, 96, 120)), LineHeight = 20 });
        host.Children.Add(CreateCard(panel, new SolidColorBrush(Color.FromRgb(247, 250, 255)), Color.FromRgb(224, 234, 247), 10, new Thickness(16)));
    }

    private static TextBlock CreateSectionHeading(string text, double bottomMargin) =>
        new()
        {
            Text = text,
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(34, 76, 129)),
            Margin = new Thickness(0, 0, 0, bottomMargin)
        };

    private static Border CreateCard(UIElement content, Brush background, Color borderColor, double cornerRadius, Thickness padding) =>
        new()
        {
            Background = background,
            BorderBrush = new SolidColorBrush(borderColor),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(cornerRadius),
            Padding = padding,
            Margin = new Thickness(0, 0, 0, 12),
            Child = content
        };

    private void ApplyDependencyRules()
    {
        SetDependentCheckBox("YenidenBaslatmaHemen", "GuvenliYenidenBaslat");
        SetDependentCheckBox("ResetBase", "EskiBilesenleriTemizle");

        var closeApps = GetCheckBoxValue("AcikUygulamalariKapat");
        SetCheckBoxEnabled("ZorlaKapat", closeApps);
    }

    private void SetDependentCheckBox(string dependentName, string controllerName)
    {
        var isEnabled = GetCheckBoxValue(controllerName);
        if (!_settingEditors.TryGetValue(dependentName, out var editor) || editor is not CheckBox check) return;

        check.IsEnabled = isEnabled;
        if (!isEnabled) check.IsChecked = false;
    }

    private bool GetCheckBoxValue(string name) =>
        _settingEditors.TryGetValue(name, out var editor) && editor is CheckBox check && check.IsChecked == true;

    private void SetCheckBoxEnabled(string name, bool isEnabled)
    {
        if (_settingEditors.TryGetValue(name, out var editor) && editor is CheckBox check)
            check.IsEnabled = isEnabled;
    }

    private void ProtectedApps_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingUi || !_appListLoaded) return;
        if (!_settingEditors.TryGetValue("KapatilmayacakUygulamalar", out var editor) || editor is not TextBox input) return;

        var protectedIds = input.Text
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var row in _appRows) row.Close = !protectedIds.Contains(row.Id);
    }

    private static readonly string[] ApplicationOptionNames =
    [
        "UygulamalariOtomatikGuncelle",
        "MicrosoftUygulamalari",
        "AcikUygulamalariKapat",
        "ZorlaKapat",
        "BilinmeyenSurumluleriDeGuncelle"
    ];
}
