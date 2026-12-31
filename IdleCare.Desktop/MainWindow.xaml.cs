using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;

namespace IdleCare.Desktop;

public partial class MainWindow : Window
{
    private readonly SettingsStore _settingsStore = new();
    private readonly MaintenanceService _maintenanceService = new();
    private readonly Dictionary<string, FrameworkElement> _settingEditors = new(StringComparer.Ordinal);
    private readonly Dictionary<DependencyObject, string> _originalUiText = [];
    private readonly DispatcherTimer _statusTimer;
    private MaintenanceSettings _settings = new();
    private CancellationTokenSource? _maintenanceCancellation;
    private bool _maintenanceRunning;
    private bool _applicationUpdateOnly;
    private DateTime? _maintenanceStepStartedAt;
    private bool _updatingUi;
    private Guid _elevatedMaintenanceId;
    private string _maintenanceStepName = "Temp";
    private string _maintenanceStepLabel = "Geçici dosyalar";
    private Process? _elevatedMaintenanceProcess;

    public MainWindow()
    {
        InitializeComponent();
        RenderVersion(_settings.Language);
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _statusTimer.Tick += StatusTimer_Tick;
        StateChanged += (_, _) => UpdateStatusPolling();
        Activated += (_, _) => RefreshOpenBackupReport();
        Loaded += MainWindow_Loaded;
        Closing += OnWindowClosing;
        Closed += (_, _) => _statusTimer.Stop();
        FitWindow(this);
    }

    internal static void FitWindow(Window window)
    {
        var work = SystemParameters.WorkArea;
        window.MinWidth = Math.Min(420, work.Width);
        window.MinHeight = Math.Min(340, work.Height);
        window.Width = Math.Min(window.Width, work.Width);
        window.Height = Math.Min(window.Height, work.Height);
    }

    private void Shell_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool shortWindow = e.NewSize.Height < 450;
        BrandHeader.Padding = shortWindow ? new Thickness(14, 4, 14, 4) : new Thickness(22, 10, 22, 10);
        HeaderSubtitleText.Visibility = shortWindow ? Visibility.Collapsed : Visibility.Visible;
        BrandMark.Width = BrandMark.Height = shortWindow ? 32 : 40;
        BrandName.FontSize = shortWindow ? 18 : 25;
        FooterMessage.MaxHeight = shortWindow ? 24 : 48;
        bool compact = e.NewSize.Width < 860;
        MainTabs.Tag = compact ? "Compact" : null;
        CompactNavigation.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        bool stackFooter = e.NewSize.Width < 620;
        Grid.SetColumnSpan(FooterMessage, stackFooter ? 2 : 1);
        Grid.SetRow(FooterActions, stackFooter ? 1 : 0);
        FooterMessage.Margin = stackFooter ? new Thickness(0, 0, 0, 5) : new Thickness(0, 0, 12, 0);
    }

    private void MonitorLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        MonitorActionsScroller.MaxHeight = Math.Max(40, Math.Min(e.NewSize.Height * 0.56, e.NewSize.Height - 80));
    }

    private bool _savingBeforeClose;

    private async void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_savingBeforeClose) { e.Cancel = true; return; }
        if (_trayWindow != 0 && !_closeForReal)
        {
            e.Cancel = true;
            _ = Dispatcher.BeginInvoke(new Action(HideToTray));
            return;
        }
        if (!_maintenanceRunning && !HasElevatedMaintenanceWorker && !_maintenanceDialogActive)
        {
            if (!HasUnsavedSettings()) return;
            var choice = MessageBox.Show(this, T("Değişiklikleri kapatmadan önce kaydetmek ister misin?"), T("Kaydedilmemiş ayarlar"),
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            e.Cancel = choice != MessageBoxResult.No;
            if (choice == MessageBoxResult.Yes)
            {
                // Save can complete synchronously. Preserve the exit intent for
                // the next dispatcher turn, after the original Close returns.
                var stopMonitor = _exitMonitor;
                _savingBeforeClose = true;
                try
                {
                    if (await TrySaveSettingsAsync())
                        _ = Dispatcher.BeginInvoke(new Action(() => CloseEditor(stopMonitor)));
                }
                finally { _savingBeforeClose = false; }
            }
            return;
        }
        e.Cancel = true;
        var dialog = new Window { Owner = this, Title = T("IdleCare"), SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
        var panel = new System.Windows.Controls.StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new System.Windows.Controls.TextBlock { Text = T("Devam eden işlem için ne yapılsın?"), Margin = new Thickness(0,0,0,12) });
        foreach (var label in new[] { "Pencereyi küçült", "Bakımı iptal et", "Geri dön" })
        {
            var button = new System.Windows.Controls.Button { Content = T(label), Margin = new Thickness(0,3,0,0), IsCancel = label == "Geri dön" };
            if (label == "Bakımı iptal et") button.IsEnabled = _maintenanceRunning || HasElevatedMaintenanceWorker;
            button.Click += (_, _) =>
            {
                dialog.Close();
                if (label == "Pencereyi küçült") WindowState = WindowState.Minimized;
                if (label == "Bakımı iptal et") Cancel_Click(this, new RoutedEventArgs());
            };
            panel.Children.Add(button);
        }
        dialog.Content = panel;
        dialog.ShowDialog();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(OnPowerMessage);
    }

    private IntPtr OnPowerMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int wmPowerBroadcast = 0x0218;
        const int powerStatusChanged = 10, resumeAutomatic = 18;
        if (message == wmPowerBroadcast && wParam.ToInt64() is powerStatusChanged or resumeAutomatic)
            ApplyBatteryAvailability(SystemStatus.GetBatteryPresence());
        return IntPtr.Zero;
    }

    private string T(string source) => UiTranslations.Translate(source, _settings.Language);

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _settings = await _settingsStore.LoadAsync();
        BuildSettingsEditor();
        BuildFeaturePanels();
        ApplyBatteryAvailability(SystemStatus.GetBatteryPresence());
        ApplySettingsToUi();
        RememberSavedSettings(_settings);
        ApplyLanguage();
        UpdateStatusPolling();
        if (_settingsStore.LastLoadWarning is { } warning)
        {
            SetStatus(MaintenanceStatusText, warning);
            SetStatus(FooterText, _statusMessages[MaintenanceStatusText]);
        }
        EditorReady();
    }

}
