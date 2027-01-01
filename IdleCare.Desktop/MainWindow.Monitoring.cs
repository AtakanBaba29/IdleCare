using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace IdleCare.Desktop;

// Monitoring is intentionally isolated from settings and maintenance workflows.
public partial class MainWindow
{
    private readonly AutomaticMaintenancePause _automaticPause = new(IdleCarePaths.UserStateDirectory);
    private DateTimeOffset? _displayedPauseUntil;
    private bool _restartCountingDown;

    private void Snooze_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            var resume = _displayedPauseUntil.HasValue;
            if (resume || (MonitorStatusReader.GetScheduledTaskState() == 4 &&
                !_maintenanceRunning && !HasElevatedMaintenanceWorker && !MonitorStatusReader.IsMaintenanceRunning() &&
                !MonitorStatusReader.IsRestartPending()))
            {
                if (_automaticPause.TryChange(_displayedPauseUntil, resume ? null : now.AddHours(1), now))
                    TrayBridge.NotifyIndicator();
            }
            MonitorStatusReader.InvalidateScheduledTaskStateCache();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus(MaintenanceStatusText, "Erteleme değiştirilemedi.", " " + ex.Message);
        }
        RefreshMonitoring();
        RefreshMonitoringControls();
    }

    private void RefreshSnooze(bool monitorRunning, bool busy)
    {
        try
        {
            var until = _automaticPause.ActiveUntil(DateTimeOffset.UtcNow);
            _displayedPauseUntil = until;
            SnoozeButton.Content = T(until.HasValue ? "Ertelemeyi Kaldır" : "1 Saat Ertele");
            SnoozeButton.IsEnabled = until.HasValue || (monitorRunning && !busy);
            SnoozeStatusText.Visibility = until.HasValue ? Visibility.Visible : Visibility.Collapsed;
            SnoozeStatusText.Text = until is { } end
                ? string.Format(T("Otomatik bakım {0} saatine kadar ertelendi."), end.ToLocalTime().ToString("g")) : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SnoozeButton.IsEnabled = false;
            SnoozeStatusText.Text = T("Erteleme bilgisi okunamadı.");
            SnoozeStatusText.Visibility = Visibility.Visible;
        }
    }

    private void StatusTimer_Tick(object? sender, EventArgs e)
    {
        if (MainTabs.SelectedItem == MonitoringTab) RefreshMonitoring();
        else if (HasElevatedMaintenanceWorker && MonitorStatusReader.GetManualMaintenanceProgress() is { Length: > 0 } progress)
        {
            SetStatus(MaintenanceStatusText, progress);
            SetStatus(FooterText, _statusMessages[MaintenanceStatusText]);
        }
        RefreshMonitoringControls();
        UpdateStatusPolling();
    }

    private void UpdateStatusPolling()
    {
        var elevatedMaintenanceActive = HasElevatedMaintenanceWorker;
        if (!IsLoaded || !EditorInView || (MainTabs.SelectedItem != MonitoringTab && MainTabs.SelectedItem != ApplicationsTab && !elevatedMaintenanceActive))
        {
            _statusTimer.Stop();
            return;
        }

        var maintenanceActive = _maintenanceRunning || elevatedMaintenanceActive || MonitorStatusReader.IsMaintenanceRunning();
        var countdownVisible = _restartCountingDown && MainTabs.SelectedItem == MonitoringTab;
        _statusTimer.Interval = TimeSpan.FromSeconds(countdownVisible ? 1 :
            maintenanceActive && (MainTabs.SelectedItem == MonitoringTab || elevatedMaintenanceActive) ? 2 : 15);
        if (!_statusTimer.IsEnabled) _statusTimer.Start();
    }

    private void RefreshMonitoring()
    {
        if (!EditorInView) return;
        var lines = MonitorStatusReader.Build(
            _settings,
            _maintenanceRunning,
            _maintenanceRunning ? _maintenanceStepLabel : null,
            _maintenanceStepName,
            _maintenanceStepStartedAt,
            _applicationUpdateOnly);
        RenderMonitoring(lines);
    }

    internal void RenderMonitoring(IReadOnlyList<MonitorLine> lines)
    {
        var wasShowingResult = OutcomeCard.IsVisible;
        var keepBottom = MonitorConsoleScroller.VerticalOffset > 0 &&
            MonitorConsoleScroller.ScrollableHeight - MonitorConsoleScroller.VerticalOffset < 36;

        // Only the changing rows are replaced. Disclosure controls retain focus and expansion.
        var groups = lines.ToLookup(line => line.Group);
        FillMonitorPanel(OutcomePanel, groups[MonitorGroup.Banner]);
        FillMonitorPanel(LivePanel, groups[MonitorGroup.Status]);
        FillMonitorPanel(SchedulePanel, groups[MonitorGroup.Schedule]);
        FillMonitorPanel(NotesPanel, groups[MonitorGroup.Notes]);
        FillMonitorPanel(DetailsPanel, groups[MonitorGroup.Details]);
        FillMonitorPanel(EventsPanel, groups[MonitorGroup.Events]);
        OutcomeCard.Visibility = OutcomePanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailsExpander.Visibility = DetailsPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EventsExpander.Visibility = EventsPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailsExpander.Header = T("Adım ayrıntıları");
        EventsExpander.Header = T("Son olaylar");

        if (!wasShowingResult && OutcomeCard.IsVisible)
            MonitorConsoleScroller.ScrollToTop();
        else if (keepBottom)
            Dispatcher.BeginInvoke(new Action(MonitorConsoleScroller.ScrollToEnd), DispatcherPriority.Loaded);
    }

    private void FillMonitorPanel(StackPanel panel, IEnumerable<MonitorLine> lines)
    {
        panel.Children.Clear();
        foreach (var line in lines)
        {
            if (line.IsBlank)
            {
                panel.Children.Add(new Border { Height = 9 });
                continue;
            }

            if (line.Group == MonitorGroup.Schedule && line.Segments.Count == 2)
            {
                panel.Children.Add(ScheduleRow(line));
                continue;
            }
            var live = line.Group == MonitorGroup.Status;
            var title = line.Group == MonitorGroup.Banner && panel.Children.Count == 0;
            if (line.Group == MonitorGroup.Notes && panel.Children.Count == 0)
                panel.Children.Add(new TextBlock
                {
                    Text = T("Bakım notları"), Foreground = MonitorBrush("Cyan"), FontSize = 14,
                    FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4)
                });
            var row = new TextBlock
            {
                FontFamily = new FontFamily(live ? "Consolas" : "Segoe UI"),
                FontSize = title ? 20 : live || line.Group == MonitorGroup.Events ? 12 : 13,
                LineHeight = title ? 30 : live ? 20 : 21,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, live ? 0 : 3)
            };

            bool marked = line.Group is MonitorGroup.Notes or MonitorGroup.Details && line.Segments.Count > 1
                && line.Segments[0].Text.Trim() is "!" or "●" or "✓" or "•";
            foreach (var segment in line.Segments.Skip(marked ? 1 : 0))
            {
                row.Inlines.Add(new Run(T(segment.Text))
                {
                    Foreground = MonitorBrush(segment.Tone),
                    FontWeight = segment.Bold ? FontWeights.SemiBold : FontWeights.Normal
                });
            }
            if (marked)
            {
                var marker = line.Segments[0];
                var markedRow = new DockPanel();
                markedRow.Children.Add(new TextBlock { Text = marker.Text.Trim(), Width = 22, LineHeight = 21,
                    FontWeight = FontWeights.Bold, Foreground = MonitorBrush(marker.Tone) });
                markedRow.Children.Add(row);
                panel.Children.Add(markedRow);
            }
            else panel.Children.Add(row);
        }
    }

    private DockPanel ScheduleRow(MonitorLine line)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 3) };
        var value = line.Segments[1];
        row.Children.Add(new TextBlock
        {
            Text = T(line.Segments[0].Text).TrimEnd(' ', ':'), TextWrapping = TextWrapping.Wrap,
            Width = 125, Foreground = MonitorBrush("Gray"), FontWeight = FontWeights.SemiBold
        });
        var content = new WrapPanel();
        if (line.IdleProgress is double percent)
            content.Children.Add(new ProgressBar { Width = 118, Height = 6, Minimum = 0, Maximum = 1, Value = percent,
                Foreground = MonitorBrush("Cyan"), Background = new SolidColorBrush(Color.FromRgb(44, 70, 78)),
                BorderThickness = new Thickness(0), Margin = new Thickness(0, 5, 12, 5) });
        content.Children.Add(new TextBlock { Text = T(value.Text), TextWrapping = TextWrapping.Wrap, Foreground = MonitorBrush(value.Tone) });
        row.Children.Add(content);
        return row;
    }

    private void RefreshMonitoringControls()
    {
        var state = MonitorStatusReader.GetCachedScheduledTaskState();
        var restartPending = MonitorStatusReader.IsRestartPending(out _restartCountingDown);
        var maintenanceActive = _maintenanceRunning || HasElevatedMaintenanceWorker || MonitorStatusReader.IsMaintenanceRunning();

        MonitorToggleButton.Content = T(state == 4 ? "Otomatik İzlemeyi Durdur" : "Otomatik İzlemeyi Başlat");
        MonitorToggleButton.IsEnabled = !maintenanceActive && !restartPending;
        CancelButton.Content = T(restartPending ? "Yeniden Başlatmayı İptal Et" : "Bakımı İptal Et");
        CancelButton.IsEnabled = restartPending || maintenanceActive
            || (MainTabs.SelectedItem == MonitoringTab && AutomaticCycle.Pending(IdleCarePaths.UserStateDirectory, _settings) is not null);
        RunNowButton.IsEnabled = !_waitingToExit && !_maintenanceDialogActive && !restartPending && !maintenanceActive;
        UpdateAllAppsButton.IsEnabled = RunNowButton.IsEnabled;
        if (MainTabs.SelectedItem == MonitoringTab) RefreshSnooze(state == 4, maintenanceActive || restartPending);
    }

    private static Brush MonitorBrush(string tone) => tone switch
    {
        "Cyan" => new SolidColorBrush(Color.FromRgb(79, 220, 237)),
        "Green" => new SolidColorBrush(Color.FromRgb(76, 220, 132)),
        "Yellow" => new SolidColorBrush(Color.FromRgb(255, 215, 96)),
        "Red" => new SolidColorBrush(Color.FromRgb(255, 112, 112)),
        "DarkGray" => new SolidColorBrush(Color.FromRgb(166, 166, 166)),
        "White" => new SolidColorBrush(Color.FromRgb(239, 244, 250)),
        _ => new SolidColorBrush(Color.FromRgb(195, 205, 218))
    };

    private async void ToggleMonitoring_Click(object sender, RoutedEventArgs e)
    {
        // The view refreshes on a timer. Always recheck on click before stopping
        // the task, even if the last rendered frame still showed an idle worker.
        if (_maintenanceRunning || HasElevatedMaintenanceWorker ||
            MonitorStatusReader.IsMaintenanceRunning() || MonitorStatusReader.IsRestartPending())
        {
            SetStatus(MaintenanceStatusText, "Bakım sürerken izleme kapatılamaz; gerekirse “Bakımı İptal Et” düğmesini kullanın.");
            RefreshMonitoringControls();
            return;
        }
        var state = MonitorStatusReader.GetScheduledTaskState();
        if (state is null)
        {
            var taskPrompt = T("Otomatik izleme, Windows oturumu açıldığında arka planda başlatılacak ve bu bilgisayarda boşta kalma, işlemci ve ağ kullanımını izleyecek. Görevi istediğiniz zaman bu düğmeden durdurabilirsiniz. Kurulsun mu?")
                + Environment.NewLine + Environment.NewLine
                + T("Otomatik izleme görevi için Yönetici izni gereklidir. Windows görev kurulumu sırasında UAC onayı ister.");
            var answer = MessageBox.Show(this, taskPrompt, T("Otomatik İzleme Görevi"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            try
            {
                SetStatus(MaintenanceStatusText, await CreateScheduledMonitoringTaskAsync()
                    ? "Otomatik izleme görevi oluşturuldu ve başlatıldı."
                    : "Otomatik izleme görevi oluşturulamadı. Uygulama klasörünün taşınmadığından emin olun.");
            }
            catch (System.ComponentModel.Win32Exception)
            {
                SetStatus(MaintenanceStatusText, "Otomatik izleme görevi için Yönetici izni verilmedi. Görev kurulmadı.");
            }
        }
        else
        {
            var running = state == 4;
            var changed = running ? MaintenanceService.TryStopMonitor(() => TrayBridge.Monitor != 0
                    ? TrayBridge.StopMonitoring() : SetScheduledTaskRunning(false))
                : SetScheduledTaskRunning(true);
            SetStatus(MaintenanceStatusText, changed
                ? (running ? "Otomatik izleme durduruldu." : "Otomatik izleme başlatıldı.")
                : "IdleCare otomatik izleme görevi bulunamadı veya değiştirilemedi.");
        }

        MonitorStatusReader.InvalidateScheduledTaskStateCache();
        RefreshMonitoring();
        RefreshMonitoringControls();
        UpdateStatusPolling();
    }

    private static async Task<bool> CreateScheduledMonitoringTaskAsync()
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable)) return false;

        var installer = new ProcessStartInfo(executable, "--install-monitoring-task " + WindowsContext.CurrentUserSid())
        {
            UseShellExecute = true,
            Verb = "runas",
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        using var process = Process.Start(installer);
        if (process is null) return false;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            catch (NotSupportedException) { }
            return false;
        }
    }

    private static bool SetScheduledTaskRunning(bool start)
    {
        object? service = null;
        object? folder = null;
        object? task = null;

        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return false;

            service = Activator.CreateInstance(type);
            type.InvokeMember("Connect", System.Reflection.BindingFlags.InvokeMethod, null, service, null);
            folder = type.InvokeMember("GetFolder", System.Reflection.BindingFlags.InvokeMethod, null, service, ["\\"]);
            if (folder is null) return false;

            task = folder.GetType().InvokeMember("GetTask", System.Reflection.BindingFlags.InvokeMethod, null, folder, ["IdleCare"]);
            if (task is null) return false;

            task.GetType().InvokeMember(start ? "Run" : "Stop", System.Reflection.BindingFlags.InvokeMethod, null, task, start ? [null] : [0]);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (task is not null && Marshal.IsComObject(task)) Marshal.ReleaseComObject(task);
            if (folder is not null && Marshal.IsComObject(folder)) Marshal.ReleaseComObject(folder);
            if (service is not null && Marshal.IsComObject(service)) Marshal.ReleaseComObject(service);
        }
    }
}
