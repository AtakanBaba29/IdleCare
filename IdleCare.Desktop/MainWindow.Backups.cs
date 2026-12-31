using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace IdleCare.Desktop;

public partial class MainWindow
{
    private List<string> _backupSources = [];
    private string _backupTarget = "";
    private bool _backupReady;
    private int _backupViewRevision;
    private CancellationTokenSource? _backupOperation;
    private BackupReport? _latestBackupReport;
    private string? _reportTarget;

    internal void ApplyBackupSettings(MaintenanceSettings settings)
    {
        _backupReady = false;
        var options = settings.Backup;
        _backupSources = [.. options.Sources];
        _backupTarget = options.Target;
        StandardProtection.IsChecked = !options.Enabled;
        FullProtection.IsChecked = options.Enabled;
        BackupKeep.Text = options.Keep.ToString(CultureInfo.InvariantCulture);
        _backupReady = true;
        RefreshBackupView();
    }

    private bool BackupSettingsChanged() => _backupReady &&
        (_settings.Backup.Enabled != (FullProtection.IsChecked == true) ||
         !_settings.Backup.Sources.SequenceEqual(_backupSources, StringComparer.Ordinal) ||
         !_settings.Backup.Target.Equals(_backupTarget, StringComparison.Ordinal) ||
         _settings.Backup.Keep.ToString(CultureInfo.InvariantCulture) != BackupKeep.Text);

    internal bool TryReadBackupSettings(MaintenanceSettings settings)
    {
        if (!_backupReady) return true;
        var options = CurrentBackupOptions();
        if (options.Enabled && (options.Sources.Count == 0 || string.IsNullOrWhiteSpace(options.Target)))
            return BackupValidationError(options.Sources.Count == 0 ? BackupSources : BackupBrowse,
                "En az bir kaynak klasör ve bir yedekleme hedefi seçin.");
        if (options.Keep is < 1 or > 30)
        {
            if (options.Enabled) return BackupValidationError(BackupKeep, "Saklama sayısı 1 ile 30 arasında olmalıdır.");
            options.Keep = _settings.Backup.Keep;
        }
        settings.Backup = options;
        return true;
    }

    private BackupOptions CurrentBackupOptions() => new()
    {
        Enabled = FullProtection.IsChecked == true,
        Sources = [.. _backupSources],
        Target = _backupTarget,
        Keep = int.TryParse(BackupKeep.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var keep) ? keep : 0
    };

    private bool BackupValidationError(FrameworkElement control, string message)
    {
        MainTabs.SelectedItem = BackupTab;
        control.BringIntoView();
        control.Focus();
        SetStatus(BackupActionStatus, message);
        ShowValidationError(() => T(message));
        return false;
    }

    private void BackupEdited()
    {
        if (!_backupReady || _updatingUi) return;
        _settingsRevision++;
        SetStatus(BackupActionStatus, "");
        RefreshBackupView();
        RefreshSaveButton();
    }

    private void BackupModeChanged(object sender, RoutedEventArgs e) => BackupEdited();

    private void BackupKeepChanged(object sender, TextChangedEventArgs e)
    {
        if (!_backupReady || _updatingUi) return;
        _settingsRevision++;
        RefreshSaveButton();
    }

    private void BackupSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        RemoveBackupSource.IsEnabled = BackupSources.SelectedItems.Count != 0;

    private static string BackupFolderLabel(string key) => key switch
    {
        "Desktop" => "Masaüstü ve kısayollar",
        "PublicDesktop" => "Ortak Masaüstü",
        "Documents" => "Belgeler",
        "Downloads" => "İndirilenler",
        "Pictures" => "Resimler",
        _ => key
    };

    private string SourceLabel(string key) => BackupOptions.KnownSources.Contains(key) ? T(BackupFolderLabel(key)) : key;
    private sealed record BackupFolderRow(string Key, string Caption);

    private void RefreshBackupView()
    {
        if (!_backupReady) return;
        var revision = ++_backupViewRevision;
        var options = CurrentBackupOptions();
        BackupOptionsPanel.Visibility = options.Enabled ? Visibility.Visible : Visibility.Collapsed;
        SetStatus(ProtectionDescription, options.Enabled
            ? "Tam modda geri yükleme noktası oluşturulur ve seçilen klasörlerde yalnızca değişen dosyalar kopyalanır."
            : "Standart modda sistem geri yükleme noktası oluşturulur. Dosyalarınız kopyalanmaz.");
        BackupSources.DisplayMemberPath = nameof(BackupFolderRow.Caption);
        BackupSources.ItemsSource = options.Sources.Select(key => new BackupFolderRow(key, SourceLabel(key))).ToArray();
        BackupDestination.Text = options.Target;
        SetStatus(BackupDiskNote, "Farklı bir fiziksel disk seçmeniz önerilir.");
        if (MainTabs.SelectedItem == BackupTab)
        {
            RefreshBackupReport(options);
            if (options.Enabled) _ = ResolveBackupLocationsAsync(options, revision);
        }
        RefreshBackupButtons();
    }

    private async Task ResolveBackupLocationsAsync(BackupOptions options, int revision)
    {
        try
        {
            var locations = await Task.Run(() =>
            {
                var sources = options.Sources.Select(key =>
                {
                    try { return (Key: key, Path: BackupWindows.ResolveSource(key)); }
                    catch (Exception) { return (Key: key, Path: ""); }
                }).ToArray();
                var target = options.Target.Length > 0 ? BackupWindows.ResolveTarget(options.Target) : "";
                var same = target.Length > 0 && sources.Any(item => item.Path.Length > 0 &&
                    BackupWindows.SameDisk(item.Path, target) == true);
                return (sources, target, same);
            });
            if (revision != _backupViewRevision) return;
            var selected = BackupSources.SelectedItems.Cast<BackupFolderRow>().Select(r => r.Key).ToHashSet();
            var rows = locations.sources.Select(s => new BackupFolderRow(s.Key, s.Path.Length == 0
                ? SourceLabel(s.Key) + "  ·  " + T("Klasör bulunamadı")
                : BackupOptions.KnownSources.Contains(s.Key) ? SourceLabel(s.Key) + "  ·  " + s.Path : s.Path)).ToArray();
            BackupSources.ItemsSource = rows;
            foreach (var row in rows.Where(r => selected.Contains(r.Key))) BackupSources.SelectedItems.Add(row);
            BackupDestination.Text = locations.target;
            if (locations.same)
                SetStatus(BackupDiskNote, "Kaynak ve hedef aynı fiziksel diskte. Disk arızalanırsa iki kopya da kaybolabilir.");
        }
        catch (Exception ex)
        {
            if (revision == _backupViewRevision) ShowBackupError(BackupDiskNote, ex);
        }
    }

    private void RefreshBackupButtons()
    {
        var busy = _backupOperation != null;
        BackupModePanel.IsEnabled = BackupOptionsPanel.IsEnabled = !busy;
        BackupCancel.Visibility = BackupBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BackupNow.IsEnabled = !busy && FullProtection.IsChecked == true;
        RestoreFiles.IsEnabled = !busy && _backupTarget.Length > 0;
        RestoreFromDisk.IsEnabled = !busy;
        BackupReportButton.IsEnabled = !busy && _latestBackupReport != null;
    }

    private void RefreshOpenBackupReport()
    {
        if (EditorInView && MainTabs.SelectedItem == BackupTab) ReloadBackupReport();
    }

    // Refresh only the local summary. Never resolve a network drive or reapply
    // the saved settings when the editor returns from the tray.
    internal void ReloadBackupReport(string? state = null)
    {
        if (!_backupReady || _backupOperation != null) return;
        RefreshBackupReport(CurrentBackupOptions(), state: state);
        RefreshBackupButtons();
    }

    private void RefreshBackupReport(BackupOptions options, BackupReport? report = null, string? state = null)
    {
        try
        {
            report ??= BackupCoordinator.ReadReport(options, state);
            if (_reportTarget == options.Target && _latestBackupReport is { } pending &&
                pending.Failed.Contains(BackupCoordinator.ReportError) &&
                (report == null || pending.Attempt > report.Attempt))
                report = pending;
            _reportTarget = options.Target;
            _latestBackupReport = report;
            var result = _latestBackupReport;
            SetStatus(BackupSummary, () =>
            {
                var culture = CultureInfo.GetCultureInfo(_settings.Language);
                var date = result?.LastSuccess?.ToLocalTime().ToString("g", culture) ?? "—";
                return string.Format(culture, T("Son başarılı yedek {0}   ·   Yedeklenemeyen {1}   ·   Yalnızca bulutta {2}"),
                    date, result?.FailedFileCount?.ToString("N0", culture) ?? "—", result?.Cloud.Count.ToString("N0", culture) ?? "—")
                    + (result?.RetentionPaused == true ? Environment.NewLine + T(BackupCoordinator.RetentionNote) : "");
            });
        }
        catch (Exception ex) { _latestBackupReport = null; ShowBackupError(BackupSummary, ex); }
    }

    private string? PickBackupFolder(string title)
    {
        var picker = new OpenFolderDialog { Title = T(title), Multiselect = false };
        return picker.ShowDialog(this) == true ? picker.FolderName : null;
    }

    private void AddBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PickBackupFolder("Klasör Ekle") is not { } path) return;
            var key = BackupWindows.SourceKey(path);
            if (!_backupSources.Contains(key, StringComparer.Ordinal)) _backupSources.Add(key);
            BackupEdited();
        }
        catch (Exception ex) { ShowBackupError(BackupActionStatus, ex); }
    }

    private void RemoveBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in BackupSources.SelectedItems.Cast<BackupFolderRow>()) _backupSources.Remove(item.Key);
        BackupEdited();
    }

    private void DefaultBackupFolders_Click(object sender, RoutedEventArgs e)
    {
        _backupSources = [.. BackupOptions.KnownSources];
        BackupEdited();
    }

    private void ChooseBackupTarget_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PickBackupFolder("Yedekleme hedefi") is not { } folder) return;
            _backupTarget = BackupWindows.StoreTarget(folder);
            BackupEdited();
        }
        catch (Exception ex) { ShowBackupError(BackupActionStatus, ex); }
    }

    private void ShowBackupError(TextBlock text, Exception ex) =>
        SetStatus(text, () => T("Dosya işlemi tamamlanamadı.") + " " + T(ex.Message));
}
