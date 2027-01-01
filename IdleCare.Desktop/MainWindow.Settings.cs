using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace IdleCare.Desktop;

// Builds, localizes, and synchronizes the editable settings controls.
public partial class MainWindow
{
    private string? _languageBeforeChange;

    private void UndoLanguage_Click(object sender, RoutedEventArgs e)
    {
        if (_languageBeforeChange is not null) LanguageCombo.SelectedValue = _languageBeforeChange;
        LanguageCombo.Focus();
    }

    private async void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _updatingUi || LanguageCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string language) return;

        var previousLanguage = _settings.Language;
        try
        {
            await _settingsStore.SaveLanguageAsync(language);
            TrayBridge.NotifyIndicator(settingsChanged: true);
            _settingsRevision++;
            _languageBeforeChange ??= previousLanguage;
            if (language == _languageBeforeChange) _languageBeforeChange = null;
            _settings.Language = language;
            _settings.SavedLanguage = language;
            ApplyLanguage();
            if (MainTabs.SelectedItem == ApplicationsTab) RefreshStartupEntries();
            if (MainTabs.SelectedItem == CleanupHistoryTab) RefreshCleanupHistory();
        }
        catch (Exception exception)
        {
            _settings.Language = previousLanguage;
            _updatingUi = true;
            try { LanguageCombo.SelectedValue = previousLanguage; }
            finally { _updatingUi = false; }

            try { ApplyLanguage(); }
            catch { }

            SetStatus(FooterText, "Uygulama dili değiştirilemedi:", " " + exception.Message);
        }
    }

    private void ApplyLanguage()
    {
        var wasUpdating = _updatingUi;
        _updatingUi = true;
        try
        {
            LocalizeTree(this);
            RefreshBackupView();
            System.Windows.Automation.AutomationProperties.SetName(SectionPicker, T("Bölümler"));
            foreach (var (element, render) in _statusMessages.ToArray()) SetStatus(element, render);
            RenderDiskHealth();
            RenderVersion(_settings.Language);
        }
        finally
        {
            _updatingUi = wasUpdating;
        }

        RefreshSaveButton();
        RefreshMonitoring();
        RefreshMonitoringControls();
    }

    internal void RenderVersion(string language)
    {
        var version = IdleCareUpdates.Installed.ToString(3);
        VersionText.Text = string.Format(UiTranslations.Translate("Sürüm {0}", language), version);
        AboutLink.Inlines.Clear();
        AboutLink.Inlines.Add(new Run($"IdleCare {version} · {UiTranslations.Translate("Hakkında", language)}"));
    }

    private void LocalizeTree(DependencyObject root)
    {
        var pending = new Stack<DependencyObject>();
        var visited = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
        pending.Push(root);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!visited.Add(current) || ReferenceEquals(current, MonitorConsolePanel) || ReferenceEquals(current, AboutLink) || ReferenceEquals(current, VersionText) ||
                current is FrameworkElement status && _statusMessages.ContainsKey(status)) continue;

            LocalizeElement(current);
            if (current is TextBlock block && !block.Inlines.Any(inline => inline is Hyperlink)) continue;
            foreach (var child in GetLogicalChildren(current).Reverse()) pending.Push(child);
        }
    }

    private void LocalizeElement(DependencyObject element)
    {
        if (element is TextBlock block && !block.Inlines.Any(inline => inline is Hyperlink))
            block.Text = T(GetOriginal(block, block.Text));
        if (element is Run run) run.Text = T(GetOriginal(run, run.Text));
        if (element is ContentControl content && content.Content is string text && !System.Windows.Data.BindingOperations.IsDataBound(content, ContentControl.ContentProperty))
            content.Content = T(GetOriginal(content, text));
        if (element is TabItem tab && tab.Header is string header)
            tab.Header = T(GetOriginal(tab, header));
        if (element is DataGrid grid) LocalizeDataGridHeaders(grid, _settings.Language);
    }

    internal void LocalizeDataGridHeaders(DataGrid grid, string language)
    {
        foreach (var column in grid.Columns)
        {
            if (column.Header is not string heading) continue;
            if (!_originalUiText.TryGetValue(column, out var original)) _originalUiText[column] = original = heading;
            column.Header = UiTranslations.Translate(original, language);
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

    internal void ApplySettingsToUi()
    {
        _updatingUi = true;
        try
        {
            LanguageCombo.SelectedValue = _settings.Language;
            ApplyBackupSettings(_settings);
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

    internal void BuildSettingsEditor()
    {
        ClearSettingsPanels();

        AddSection(GeneralSettingsPanel, "Tepsi simgesi", ["TrayIconStyle"]);
        AddSection(GeneralSettingsPanel, "Bildirimler", ["Bildirim"]);
        AddSection(GeneralSettingsPanel, "Otomatik bakım ne zaman başlasın?", ["BostaDakika", "BakimAraligiSaat", "CpuEsigiYuzde", "AgEsigiKBs", "DusukPildeBakimiErtele", "MinimumPilYuzdesi"]);

        BuildCleaningSettings();

        AddSection(SystemSettingsPanel, "Windows Update & Sürücüler", ["WindowsGuncelle", "SurucuGuncelle"]);
        AddSection(SystemSettingsPanel, "Güncelleme sonrası yeniden başlatma", ["GuvenliYenidenBaslat", "YenidenBaslatmaHemen"]);
        AddInfo(SystemSettingsPanel, string.Empty, "Yalnızca Windows güncellemesi yeniden başlatma gerektirdiğinde kullanılır.\nSayaç İzleme sekmesinden iptal edilebilir.");
        AddSection(SystemSettingsPanel, "Ölçülü ağda indirmeler", ["OlculuAgKontrolu", "EkOlculuAglar"]);
        NetworkOptions.Bind(SystemSettingsPanel, SystemSettingsPanel.Children[SystemSettingsPanel.Children.Count - 1]);
        AddInfo(SystemSettingsPanel, "Sistem Geri Yükleme Noktası", "Son 5 doğrulanmış IdleCare noktası saklanır. Kendi oluşturduğunuz noktalar ve kaynağı doğrulanamayan eski noktalar korunur." + "\n" + BackupCoordinator.RestoreNote);
        AddSection(SystemSettingsPanel, "Windows Bileşen Deposu (DISM)", ["HaftalikAgirIsler", "EskiBilesenleriTemizle", "ResetBase"]);
        AddInfo(SystemSettingsPanel, string.Empty, "ResetBase açılırsa el ile başlatılan ve haftalık ağır bakımda çalışır. Eski Windows güncellemeleri geri alınamaz hale gelir.");

        BuildGamingSettings();
        SystemSettingsPanel.Children.Add(PrivacyCard(new WindowsDiagTrack().Inspect));
        AddSection(SystemSettingsPanel, "Diğer sistem ayarları", ["OlayTaramasi"]);
        AddSection(UnusedApplicationsPanel, "Kullanılmayan uygulamalar", ["KullanilmayanUygulamalariTara", "KullanilmayanUygulamaGun"]);

        foreach (var name in ApplicationOptionNames)
            AddEditorWithUndo(ApplicationsOptionsPanel, name, NewSettingCheck(name));

        AddInfo(ApplicationsBehaviorInfoPanel, string.Empty,
            "Güncelleme öncesinde açık olan uygulamalar yeniden açılır; önceden kapalı olanlar kapalı tutulur.");
        ApplicationsAdvancedSettingsPanel.Children.Add(CreateSectionHeading("Gelişmiş seçenekler", 8));
        AddApplicationAdvancedSettings();
        ApplyDependencyRules();
        foreach (var editor in _settingEditors.Values)
        {
            switch (editor)
            {
                case CheckBox check:
                    check.Checked += EditorChanged;
                    check.Unchecked += EditorChanged;
                    break;
                case ComboBox combo: combo.SelectionChanged += EditorChanged; break;
                case TextBox box: box.TextChanged += EditorChanged; break;
            }
        }
    }

    private void ClearSettingsPanels()
    {
        GeneralSettingsPanel.Children.Clear();
        CleaningSettingsPanel.Children.Clear();
        SystemSettingsPanel.Children.Clear();
        UnusedApplicationsPanel.Children.Clear();
        ApplicationsOptionsPanel.Children.Clear();
        ApplicationsBehaviorInfoPanel.Children.Clear();
        ApplicationsAdvancedSettingsPanel.Children.Clear();
        _settingEditors.Clear();
        _editHints.Clear();
    }

    private void AddApplicationAdvancedSettings()
    {
        const string timeout = "UygulamaZamanAsimiDakika";
        AddEditorWithUndo(ApplicationsAdvancedSettingsPanel, timeout, CreateNumericSetting(timeout));
        AddListSetting(ApplicationsAdvancedSettingsPanel, "UygulamaHaricListesi");
        AddListSetting(ApplicationsAdvancedSettingsPanel, "KapatilmayacakUygulamalar");
    }

    internal void BuildGamingSettings() =>
        AddSection(SystemSettingsPanel, "Oyun ve kayıt", ["OyunModuAcikTut", "ArkaPlanOyunKaydiniKapat", "XboxGameBarKapat"],
            "Game Bar seçeneği kumandayla açmayı ve elle oyun kaydını da kapatır. Bazı Windows sürümlerinde Win + G çalışmaya devam edebilir. Değişiklikler kaydedildiğinde uygulanır.");

    private void AddSection(Panel host, string title, string[] fields, string? note = null)
    {
        var panel = new StackPanel();
        Grid.SetIsSharedSizeScope(panel, true);
        if (!string.IsNullOrWhiteSpace(title))
            panel.Children.Add(CreateSectionHeading(title, 12));

        foreach (var name in fields)
        {
            var property = typeof(MaintenanceSettings).GetProperty(name)!;
            if (property.PropertyType == typeof(bool))
                AddEditorWithUndo(panel, name, NewSettingCheck(name));
            else if (name is "WindowsGuncelle" or "SurucuGuncelle")
                AddEditorWithUndo(panel, name, CreateUpdateModeSetting(name));
            else if (name == nameof(MaintenanceSettings.TrayIconStyle))
            {
                AddEditorWithUndo(panel, name, CreateTrayStyleSetting(name));
                System.Windows.Automation.AutomationProperties.SetLabeledBy(TrayStylePicker, panel.Children[0]);
            }
            else if (property.PropertyType == typeof(int))
                AddEditorWithUndo(panel, name, CreateNumericSetting(name));
            else if (name == "EkOlculuAglar")
                AddListSetting(panel, name);
        }

        if (note != null)
            panel.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 2, 6, 6),
                Foreground = new SolidColorBrush(Color.FromRgb(78, 96, 120)), LineHeight = 20 });
        host.Children.Add(CreateCard(panel, Brushes.White, Color.FromRgb(228, 234, 242), 12, new Thickness(18, 16, 18, 10)));
    }

    internal ComboBox TrayStylePicker => (ComboBox)_settingEditors[nameof(MaintenanceSettings.TrayIconStyle)];

    private FrameworkElement CreateTrayStyleSetting(string name)
    {
        var section = new StackPanel();
        var row = new WrapPanel { Margin = new Thickness(6, 0, 0, 4) };
        var combo = new ComboBox { Width = 205, Height = 36, SelectedValuePath = "Tag", Margin = new Thickness(0, 2, 16, 2) };
        foreach (var (key, label) in new[] { ("tile", "Mavi karo"), ("ring", "Zaman halkası"),
            ("digits", "Yalın rakam"), ("classic", "Klasik") })
            combo.Items.Add(new ComboBoxItem { Tag = key, Content = label });
        var examples = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(combo);
        row.Children.Add(examples);
        section.Children.Add(row);
        static TextBlock Hint(string text) => new()
        {
            Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 2, 6, 6),
            Foreground = new SolidColorBrush(Color.FromRgb(78, 96, 120)), LineHeight = 20
        };
        var liveHint = Hint("Mavi, sonraki bakıma kalan süreyi gösterir. Yeşil, bakımın tahmini kalan süresidir. İzleme kapalıyken kırmızı çarpı görünür.");
        var classicHint = Hint("Klasik simge her zaman IdleCare logosunu gösterir.");
        section.Children.Add(liveHint);
        section.Children.Add(classicHint);
        _settingEditors[name] = combo;
        combo.SelectionChanged += (_, _) =>
        {
            examples.Children.Clear();
            if (combo.SelectedValue is not string style) return;
            liveHint.Visibility = style == "classic" ? Visibility.Collapsed : Visibility.Visible;
            classicHint.Visibility = style == "classic" ? Visibility.Visible : Visibility.Collapsed;
            foreach (var glyph in new[] { "1H", "56", "8", "X" })
            {
                ImageSource preview = Icon;
                if (style != "classic")
                {
                    var pixels = TrayIconRenderer.Render(style, glyph, glyph == "8", 48, light: true);
                    preview = System.Windows.Media.Imaging.BitmapSource.Create(48, 48, 96, 96, PixelFormats.Bgra32, null, pixels, 48 * 4);
                }
                examples.Children.Add(new Image { Source = preview, Width = 24, Height = 24, Margin = new Thickness(4) });
                if (style == "classic") break;
            }
        };
        return section;
    }

    private Grid CreateUpdateModeSetting(string name)
    {
        var row = NewSettingRow(SettingLabel(name), 240);
        var combo = new ComboBox { MaxWidth = 230, Height = 32, HorizontalAlignment = HorizontalAlignment.Stretch, SelectedValuePath = "Tag" };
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

    private void AddListSetting(Panel host, string name)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = SettingLabel(name), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 5, 0, 3) });
        var box = new TextBox { Height = 32, Margin = new Thickness(6, 0, 0, 8) };
        panel.Children.Add(box);
        _settingEditors[name] = box;
        AddEditorWithUndo(host, name, panel);
    }

    private static Grid NewSettingRow(string label, double valueColumnWidth = 84)
    {
        var row = new Grid { Margin = new Thickness(6, 4, 0, 7), MinHeight = 34 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = valueColumnWidth > 100 ? new GridLength(1.2, GridUnitType.Star) : new GridLength(valueColumnWidth), MaxWidth = valueColumnWidth });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "SettingUnit" });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.FindResource("InkBrush") });
        return row;
    }

    private CheckBox NewSettingCheck(string name)
    {
        var check = new CheckBox { Content = SettingLabel(name), Margin = new Thickness(6, 5, 0, 8), MinHeight = 24 };
        _settingEditors[name] = check;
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
            FontSize = 17,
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

    private bool _hasSystemBattery;

    private void ApplyBatteryAvailability(bool? present)
    {
        if (present.HasValue) _hasSystemBattery = present.Value;
        var visibility = _hasSystemBattery ? Visibility.Visible : Visibility.Collapsed;
        if (_settingEditors.TryGetValue("DusukPildeBakimiErtele", out var check)) check.Visibility = visibility;
        if (_settingEditors.TryGetValue("MinimumPilYuzdesi", out var percentage) && percentage.Parent is Grid row)
            row.Visibility = visibility;
        if (_batterySection is not null) _batterySection.Visibility = visibility;
        ApplyDependencyRules();
    }

    private void SetInputEnabled(string name, bool enabled)
    {
        if (_settingEditors.TryGetValue(name, out var editor) && editor.Parent is Panel row)
        {
            row.IsEnabled = enabled;
            row.Opacity = enabled ? 1 : 0.6;
        }
    }

    private void ApplyDependencyRules()
    {
        SetDependentCheckBox("YenidenBaslatmaHemen", "GuvenliYenidenBaslat");
        SetDependentCheckBox("ResetBase", "EskiBilesenleriTemizle");

        SetInputEnabled("TempEskiGun", GetCheckBoxValue("ClearTemporaryFiles") || GetCheckBoxValue("WindowsGunlukleriniTemizle"));
        foreach (var option in MemoryCleanup.Options)
            SetCheckBoxEnabled(option, GetCheckBoxValue("RamTemizle") && (option != "RamDusuk" || !GetCheckBoxValue("RamBekleme")));
        SetCheckBoxEnabled("HaftalikAgirIsler", GetCheckBoxValue("EskiBilesenleriTemizle"));
        var closeApps = GetCheckBoxValue("AcikUygulamalariKapat");
        SetCheckBoxEnabled("ZorlaKapat", closeApps);
        SetInputEnabled("KapatilmayacakUygulamalar", closeApps);
        SetInputEnabled("MinimumPilYuzdesi", _hasSystemBattery && GetCheckBoxValue("DusukPildeBakimiErtele"));
        SetInputEnabled("KullanilmayanUygulamaGun", GetCheckBoxValue("KullanilmayanUygulamalariTara"));
        SetInputEnabled("EkOlculuAglar", GetCheckBoxValue("OlculuAgKontrolu"));
        if (_settingEditors.TryGetValue("IndirilenlerGun", out var editor) && editor is TextBox days)
            SetCheckBoxEnabled("IndirilenlerGeriDonusumeGonder", int.TryParse(days.Text, out var count) && count > 0);
    }

    private void SetDependentCheckBox(string dependentName, string controllerName)
    {
        var isEnabled = GetCheckBoxValue(controllerName);
        if (!_settingEditors.TryGetValue(dependentName, out var editor) || editor is not CheckBox check) return;

        check.IsEnabled = isEnabled;
    }

    private bool GetCheckBoxValue(string name) =>
        _settingEditors.TryGetValue(name, out var editor) && editor is CheckBox check && check.IsChecked == true;

    private void SetCheckBoxEnabled(string name, bool isEnabled)
    {
        if (_settingEditors.TryGetValue(name, out var editor) && editor is CheckBox check)
            check.IsEnabled = isEnabled;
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
