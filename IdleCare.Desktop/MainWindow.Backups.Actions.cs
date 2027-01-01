using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace IdleCare.Desktop;

public partial class MainWindow
{
    private void BackupCancel_Click(object sender, RoutedEventArgs e) => _backupOperation?.Cancel();

    private async Task WithBackupControlsAsync(Func<CancellationToken, Task> work)
    {
        if (_backupOperation != null) return;
        if (_maintenanceDialogActive || _maintenanceRunning || HasElevatedMaintenanceWorker || _waitingToExit ||
            MonitorStatusReader.IsMaintenanceRunning() || MonitorStatusReader.IsRestartPending())
        {
            SetStatus(BackupActionStatus, "Bakım veya yeniden başlatma tamamlandığında tekrar deneyin.");
            return;
        }
        using var cancellation = new CancellationTokenSource();
        _backupOperation = cancellation;
        BackupBar.IsIndeterminate = true;
        RefreshBackupButtons();
        try
        {
            await WithMaintenanceControlsLockedAsync(async () =>
            {
                using var reservation = await Task.Run(MaintenanceService.Gate.ReserveFiles, cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                await work(cancellation.Token);
            }, BackupActionStatus);
        }
        catch (OperationCanceledException) { SetStatus(BackupActionStatus, "İşlem iptal edildi."); }
        catch (Exception ex) { ShowBackupError(BackupActionStatus, ex); }
        finally
        {
            _backupOperation = null;
            BackupBar.IsIndeterminate = false;
            RefreshBackupButtons();
        }
    }

    private async void BackupNow_Click(object sender, RoutedEventArgs e)
    {
        if (FullProtection.IsChecked != true || !TryReadBackupSettings(new())) return;
        if (BackupSettingsChanged())
        {
            SetStatus(BackupActionStatus, "Önce yedekleme ayarlarını kaydedin.");
            SaveSettingsButton.Focus();
            return;
        }
        var options = CurrentBackupOptions();
        await WithBackupControlsAsync(async token =>
        {
            SetStatus(BackupActionStatus, "Dosyalar denetleniyor…");
            var lastUpdate = 0L;
            void Update(BackupProgress progress)
            {
                var now = Environment.TickCount64;
                if (now - lastUpdate < 200 && (progress.Total == 0 || progress.Processed < progress.Total)) return;
                lastUpdate = now;
                Dispatcher.InvokeAsync(() =>
                {
                    if (_backupOperation?.Token != token || token.IsCancellationRequested) return;
                    BackupBar.IsIndeterminate = progress.Total <= 0;
                    BackupBar.Maximum = Math.Max(1, progress.Total);
                    BackupBar.Value = progress.Processed;
                    SetStatus(BackupActionStatus, () => string.Format(T("İşlenen dosyalar {0}/{1}   ·   Kopyalanan {2}"),
                        progress.Processed, progress.Total, MaintenanceResult.FormatBytes(progress.BytesCopied)));
                });
            }
            var report = await RunBackupNowAsync(options, Update, token);
            if (options.Target == _backupTarget) RefreshBackupReport(options, report);
            SetStatus(BackupActionStatus, report.Success
                ? "Dosya yedeği doğrulandı."
                : "Yedek eksik. Ayrıntılar için raporu açın.");
        });
    }

    private void BackupReport_Click(object sender, RoutedEventArgs e)
    {
        ReloadBackupReport();
        if (_latestBackupReport is not { } report) return;
        var view = new Window
        {
            Owner = this, Title = T("Yedekleme raporu"), Width = 800, Height = 540,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        FitWindow(view);
        var layout = new DockPanel { Margin = new Thickness(16) };
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12),
            Text = string.Format(CultureInfo.GetCultureInfo(_settings.Language),
                T("Son deneme {0:g}   ·   Kopyalanan {1:N0}   ·   Değişmeyen {2:N0}"),
                report.Attempt.ToLocalTime(), report.Copied, report.Reused) };
        DockPanel.SetDock(summary, Dock.Top);
        layout.Children.Add(summary);
        var filter = new ComboBox { MinHeight = 32, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(filter, Dock.Top);
        layout.Children.Add(filter);
        var close = new Button { Content = T("Kapat"), IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(close, Dock.Bottom);
        layout.Children.Add(close);
        var rows = new ListBox();
        layout.Children.Add(rows);
        var groups = new[] { ("Yedeklenemeyen dosyalar ve hatalar", report.Failed),
            ("Yalnızca bulutta", report.Cloud), ("İzlenmeyen bağlantılar", report.Links) };
        foreach (var (name, files) in groups) filter.Items.Add($"{T(name)}  ({files.Count:N0})");
        string LocalizeRow(string value)
        {
            // A filename can contain a word that is also a translation key.
            if (!Path.IsPathFullyQualified(value)) return T(value);
            var split = value.LastIndexOf(" · ", StringComparison.Ordinal);
            return split < 0 || filter.SelectedIndex != 0 ? value : value[..(split + 3)] + T(value[(split + 3)..]);
        }
        filter.SelectionChanged += (_, _) =>
        {
            if (filter.SelectedIndex >= 0)
                rows.ItemsSource = groups[filter.SelectedIndex].Item2.Select(LocalizeRow).ToArray();
        };
        filter.SelectedIndex = Math.Max(0, Array.FindIndex(groups, group => group.Item2.Count > 0));
        view.Content = layout;
        view.ShowDialog();
    }

    internal static string RestoreSummary(string language, int restored, int skipped, int errors, bool cancelled)
    {
        var counts = string.Format(UiTranslations.Translate("Geri yüklenen {0}   ·   Atlanan {1}   ·   Hata {2}", language),
            restored, skipped, errors);
        return cancelled ? UiTranslations.Translate("İşlem iptal edildi.", language) + " " + counts : counts;
    }

    private async void RestoreFiles_Click(object sender, RoutedEventArgs e)
    {
        var options = CurrentBackupOptions();
        await WithBackupControlsAsync(async token =>
        {
            SetStatus(BackupActionStatus, "Yedekler okunuyor…");
            FileBackupStore.RecoverySet? recovery = null;
            List<BackupSnapshot> backups;
            if (ReferenceEquals(sender, RestoreFromDisk))
            {
                if (IsAdministrator()) throw new InvalidOperationException("Diskten yedek açmak için IdleCare’i normal yetkiyle başlatın.");
                var open = new OpenFileDialog { Title = T("Tarihli yedek listesini seçin"), Filter = "IdleCare (*.json)|*.json" };
                if (open.ShowDialog(this) != true || PickBackupFolder("Dosyaların çıkarılacağı klasörü seçin") is not { } folder)
                    throw new OperationCanceledException();
                var manifest = open.FileName;
                recovery = await Task.Run(() => new FileBackupStore.RecoverySet(manifest, folder), token);
                backups = [recovery.Snapshot];
            }
            else backups = await Task.Run(() => FileBackupStore.List(options), token);
            token.ThrowIfCancellationRequested();
            if (backups.Count == 0)
            {
                SetStatus(BackupActionStatus, "Bu hedefte geri yüklenebilecek dosya bulunamadı.");
                return;
            }
            if (!await CanShowDialogAsync(token)) return;
            var picker = new BackupRestoreWindow(this, backups, _settings.Language, recovery?.Folder);
            if (picker.ShowDialog() != true || _waitingToExit || picker.Snapshot is not { } selected)
            {
                SetStatus(BackupActionStatus, "İşlem iptal edildi.");
                return;
            }
            var session = recovery == null
                ? await Task.Run(() => new FileBackupStore.RestoreSession(options, selected.Id), token) : null;
            var errors = new List<string>();
            int restored = 0, skipped = 0;
            bool cancelled = false;
            BackupBar.IsIndeterminate = false;
            BackupBar.Maximum = picker.Files.Length;
            BackupBar.Value = 0;
            SetStatus(BackupActionStatus, "Dosyalar geri yükleniyor…");
            foreach (var file in picker.Files)
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (recovery is not null)
                    {
                        await Task.Run(() => MaintenanceService.ExecuteFileOperation(() =>
                        {
                            recovery.Recover(file, token);
                            return true;
                        }), token);
                        restored++;
                        continue;
                    }
                    var destination = BackupRestoreWindow.Destination(file.OriginalPath, picker.Folder);
                    var overwrite = false;
                    var conflict = await Task.Run(() => BackupRestoreWindow.ConflictAt(destination), token);
                    if (conflict != BackupRestoreWindow.Conflict.None)
                    {
                        if (!await CanShowDialogAsync(token)) throw new OperationCanceledException();
                        var choice = BackupRestoreWindow.ConfirmConflict(this, destination, conflict, T);
                        if (choice == BackupRestoreWindow.Choice.Cancel) throw new OperationCanceledException();
                        if (choice == BackupRestoreWindow.Choice.Skip) { skipped++; continue; }
                        if (choice == BackupRestoreWindow.Choice.Copy)
                            destination = await Task.Run(() => BackupRestoreWindow.UnusedPath(destination, token), token);
                        overwrite = choice == BackupRestoreWindow.Choice.Replace;
                    }
                    // Only a conflict or an elevation prompt needs a visible window.
                    await RestoreBackupFileAsync(session!, options, selected, file, destination, overwrite, token);
                    restored++;
                }
                catch (OperationCanceledException) { cancelled = true; break; }
                catch (MaintenanceBlockedException ex)
                {
                    errors.Add(T(ex.Message));
                    cancelled = true;
                    break;
                }
                catch (Exception ex) { errors.Add(file.OriginalPath + Environment.NewLine +
                    T(ex is UnauthorizedAccessException ? BackupCoordinator.AccessNote : ex.Message)); }
                finally { BackupBar.Value++; }
            }
            int errorCount = errors.Count;
            SetStatus(BackupActionStatus, () => RestoreSummary(_settings.Language, restored, skipped, errorCount, cancelled));
            if (errorCount != 0 && !token.IsCancellationRequested && await CanShowDialogAsync(token))
                MessageBox.Show(this, string.Join(Environment.NewLine, errors.Take(3)),
                    T("Dosya işlemi tamamlanamadı."), MessageBoxButton.OK, MessageBoxImage.Warning);
        });
    }
}
