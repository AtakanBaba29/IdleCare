using System.IO;
using System.Windows;
using IdleCare.Desktop;

internal static class BackupUiTests
{
    internal static void CheckControls(MainWindow window, Action<bool, string> check)
    {
        var baseline = new MaintenanceSettings();
        window.ApplyBackupSettings(baseline);
        check(window.StandardProtection.IsChecked == true && window.FullProtection.IsChecked == false &&
            window.BackupOptionsPanel.Visibility == Visibility.Collapsed && !window.BackupNow.IsEnabled,
            "WPF starts in Standard with file copying off");
        check(window.MainTabs.Items.Count == window.SectionPicker.Items.Count &&
            window.MainTabs.Items.IndexOf(window.BackupTab) == 3, "full and compact navigation include the backup tab");
        window.FullProtection.IsChecked = true;
        check(window.BackupOptionsPanel.Visibility == Visibility.Visible && window.BackupSources.Items.Count == 5 &&
            window.BackupKeep.Text == "5", "Full offers all five known folders and a five-version default");
        // Inactive tab with synthetic paths. Never query the filesystem or start a backup.
        var draft = new MaintenanceSettings
        {
            Backup = new() { Enabled = true, Sources = ["PublicDesktop", @"C:\örnek"], Target = @"\\example.invalid\paylaşım", Keep = 12 }
        };
        window.ApplyBackupSettings(draft);
        var copy = new MaintenanceSettings();
        check(window.TryReadBackupSettings(copy) && copy.Backup.Enabled && copy.Backup.Keep == 12 &&
            copy.Backup.Target == draft.Backup.Target && copy.Backup.Sources.SequenceEqual(draft.Backup.Sources),
            "WPF round-trips network targets and Turkish source paths");
        var reports = Directory.CreateTempSubdirectory("IdleCare-ReportUI-");
        try
        {
            var now = DateTimeOffset.UtcNow;
            window.ReloadBackupReport(reports.FullName);
            check(!window.BackupReportButton.IsEnabled, "no stale report button for an empty target history");
            window.BackupKeep.Text = "19";
            BackupCoordinator.Record(draft.Backup, new(now, now, [], [], [], 1, 0, FailedFileCount: 0), reports.FullName);
            window.ReloadBackupReport(reports.FullName);
            var first = window.BackupSummary.Text;
            check(window.BackupReportButton.IsEnabled && first.Contains('0'), "a background backup enables its report");
            BackupCoordinator.Record(draft.Backup, new(now.AddSeconds(1), null, ["locked"], [], [], 0, 0,
                FailedFileCount: 37), reports.FullName);
            window.ReloadBackupReport(reports.FullName);
            check(first != window.BackupSummary.Text && window.BackupSummary.Text.Contains("37") &&
                window.BackupKeep.Text == "19" && window.FullProtection.IsChecked == true,
                "background report replaces old counts without resetting unsaved protection settings");
        }
        finally { reports.Delete(true); }
        window.StandardProtection.IsChecked = true;
        check(window.TryReadBackupSettings(copy) && !copy.Backup.Enabled && copy.Backup.Target == draft.Backup.Target &&
            window.RestoreFiles.IsEnabled, "switching back to Standard preserves access to previous backups");
        window.ApplyBackupSettings(baseline);

        var original = @"C:\a\özgeçmiş.docx";
        var second = @"D:\a\özgeçmiş.docx";
        var folder = @"E:\Geri";
        check(BackupRestoreWindow.Destination(@"\\server\share\a\b.txt", folder) == @"E:\Geri\Network\server\share\a\b.txt",
            "alternate UNC restore retains share and original relative path inside the selected folder");
        check(BackupRestoreWindow.Destination(original, null) == original &&
            BackupRestoreWindow.Destination(original, folder) == @"E:\Geri\C\a\özgeçmiş.docx" &&
            BackupRestoreWindow.Destination(original, folder) != BackupRestoreWindow.Destination(second, folder),
            "an alternate restore destination distinguishes matching names from different volumes");
        try
        {
            BackupRestoreWindow.Destination(@"C:\Dizin\..\Dosya", folder);
            check(false, "noncanonical restore path blocked");
        }
        catch (InvalidDataException) { check(true, "noncanonical restore path blocked"); }
        foreach (var language in new[] { "en-US", "ru-RU" })
            foreach (var label in new[] { "Yedekleme ve Geri Yükleme", "Standart", "Tam", "Dosyaları Geri Yükle", "Yalnızca bulutta", "Diskten Yedek Aç", "Aynı adda bir klasör var" })
                check(UiTranslations.Translate(label, language) != label, "backup UI translation " + language + " " + label);

        // Construct the real picker without showing an editor or running any worker.
        var host = new Window();
        _ = new System.Windows.Interop.WindowInteropHelper(host).EnsureHandle();
        try
        {
            var latest = new BackupSnapshot("test", DateTimeOffset.UtcNow, [new(original, 12, "test", "test")]);
            foreach (var language in new[] { "tr-TR", "en-US", "ru-RU" })
            {
                var partial = MainWindow.RestoreSummary(language, 3, 1, 2, true);
                var completed = MainWindow.RestoreSummary(language, 3, 1, 2, false);
                check(partial == UiTranslations.Translate("İşlem iptal edildi.", language) + " " + completed &&
                    completed.Contains('3') && completed.Contains('1') && completed.Contains('2'),
                    "partial restore preserves actual counts and reports cancellation " + language);
                var picker = new BackupRestoreWindow(host, [latest with { Created = latest.Created.AddDays(-1) }, latest], language);
                check(picker.Title == UiTranslations.Translate("Dosyaları Geri Yükle", language) &&
                    ReferenceEquals(picker.Snapshot, latest) && picker.Files.Length == 0 && picker.Folder == null,
                    "restore picker starts with the newest date and no implicit file selection " + language);
                picker.Close();
                var portable = new BackupRestoreWindow(host, [latest], language, folder);
                check(portable.Folder == folder, "external recovery starts at the isolated folder " + language);
                portable.Close();
            }
        }
        finally { host.Close(); }
    }
}
