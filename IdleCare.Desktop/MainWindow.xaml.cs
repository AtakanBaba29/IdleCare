using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;

namespace IdleCare.Desktop;

public partial class MainWindow : Window
{
    private readonly SettingsStore _settingsStore = new();
    private readonly MaintenanceService _maintenanceService = new();
    private readonly Dictionary<string, FrameworkElement> _settingEditors = new(StringComparer.Ordinal);
    private readonly ObservableCollection<InstalledAppEntry> _appRows = [];
    private readonly Dictionary<DependencyObject, string> _originalUiText = [];
    private ICollectionView? _appView;
    private readonly DispatcherTimer _statusTimer;
    private MaintenanceSettings _settings = new();
    private CancellationTokenSource? _maintenanceCancellation;
    private bool _maintenanceRunning;
    private bool _applicationUpdateOnly;
    private DateTime? _maintenanceStepStartedAt;
    private bool _appListLoaded;
    private bool _appListLoading;
    private bool _updatingUi;
    private bool _elevatedMaintenanceStarting;
    private string _maintenanceStepName = "Temp";
    private string _maintenanceStepLabel = "Geçici dosyalar";
    private Process? _elevatedMaintenanceProcess;

    public MainWindow()
    {
        InitializeComponent();
        AppGrid.ItemsSource = _appRows;
        _appView = CollectionViewSource.GetDefaultView(_appRows);
        _appView.Filter = FilterAppRow;
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _statusTimer.Tick += StatusTimer_Tick;
        StateChanged += (_, _) => UpdateStatusPolling();
        Loaded += MainWindow_Loaded;
        Closed += (_, _) =>
        {
            if (HasElevatedMaintenanceWorker)
                IdleCarePaths.WriteSignal("manual.cancel.request");
            else
            {
                _maintenanceCancellation?.Cancel();
                BackgroundMonitor.ClearManualStatus();
            }
        };
    }

    private string T(string source) => UiTranslations.Translate(source, _settings.Language);

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _settings = await _settingsStore.LoadAsync();
        BuildSettingsEditor();
        ApplySettingsToUi();
        ApplyLanguage();
        RefreshMonitoring();
        RefreshMonitoringControls();
        UpdateStatusPolling();
        if (_settingsStore.LastLoadWarning is { } warning)
        {
            MaintenanceStatusText.Text = T(warning);
            FooterText.Text = MaintenanceStatusText.Text;
        }
    }

}
