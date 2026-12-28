using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace IdleCare.Desktop;

public partial class MainWindow
{
    private readonly ObservableCollection<MaintenanceHistoryEntry> _cleanupHistory = [];
    private readonly ObservableCollection<StartupEntry> _startupEntries = [];
    private DataGrid? _historyGrid;
    private TextBox? _historyDetails;
    private readonly TextBlock _monthReport = new() { TextWrapping = TextWrapping.Wrap, LineHeight = 22, FontSize = 14 };
    private DataGrid? _startupGrid;
    private DataGrid? _diskGrid;
    private TextBlock? _diskStatus;
    private TextBlock? _startupStatus;
    private WrapPanel? _diskButtons;
    private Button? _openBatteryReport;
    private Border? _batterySection;
    private TextBlock? _batteryStatus, _batteryPercent;
    private TextBox? _networkStatus;
    private WrapPanel? _repairActions;
    private TextBox? _repairStatus;
    private CancellationTokenSource? _connectionCheck;
    private string? _batteryReportPath;
    private IReadOnlyList<DiskHealthEntry>? _diskRows;
    private readonly Dictionary<FrameworkElement, Func<string>> _statusMessages = [];

    private void SetStatus(FrameworkElement element, string source, string suffix = "") =>
        SetStatus(element, () => T(source) + suffix);

    private void SetStatus(FrameworkElement element, Func<string> render)
    {
        _statusMessages[element] = render;
        if (element is TextBlock block) block.Text = render();
        else if (element is TextBox box) box.Text = render();
        else if (element is Button button) button.Content = render();
    }

    private void RenderDiskHealth()
    {
        if (_diskRows is not null && _diskGrid is not null)
        {
            _diskGrid.Visibility = _diskRows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            _diskGrid.ItemsSource = _diskRows.Select(row => row with
            {
                Name = row.Name == "Bilinmeyen sürücü" ? T(row.Name) : row.Name,
                Media = LocalizeDiskValue(row.Media), Health = LocalizeDiskValue(row.Health),
                Temperature = T(row.Temperature), Wear = T(row.Wear), Errors = T(row.Errors)
            }).ToArray();
        }
    }


    private void BuildFeaturePanels()
    {
        BuildDiagnosticsPanel();
        BuildStartupPanel();
        BuildCleanupHistoryPanel();
    }

    internal void BuildDiagnosticsPanel()
    {
        DiagnosticsPanel.Children.Clear();
        DiagnosticsPanel.Children.Add(new TextBlock { Text = "Sistem Tanılama", FontSize = 21, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(27, 53, 84)), Margin = new Thickness(2, 0, 0, 8) });
        var diskButtons = _diskButtons = new WrapPanel();
        diskButtons.Children.Add(CreateButton("Sürücü Sağlığını Tara", DiskHealth_Click, 190));
        _diskGrid = CreateGrid(("Sürücü", nameof(DiskHealthEntry.Name), 1.5), ("Tür", nameof(DiskHealthEntry.Media), 85), ("Durum", nameof(DiskHealthEntry.Health), 90), ("Sıcaklık", nameof(DiskHealthEntry.Temperature), 118), ("Yıpranma", nameof(DiskHealthEntry.Wear), 85), ("Hatalar", nameof(DiskHealthEntry.Errors), 1.4), ("Kapasite", nameof(DiskHealthEntry.Size), 105));
        _diskGrid.Visibility = Visibility.Collapsed;
        _diskStatus = new TextBlock
        {
            Text = "Tarama yönetici onayı ister. Yalnızca sürücünün bildirdiği ölçümler gösterilir.",
            Margin = new Thickness(2, 6, 2, 0), TextWrapping = TextWrapping.Wrap
        };
        _diskGrid.MaxHeight = 210;
        _diskGrid.MinHeight = 76;
        var diskPanel = new StackPanel();
        diskPanel.Children.Add(_diskGrid);
        diskPanel.Children.Add(_diskStatus);
        DiagnosticsPanel.Children.Add(CreateSection("SSD / HDD Sağlığı", diskButtons, diskPanel));

        var batteryButtons = new WrapPanel();
        batteryButtons.Children.Add(CreateButton("Pil Sağlığını Ölç", BatteryHealth_Click, 170));
        _openBatteryReport = CreateButton("Windows Pil Raporunu Aç", OpenBatteryReport_Click, 205);
        _openBatteryReport.IsEnabled = false;
        batteryButtons.Children.Add(_openBatteryReport);
        _batteryPercent = new TextBlock { Text = "—", VerticalAlignment = VerticalAlignment.Center,
            FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("AccentBrush"),
            Margin = new Thickness(12, 4, 4, 4) };
        batteryButtons.Children.Add(_batteryPercent);
        _batteryStatus = new TextBlock { Text = "Yalnızca pili bulunan ve Windows ölçüm verisi sağlayan cihazlarda görünür.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8, 4, 2), Foreground = new SolidColorBrush(Color.FromRgb(59, 77, 101)) };
        _batterySection = CreateSection("Pil Sağlığı", batteryButtons, _batteryStatus);
        DiagnosticsPanel.Children.Add(_batterySection);

        var networkButtons = new WrapPanel();
        networkButtons.Children.Add(CreateButton("İnternet ve WinGet Kaynaklarını Sına", NetworkCheck_Click, 250));
        _networkStatus = new TextBox
        {
            MaxHeight = 150, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(2, 8, 2, 2),
            Padding = new Thickness(8), BorderBrush = new SolidColorBrush(Color.FromRgb(220, 229, 240)),
            Background = new SolidColorBrush(Color.FromRgb(248, 250, 253))
        };
        DiagnosticsPanel.Children.Add(CreateSection("Güncelleme Bağlantısı", networkButtons, _networkStatus));

        DiagnosticsPanel.Children.Add(CreateRecoverySection(
            () => _maintenanceRunning || HasElevatedMaintenanceWorker || _maintenanceDialogActive ||
                MonitorStatusReader.IsMaintenanceRunning() || MonitorStatusReader.IsRestartPending(),
            Process.Start));

        var tools = _repairActions = new WrapPanel();
        tools.Children.Add(CreateButton("Windows Bellek Tanılama", RamRepair_Click, 170));
        tools.Children.Add(CreateButton("Sistem onarımı", Repair_Click, 150));
        tools.Children.Add(CreateButton("Defender Tam Tarama", DefenderScan_Click, 165));
        _repairStatus = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 185, Margin = new Thickness(2, 8, 2, 2), Padding = new Thickness(8),
            Visibility = Visibility.Collapsed
        };
        DiagnosticsPanel.Children.Add(CreateSection("Tanılama ve onarım araçları", tools, _repairStatus));
    }

    internal Border CreateRecoverySection(Func<bool> isBusy, Func<ProcessStartInfo, Process?> start,
        MaintenanceGate? gate = null)
    {
        var status = new TextBlock
        {
            Text = "Geri yükleme noktası seçmek için Sistemi Geri Yükle’yi, disk alanını ve korumayı denetlemek için Sistem Koruması’nı açın. Geri yüklemeyi onaylamadan önce çalışmalarınızı kaydedin.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 2, 0)
        };
        var actions = new WrapPanel();
        actions.Children.Add(CreateButton("Sistemi Geri Yükle", (_, _) =>
        {
            if (isBusy())
            {
                SetStatus(status, "Bakım veya yeniden başlatma tamamlandığında tekrar deneyin.");
                return;
            }
            OpenRecoveryTool(status, info => (gate ?? MaintenanceService.Gate).Run(() => start(info)), "rstrui.exe",
                "Geri yükleme noktasını Windows sihirbazında seçin. Onaylamadan önce çalışmalarınızı kaydedin.",
                "Sistem Geri Yükleme sihirbazı açılamadı.");
        }, 190));
        actions.Children.Add(CreateButton("Sistem Koruması’nı Aç", (_, _) =>
            OpenRecoveryTool(status, start, "SystemPropertiesProtection.exe",
                "Sistem Koruması penceresinde sistem sürücüsünün koruma durumunu ve ayrılan alanı kontrol edin.",
                "Sistem Koruması açılamadı."), 190));
        return CreateSection("Windows Sistem Geri Yükleme", actions, status);
    }

    private void BuildStartupPanel()
    {
        StartupPanel.Children.Clear();
        var startupButtons = new WrapPanel();
        startupButtons.Children.Add(CreateButton("Listeyi Yenile", StartupRefresh_Click, 130));
        var toggleStartup = CreateButton("Seçileni Aç / Kapat", StartupToggle_Click, 185);
        toggleStartup.IsEnabled = false;
        startupButtons.Children.Add(toggleStartup);
        startupButtons.Children.Add(CreateButton("Windows Başlangıç Ayarları", OpenStartupSettings_Click, 220));
        _startupGrid = CreateGrid(("Uygulama", nameof(StartupEntry.Name), 1.1), ("Kaynak", nameof(StartupEntry.Source), 180), ("Etkin", nameof(StartupEntry.DisplayState), 70), ("Komut / Konum", nameof(StartupEntry.Command), 2));
        _startupGrid.SelectionMode = DataGridSelectionMode.Single;
        _startupGrid.SelectionChanged += (_, _) => toggleStartup.IsEnabled = _startupGrid.SelectedItem is StartupEntry { CanChange: true };
        _startupStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var startupPanel = new StackPanel();
        _startupGrid.MaxHeight = 210;
        startupPanel.Children.Add(_startupGrid);
        startupPanel.Children.Add(_startupStatus);
        StartupPanel.Children.Add(CreateSection("Başlangıç Uygulamaları · yalnızca geçerli kullanıcı girdileri değiştirilebilir", startupButtons, startupPanel));
    }

    internal void BuildCleanupHistoryPanel()
    {
        CleanupHistoryPanel.Children.Clear();
        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        toolbar.Children.Add(new TextBlock { Text = "Temizlik Geçmişi", FontWeight = FontWeights.SemiBold, FontSize = 21, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("InkBrush"), Margin = new Thickness(0, 2, 14, 4) });
        toolbar.Children.Add(CreateButton("Yenile", (_, _) => RefreshCleanupHistory(), 84));
        toolbar.Children.Add(CreateButton("Kayıt Klasörünü Aç", OpenCleanupHistoryFolder_Click, 145));
        DockPanel.SetDock(toolbar, Dock.Top);
        CleanupHistoryPanel.Children.Add(toolbar);

        var card = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(231, 246, 242)),
            Padding = new Thickness(14, 8, 14, 8), CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 0, 10), Child = _monthReport
        };
        _monthReport.Foreground = new SolidColorBrush(Color.FromRgb(12, 81, 78));
        DockPanel.SetDock(card, Dock.Top);
        CleanupHistoryPanel.Children.Add(card);

        var records = new Grid();
        records.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
        records.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MaxHeight = 150 });
        _historyDetails = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 10, 0, 0), BorderBrush = new SolidColorBrush(Color.FromRgb(220, 229, 240)), Background = new SolidColorBrush(Color.FromRgb(248, 250, 253)) };
        Grid.SetRow(_historyDetails, 1);
        records.Children.Add(_historyDetails);
        _historyGrid = CreateGrid(("Tarih / Saat", nameof(MaintenanceHistoryEntry.DateDisplay), 1.25),
            ("Sonuç", nameof(MaintenanceHistoryEntry.Status), 1.65), ("Silinen dosya", nameof(MaintenanceHistoryEntry.DeletedFilesDisplay), 1),
            ("Silinen boyut", nameof(MaintenanceHistoryEntry.ReclaimedSpaceDisplay), 1),
            ("Net değişim", nameof(MaintenanceHistoryEntry.NetDisplay), 1),
            ("Atlanan dosya", nameof(MaintenanceHistoryEntry.SkippedFilesDisplay), 1));
        _historyGrid.Columns[1].MinWidth = 184;
        _historyGrid.Columns[4].MinWidth = 114;
        _historyDetails.Padding = new Thickness(10, 8, 10, 8);
        _historyGrid.SelectionChanged += (_, _) => ShowSelectedHistoryDetails();
        records.Children.Add(_historyGrid);
        CleanupHistoryPanel.Children.Add(records);
    }

    private static Border CreateSection(string title, UIElement actions, UIElement content, double height = double.NaN)
    {
        var body = new StackPanel();
        body.Children.Add(actions);
        if (content is DataGrid grid && !double.IsNaN(height)) grid.Height = height;
        body.Children.Add(content);
        return new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(228, 234, 242)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 10),
            Child = new StackPanel
            {
                Children = { new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(34, 76, 129)), Margin = new Thickness(2, 0, 2, 7) }, body }
            }
        };
    }

    private Button CreateButton(string label, RoutedEventHandler? click, double width)
    {
        var button = new Button { Content = label, MinWidth = width, MinHeight = 34, Margin = new Thickness(2, 2, 6, 4), Padding = new Thickness(8, 0, 8, 0) };
        if (click != null) button.Click += click;
        return button;
    }

    private DataGrid CreateGrid(params (string Header, string Property, double Width)[] columns)
    {
        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            SelectionMode = DataGridSelectionMode.Single,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(247, 249, 252)),
            Background = Brushes.White,
            BorderThickness = new Thickness(0),
            Margin = new Thickness(2, 4, 2, 2)
        };
        foreach (var column in columns)
        {
            var width = column.Width <= 4 ? new DataGridLength(column.Width, DataGridLengthUnitType.Star) : new DataGridLength(column.Width);
            var binding = new Binding(column.Property);
            if (column.Property == nameof(MaintenanceHistoryEntry.At)) binding.StringFormat = "g";
            var cell = new Style(typeof(TextBlock));
            cell.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
            cell.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(6, 0, 3, 0)));
            cell.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            cell.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, binding));
            grid.Columns.Add(new DataGridTextColumn { Header = column.Header, Binding = binding, Width = width, MinWidth = column.Width <= 4 ? 128 : 40, ElementStyle = cell });
        }
        return grid;
    }

    private async void DiskHealth_Click(object sender, RoutedEventArgs e)
    {
        if (_diskButtons?.IsEnabled != true) return;
        _diskButtons.IsEnabled = false;
        _diskRows = [];
        RenderDiskHealth();
        SetStatus(_diskStatus!, "Sürücü güvenilirlik bilgileri okunuyor…");
        try
        {
            var rows = await DiagnosticsService.ReadDiskHealthAsync(CancellationToken.None);
            _diskRows = rows;
            RenderDiskHealth();
            if (rows.Count == 0)
                SetStatus(_diskStatus!, "Windows uyumlu fiziksel sürücü sağlık verisi sunmadı. Destek bilgisi olmayan diskin sağlıklı olduğu varsayılmaz.");
            else
            {
                var alerts = rows.Count(row => row.Health is "Warning" or "Unhealthy");
                var unknown = rows.Count - alerts - rows.Count(row => row.Health == "Healthy");
                SetStatus(_diskStatus!, () => string.Format(T("Sürücü sayısı {0} · Uyarı veya hata {1} · Durumu bilinmeyen {2}"),
                    rows.Count, alerts, unknown));
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
        {
            if (exception is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 })
                SetStatus(_diskStatus!, "Yönetici onayı iptal edildi.");
            else if (exception is TimeoutException)
                SetStatus(_diskStatus!, "Sürücü taraması zaman aşımına uğradı. Yeniden deneyin.");
            else SetStatus(_diskStatus!, () => T("Sürücü sağlığı okunamadı:") + " " + T(exception.Message));
        }
        finally { _diskButtons.IsEnabled = true; }
    }

    private async void BatteryHealth_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.IsEnabled = false;
        _openBatteryReport!.IsEnabled = false;
        _batteryReportPath = null;
        SetStatus(_batteryPercent!, "—");
        SetStatus(_batteryStatus!, "Windows pil raporu hazırlanıyor…");
        try
        {
            var result = await DiagnosticsService.ReadBatteryHealthAsync(CancellationToken.None);
            _batteryReportPath = result.ReportPath;
            if (result.HealthPercent is double percent)
                SetStatus(_batteryPercent!, () => string.Format(System.Globalization.CultureInfo.GetCultureInfo(_settings.Language), T("Pil sağlığı: {0:P1}"), percent / 100));
            SetStatus(_batteryStatus!, result.Summary);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            SetStatus(_batteryStatus!, () => T("Pil raporu alınamadı:") + " " + T(exception.Message));
        }
        finally { button.IsEnabled = true; _openBatteryReport.IsEnabled = File.Exists(_batteryReportPath); }
    }

    private void OpenBatteryReport_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_batteryReportPath) || !File.Exists(_batteryReportPath))
        {
            _openBatteryReport!.IsEnabled = false;
            SetStatus(_batteryStatus!, "Önce ‘Pil Sağlığını Ölç’ düğmesiyle rapor oluştur.");
            return;
        }
        try { Process.Start(new ProcessStartInfo(_batteryReportPath) { UseShellExecute = true }); }
        catch (Exception exception) when (exception is IOException or System.ComponentModel.Win32Exception) { SetStatus(_batteryStatus!, exception.Message); }
    }

    private void StartupRefresh_Click(object sender, RoutedEventArgs e) => RefreshStartupEntries();

    private void RefreshStartupEntries()
    {
        _startupEntries.Clear();
        foreach (var entry in DiagnosticsService.ReadStartupEntries()) _startupEntries.Add(CloneStartupEntry(entry, T(entry.Source)));
        _startupGrid!.ItemsSource = _startupEntries;
        SetStatus(_startupStatus!, "Geçerli kullanıcı girdileri IdleCare içinden açılıp kapatılabilir. Tüm kullanıcı girdileri salt okunur gösterilir.");
    }

    private void StartupToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_startupGrid?.SelectedItem is not StartupEntry entry)
        {
            SetStatus(_startupStatus!, "Önce bir başlangıç girdisi seç.");
            return;
        }
        try
        {
            DiagnosticsService.SetStartupEnabled(entry, !entry.Enabled);
            RefreshStartupEntries();
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            SetStatus(_startupStatus!, "Başlangıç ayarı değiştirilemedi:" + " " + exception.Message);
        }
    }

    private void OpenStartupSettings_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception exception) { SetStatus(_startupStatus!, "Windows Başlangıç Ayarları açılamadı:" + " " + exception.Message); }
    }

    private async void NetworkCheck_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        if (_connectionCheck != null) { _connectionCheck.Cancel(); return; }
        using var check = _connectionCheck = new CancellationTokenSource();
        SetStatus(button, "Sınamayı İptal Et");
        _networkStatus!.Visibility = Visibility.Visible;
        SetStatus(_networkStatus!, "WinGet kataloglarına bağlantı sınanıyor…");
        try { SetStatus(_networkStatus!, await DiagnosticsService.CheckUpdateNetworkAsync(check.Token, "tr-TR")); }
        catch (OperationCanceledException) when (check.IsCancellationRequested)
        {
            SetStatus(_networkStatus!, "Bağlantı sınaması iptal edildi.");
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or IOException or InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or UriFormatException)
        {
            SetStatus(_networkStatus!, "Ağ tanılaması tamamlanamadı:" + " " + exception.Message);
        }
        finally { _connectionCheck = null; SetStatus(button, "İnternet ve WinGet Kaynaklarını Sına"); }
    }

    private void RefreshCleanupHistory()
    {
        _cleanupHistory.Clear();
        var rows = MaintenanceHistoryStore.ReadLatest(500);
        var report = MaintenanceReport.Create(rows, DateTimeOffset.Now);
        SetStatus(_monthReport, () =>
        {
            var time = report.Measured == 0 ? T("Henüz ölçülmedi")
                : MonitorStatusReader.FormatSpan(report.Active, _settings.Language)
                  + (report.Measured < report.Sessions ? $" ({report.Measured}/{report.Sessions} {T("oturum")})" : "");
            return T("Son 30 gün") + "    ·    " + T("Tamamlanan bakım") + "  " + report.Completed
                + "    ·    " + T("Silinen boyut") + "  " + MaintenanceResult.FormatBytes(report.Bytes)
                + "    ·    " + T("Net boş alan değişimi") + "  " + DiskSpaceSnapshot.Format(report.NetBytes)
                + (report.NetSessions < report.Sessions ? $" ({report.NetSessions}/{report.Sessions} {T("oturum")})" : "")
                + "    ·    " + T("Aktif bakım süresi") + "  " + time;
        });
        foreach (var entry in rows.Take(200))
            _cleanupHistory.Add(entry with
            {
                Status = T(entry.Status), Summary = T(entry.Summary), Details = entry.Details.ToArray()
            });
        if (_historyGrid is not null)
        {
            _historyGrid.ItemsSource = _cleanupHistory;
            if (_cleanupHistory.Count > 0) _historyGrid.SelectedIndex = 0;
            else if (_historyDetails is not null) _historyDetails.Text = T("Henüz tamamlanmış bir bakım kaydı yok.");
        }
    }

    private void ShowSelectedHistoryDetails()
    {
        if (_historyGrid?.SelectedItem is not MaintenanceHistoryEntry entry || _historyDetails is null) return;
        _historyDetails.Text = entry.Summary + (entry.NetBytes.HasValue ? Environment.NewLine
            + T("Net değişim, bakım sırasında yerel disklerdeki boş alan farkıdır. Güncellemeler ve diğer uygulamalar da bu değeri etkiler.") : "")
            + (entry.ActiveSeconds is > 0 and <= 2592000
            ? "   ·   " + T("Aktif bakım süresi") + "  " + MonitorStatusReader.FormatSpan(TimeSpan.FromSeconds(entry.ActiveSeconds.Value), _settings.Language) : "")
            + (entry.Details.Count == 0 ? "" :
            Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, entry.Details.Where(text => !string.IsNullOrWhiteSpace(text)).Select(text =>
                text.StartsWith("Güncellenen ", StringComparison.Ordinal)
                    ? T("Uygulama güncellemeleri") + "  ·  " + T(text)
                    : T(MonitorStatusReader.ResultDescription(text))).Distinct()));
        _historyDetails.ScrollToHome();
    }

    private void OpenCleanupHistoryFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(IdleCarePaths.LogDirectory);
            Process.Start(new ProcessStartInfo(IdleCarePaths.LogDirectory) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            if (_historyDetails is not null) _historyDetails.Text = T("Kayıt klasörü açılamadı:") + " " + exception.Message;
        }
    }

    private string LocalizeDiskValue(string value) => value switch
    {
        "Healthy" => T("Sağlıklı"), "Warning" => T("Uyarı"), "Unhealthy" => T("Sağlıksız"),
        "Unknown" or "Unspecified" => T("Bilinmiyor"), "SSD" => "SSD", "HDD" => "HDD", "SCM" => "SCM",
        _ => T(value)
    };

    private StartupEntry CloneStartupEntry(StartupEntry entry, string source) => new()
    {
        DisplayState = T(!entry.StateKnown ? "Durum belirlenemedi" : entry.Enabled ? "Etkin" : "Devre dışı"), StateKnown = entry.StateKnown,
        Name = entry.Name, Source = source, Command = entry.Command, Enabled = entry.Enabled,
        CanChange = entry.CanChange, RegistrySubKey = entry.RegistrySubKey, ValueName = entry.ValueName,
        FilePath = entry.FilePath, IsRegistry = entry.IsRegistry
    };
}
