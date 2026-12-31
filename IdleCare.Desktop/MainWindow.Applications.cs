using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace IdleCare.Desktop;

/// <summary>Application inventory and selected WinGet update actions.</summary>
public partial class MainWindow
{
    private void AppLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (AdvancedCard is null) return;
        bool compact = e.NewSize.Width < 720;
        Grid.SetColumnSpan(BehaviorCard, compact ? 2 : 1);
        BehaviorCard.Margin = new Thickness(0, 0, compact ? 0 : 8, 12);
        AdvancedCard.Margin = new Thickness(compact ? 0 : 8, 0, 0, 12);
        Grid.SetColumn(AdvancedCard, compact ? 0 : 1);
        Grid.SetColumnSpan(AdvancedCard, compact ? 2 : 1);
        Grid.SetRow(AdvancedCard, compact ? 1 : 0);
    }

    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || !ReferenceEquals(e.Source, MainTabs)) return;
        SettingsFooter.Visibility = (MainTabs.SelectedItem == MonitoringTab || MainTabs.SelectedItem == DiagnosticsTab || MainTabs.SelectedItem == CleanupHistoryTab) ? Visibility.Collapsed : Visibility.Visible;
        if (MainTabs.SelectedItem == MonitoringTab)
        {
            RefreshMonitoring();
            RefreshMonitoringControls();
        }
        else if (MainTabs.SelectedItem == ApplicationsTab && _startupGrid is not null)
        {
            RefreshStartupEntries();
            RefreshMonitoringControls();
        }
        else if (MainTabs.SelectedItem == BackupTab)
        {
            RefreshBackupView();
        }
        else if (MainTabs.SelectedItem == CleanupHistoryTab)
        {
            RefreshCleanupHistory();
        }
        UpdateStatusPolling();
    }

    private async void UpdateAllApps_Click(object sender, RoutedEventArgs e)
    {
        await WithMaintenanceControlsLockedAsync(ReviewAppUpdatesAsync, AppListStatusText);
    }

    internal static string UpdateConfirmation(MaintenanceSettings settings)
    {
        var message = !settings.AcikUygulamalariKapat
            ? "Uygulama güncellemeleri başlatılacak. IdleCare açık olduğunu algıladığı uygulamaları atlar. Devam edilsin mi?"
            : settings.ZorlaKapat
                ? "Güncelleme sırasında açık uygulamalar kapanabilir. Kapanmayan uygulamalar zorla kapatılabilir. Çalışmalarını kaydet. Devam edilsin mi?"
                : "Güncelleme sırasında açık uygulamalar kapanabilir. Çalışmalarını kaydet. Devam edilsin mi?";
        return UiTranslations.Translate(message, settings.Language);
    }

    private async Task ReviewAppUpdatesAsync()
    {
        if (MonitorStatusReader.IsRestartPending())
        {
            SetStatus(AppListStatusText, "Yeniden başlatma bekleniyor.");
            return;
        }
        var latest = await _settingsStore.LoadAsync();
        if (_settingsStore.LastLoadWarning is { } settingsWarning)
        {
            SetStatus(AppListStatusText, settingsWarning);
            return;
        }
        if (!TryReadSettingsFromUi(out var settings)) return;
        settings.AtlananSurumler = latest.AtlananSurumler;
        if (_maintenanceRunning || MonitorStatusReader.IsMaintenanceRunning())
        {
            SetStatus(AppListStatusText, "IdleCare bakımı zaten çalışıyor.");
            return;
        }

        var previewRevision = _settingsRevision;
        SetStatus(AppListStatusText, "Güncellemeler denetleniyor...");
        SystemMaintenanceSteps.AppUpdateScan scan;
        try
        {
            scan = await Task.Run(() => SystemMaintenanceSteps.GetAvailableAppUpdates(settings));
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            SetStatus(AppListStatusText, "Güncellemeler denetlenemedi:", " " + exception.Message);
            return;
        }

        if (PreviewSettingsChanged(previewRevision, AppListStatusText)) return;
        var candidates = scan.Updates
            .Where(update => SystemMaintenanceSteps.EligibleForPreview(settings, update))
            .Select(update => new InstalledAppEntry
            {
                Name = update.Name,
                Id = update.Id,
                Version = update.Current,
                Available = update.Available,
                Source = update.Source,
                Update = !update.RequiresExplicitUpgrade,
                SkipVersion = VersionSkips.IsSkipped(settings, update),
                Close = !update.Matches(settings.KapatilmayacakUygulamalar)
            })
            .ToArray();
        if (candidates.Length == 0)
        {
            if (scan.Warnings.Any()) SetStatus(AppListStatusText, "Güncellemeler denetlenemedi:", " " + string.Join(" ", scan.Warnings.Select(T)));
            else if (scan.Notes.Count > 0) SetStatus(AppListStatusText, () =>
                T("Uygulanabilir güncelleme yok.") + " " + string.Join(" ", scan.Notes.Values.Distinct().Select(T)));
            else SetStatus(AppListStatusText, "Güncelleme bulunamadı veya hiçbir uygulama seçilmedi.");
            return;
        }

        var notices = scan.Warnings.Concat(scan.Notes.Values.Distinct()).Select(T).ToList();
        var backoff = UpdateBackoff.Load();
        foreach (var app in candidates)
            if (backoff.Until(app.Id, app.Source, app.Version, app.Available) is { } until)
                notices.Add(backoff.Notice(settings.Language, app.Name, until));
        if (candidates.Any(app => app.Source == StoreAppUpdates.Source))
            notices.Add(T("Microsoft Store hedef sürüm numarasını kurulumdan önce bildirmiyor. Kurulu sürüm işlemden sonra denetlenir."));
        if (settings.DusukPildeBakimiErtele && SystemStatus.GetPowerStatus() is { OnBattery: true, BatteryPercent: { } battery } && battery < settings.MinimumPilYuzdesi)
            notices.Add(T("Pil düşük; elle başlatılan güncelleme devam edebilir.") + $" (%{battery})");
        if (SystemStatus.GetSystemDriveSpace() is { } drive && drive.FreeBytes < 10L * 1024 * 1024 * 1024)
            notices.Add(T("Güncellemeler için sistem sürücüsünde boş alan az.") + $" ({drive.Root.TrimEnd('\\')} {MaintenanceResult.FormatBytes(drive.FreeBytes)})");

        if (!await CanShowDialogAsync())
        {
            SetStatus(AppListStatusText, "Güncelleme başlatılmadı.");
            return;
        }
        if (PreviewSettingsChanged(previewRevision, AppListStatusText)) return;
        var preview = new UpdatePreviewWindow(this, candidates, string.Join(Environment.NewLine, notices), settings.Language,
            (id, version, source, token) => source == StoreAppUpdates.Source
                ? Task.Run(() => StoreAppUpdates.Details(id, token), token)
                : source == EpicPreviewUpdates.Source ? Task.FromResult(T(EpicPreviewUpdates.Details))
                : DiagnosticsService.GetWingetPackageDetailsAsync(scan.Client, id, version, source, token));
        if (preview.ShowDialog() != true) { SetStatus(AppListStatusText, "Güncelleme başlatılmadı."); return; }
        if (preview.SaveOnly)
        {
            try
            {
                _settings.AtlananSurumler = _settingsStore.SaveVersionPreferences(preview.VersionChanges);
                _settingsRevision++;
                SetStatus(AppListStatusText, "Sürüm tercihleri kaydedildi. Güncelleme başlatılmadı.");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                SetStatus(AppListStatusText, "Ayarlar kaydedilemedi. Klasör izinlerini kontrol edin.", " " + exception.Message);
            }
            return;
        }
        var selectedIds = preview.SelectedPackageIds
            .Where(id => !settings.UygulamaHaricListesi.Contains(id.Id, StringComparer.OrdinalIgnoreCase))
            .Distinct()
            .ToArray();
        if (selectedIds.Length == 0)
        {
            SetStatus(AppListStatusText, "Güncelleme seçilmedi.");
            return;
        }

        var approvedVersions = candidates.ToDictionary(app => new PackageKey(app.Id, app.Source), app => app.Source == StoreAppUpdates.Source ? app.Version : app.Available);
        var warning = UpdateConfirmation(settings);
        if (MessageBox.Show(this, warning, T("Seçili Uygulamaları Güncelle"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) { SetStatus(AppListStatusText, "Güncelleme başlatılmadı."); return; }

        if (MonitorStatusReader.IsRestartPending())
        {
            SetStatus(AppListStatusText, "Yeniden başlatma bekleniyor.");
            return;
        }
        try { await SaveEditorSettingsAsync(settings, preview.VersionChanges); }
        catch (GamingSettingsException exception)
        {
            SetStatus(AppListStatusText, exception.Message);
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SetStatus(AppListStatusText, "Ayarlar kaydedilemedi. Klasör izinlerini kontrol edin.", " " + exception.Message);
            return;
        }

        var operationSettings = CloneSettings(settings);
        operationSettings.UygulamalariOtomatikGuncelle = true;
        var allOutcomes = new List<AppUpdateOutcome>();
        MaintenanceResult? latestBatchResult = null;
        MaintenanceResult? notified = null;
        async Task ReportResultAsync(MaintenanceResult batch)
        {
            if (batch.AppUpdatesCancelled || allOutcomes.Count == 0 || ReferenceEquals(notified, batch)) return;
            var totals = new AppUpdateSummary(allOutcomes);
            SetStatus(AppListStatusText, () => totals.Format(_settings.Language));
            await WindowsNotificationService.ShowAppUpdateComplete(_settings, totals, batch.OutcomeWithPrevious(allOutcomes));
            notified = batch;
        }
        var pendingIds = selectedIds;
        while (pendingIds.Length > 0)
        {
            SetTrayWorking(true);
            var result = await RunApplicationUpdateBatchAsync(operationSettings, pendingIds, approvedVersions, allOutcomes);
            if (result is null) return;
            latestBatchResult = result;
            allOutcomes.AddRange(result.AppUpdateResults);

            if (result.AppUpdateResults.Count == 0 && (!result.AppUpdatesCancelled || allOutcomes.Count == 0)) break;
            // A hidden results dialog must not delay the Windows notification.
            if (!EditorInView)
            {
                SetTrayWorking(false);
                await ReportResultAsync(result);
            }
            if (!await CanShowDialogAsync()) break;
            var resultWindow = new UpdateResultsWindow(this, allOutcomes, _settings.Language, result.AppUpdatesCancelled);
            if (resultWindow.ShowDialog() != true || !resultWindow.RetryFailedRequested || result.AppUpdatesCancelled) break;
            pendingIds = result.AppUpdateResults
                .Where(outcome => outcome.Status == "Failed")
                .Select(outcome => new PackageKey(outcome.Id, outcome.Source))
                .Distinct()
                .ToArray();
        }

        if (allOutcomes.Count == 0 && latestBatchResult is { AppUpdatesCancelled: false })
        {
            var diagnosis = latestBatchResult.Details.LastOrDefault(detail => detail.Contains("Öneri:", StringComparison.Ordinal)) ?? latestBatchResult.Details.LastOrDefault();
            if (diagnosis is not null)
            {
                var localizedDiagnosis = UiTranslations.Translate(diagnosis, _settings.Language);
                SetStatus(AppListStatusText, diagnosis);
                if (await CanShowDialogAsync())
                    MessageBox.Show(this, localizedDiagnosis, T("Uygulama Güncelleme"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        if (latestBatchResult != null) await ReportResultAsync(latestBatchResult);
    }

    private async Task<MaintenanceResult?> RunApplicationUpdateBatchAsync(MaintenanceSettings operationSettings, IReadOnlyCollection<PackageKey> packageIds, IReadOnlyDictionary<PackageKey, string> approvedVersions, IReadOnlyList<AppUpdateOutcome> previous)
    {
        PowerShellProgressSession? powerShellProgress = null;
        var powerShellFinalMessage = "Uygulama güncelleme işlemi sona erdi.";
        try
        {
            powerShellProgress = PowerShellProgressSession.Start();
            powerShellProgress.Report($"Başlangıç: {DateTime.Now:dd.MM.yyyy HH:mm:ss}");
            powerShellProgress.Report("Seçili uygulamalar ve güncelleme ayarları denetleniyor...");
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            SetStatus(MaintenanceStatusText, "PowerShell ilerleme penceresi açılamadı; işlem IdleCare ekranında devam edecek.", " " + exception.Message);
        }

        var cancellation = new CancellationTokenSource();
        _maintenanceCancellation = cancellation;
        _maintenanceRunning = true;
        _applicationUpdateOnly = true;
        _maintenanceStepStartedAt = DateTime.Now;
        UpdateStatusPolling();
        _maintenanceStepName = "Uygulamalar";
        _maintenanceStepLabel = "Uygulama güncellemeleri";
        RunNowButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        SetStatus(HeaderStatusText, "Uygulama güncellemeleri çalışıyor.");
        SetStatus(AppListStatusText, "Uygulama güncellemeleri çalışıyor.");
        IProgress<string> progress = new Progress<string>(message =>
        {
            if (_maintenanceCancellation != cancellation || !_applicationUpdateOnly) return;
            SetStatus(MaintenanceStatusText, message);
            if (MainTabs.SelectedItem == MonitoringTab) RefreshMonitoring();
        });
        var applicationUpdateFinished = false;
        var batchResult = new MaintenanceResult();
        try
        {
            await _maintenanceService.RunApplicationBatchAsync(batchResult, operationSettings, cancellation.Token, message =>
            {
                powerShellProgress?.Report(message);
                BackgroundMonitor.RecordActivity(operationSettings, message, batchResult.AppBatch?.Snapshot);
                progress.Report(message);
            }, packageIds, approvedVersions);
            applicationUpdateFinished = true;
            var summary = batchResult.SummaryLines.Select(line => line.Split('|', 3)).LastOrDefault(parts => parts.Length == 3)?.ElementAtOrDefault(2);
            if (previous.Count > 0 && batchResult.AppUpdateResults.Count > 0)
                summary = new AppUpdateSummary(previous.Concat(batchResult.AppUpdateResults)).Format(operationSettings.Language);
            powerShellFinalMessage = summary ?? MaintenanceResult.Title(batchResult.Outcome, appsOnly: true);
            SetStatus(AppListStatusText, powerShellFinalMessage);
        }
        catch (OperationCanceledException)
        {
            batchResult.AppUpdatesCancelled = true;
            powerShellFinalMessage = "İşlem kullanıcı tarafından iptal edildi.";
            SetStatus(AppListStatusText, "Bakım iptal edildi.");
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            powerShellFinalMessage = "Güncelleme başlatılamadı: " + exception.Message;
            SetStatus(AppListStatusText, "Güncelleme başlatılamadı:", " " + exception.Message);
        }
        finally
        {
            powerShellProgress?.Complete(powerShellFinalMessage);
            var outcome = applicationUpdateFinished ? batchResult.OutcomeWithPrevious(previous)
                : batchResult.AppUpdatesCancelled ? "Cancelled" : "Failed";
            var phase = outcome == "Completed" ? "Tamamlandi" : outcome;
            BackgroundMonitor.RecordActivityCompletion(_settings, powerShellFinalMessage, phase);
            SetStatus(HeaderStatusText, MaintenanceResult.Title(phase, appsOnly: true));
            SetStatus(MaintenanceStatusText, powerShellFinalMessage);
            cancellation.Dispose();
            _maintenanceCancellation = null;
            _maintenanceRunning = false;
            _maintenanceStepStartedAt = null;
            _applicationUpdateOnly = false;
            _maintenanceStepName = "Temp";
            _maintenanceStepLabel = "Geçici dosyalar";
            RunNowButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
            RefreshMonitoring();
            RefreshMonitoringControls();
            UpdateStatusPolling();
        }
        return applicationUpdateFinished || batchResult.AppUpdatesCancelled ? batchResult : null;
    }
}
