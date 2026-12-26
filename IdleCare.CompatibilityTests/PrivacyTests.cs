using IdleCare.Desktop;
using System.Windows;
using System.Windows.Controls;
using static IdleCare.Desktop.DiagTrackPrivacy;

internal static class PrivacyTests
{
    private sealed class Fake(State initial) : IPlatform
    {
        public State Current = initial;
        public State? Backup { get; private set; }
        public bool Managed;
        public bool FailStop, FailBackup, FailStart;
        public int Writes;
        public Status Inspect() => new(Current, Backup, Managed);
        public void Save(State? value)
        {
            Writes++;
            if (FailBackup) throw new UnauthorizedAccessException();
            Backup = value;
        }
        public void Configure(Startup mode)
        {
            Writes++;
            Current = Current with { Mode = mode };
        }
        public void Run(bool running)
        {
            Writes++;
            if (running ? FailStart : FailStop) throw new InvalidOperationException();
            Current = Current with { Running = running };
        }
    }

    internal static void Run(Action<bool, string> check)
    {
        var off = new State(Startup.Disabled, false);
        var disabled = new Fake(off);
        check(!disabled.Inspect().CanDisable && !disabled.Inspect().CanRestore
            && Change(disabled, false) == Result.Unchanged && Change(disabled, true) == Result.Unchanged
            && disabled.Writes == 0, "privacy never re-enables an already disabled service");
        foreach (var mode in new[] { Startup.Automatic, Startup.Delayed, Startup.Manual })
        foreach (var running in new[] { false, true })
        {
            var before = new State(mode, running);
            var service = new Fake(before);
            check(service.Inspect().CanDisable && service.Writes == 0 && !service.Inspect().CanRestore,
                $"privacy inspection is read-only {before}");
            check(Change(service, false) == Result.Success && service.Current == off && service.Backup == before
                && service.Inspect().CanRestore, $"privacy stores the exact startup and running state {before}");
            check(Change(service, false) == Result.Unchanged && service.Backup == before, "duplicate disable does not erase backup");
            check(Change(service, true) == Result.Success && service.Current == before && service.Backup is null,
                $"privacy restores exactly {before}");
        }
        var active = new State(Startup.Delayed, true);
        var managed = new Fake(active) { Managed = true };
        check(Change(managed, false) == Result.Managed && managed.Writes == 0, "privacy respects managed diagnostic preferences");
        var denied = new Fake(active) { FailBackup = true };
        check(Change(denied, false) == Result.Failed && denied.Current == active, "no privacy change if backup cannot be written");
        var busy = new Fake(active) { FailStop = true };
        check(Change(busy, false) == Result.Failed && busy.Current == active && busy.Backup is null,
            "failed stop restores the previous configuration");
        var restart = new Fake(active) { FailStart = true };
        Change(restart, false);
        check(Change(restart, true) == Result.Failed && restart.Current == off && restart.Backup == active,
            "failed restore retains the snapshot for another attempt");
        restart.Current = new(Startup.Manual, false);
        var writes = restart.Writes;
        check(Change(restart, true) == Result.Unchanged && restart.Writes == writes, "never restore over an external service change");
        check(!TryParseWorker(["--privacy-diagtrack", "other", WindowsContext.CurrentUserSid()], out _)
            && !TryParseWorker(["--privacy-diagtrack", "disable", "invalid"], out _)
            && !TryParseWorker(["--privacy-diagtrack", "restore", WindowsContext.CurrentUserSid(), "other"], out _)
            && TryParseWorker(["--privacy-diagtrack", "restore", WindowsContext.CurrentUserSid()], out var restore) && restore,
            "privacy worker accepts only fixed actions for the same Windows account");
    }

    internal static void CheckControls(MainWindow window, Action<bool, string> check)
    {
        static IEnumerable<DependencyObject> Children(DependencyObject parent)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            {
                yield return child;
                foreach (var next in Children(child)) yield return next;
            }
        }
        var disabled = new Fake(new(Startup.Disabled, false));
        var panel = window.PrivacyCard(disabled.Inspect);
        var buttons = Children(panel).OfType<Button>().ToArray();
        var disable = buttons.Single(b => b.Content.ToString()!.Contains("DiagTrack"));
        var restore = buttons.Single(b => b.Content.ToString() == "Önceki ayarı geri yükle");
        void Refresh() => buttons.Single(b => b.Content.ToString() == "Durumu yenile")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Refresh();
        check(disabled.Writes == 0 && !disable.IsEnabled && !restore.IsEnabled
            && Children(panel).OfType<TextBlock>().Any(text => text.Text.Contains("Devre dışı")),
            "privacy WPF default does not offer service changes when already disabled");
        disabled.Current = new(Startup.Automatic, true);
        Refresh();
        check(disable.IsEnabled && !restore.IsEnabled && disabled.Writes == 0, "privacy refresh never writes to Windows");
        Change(disabled, false);
        Refresh();
        check(!disable.IsEnabled && restore.IsEnabled, "privacy restore enabled only for an owned change");
        disabled.Managed = true;
        Refresh();
        check(!disable.IsEnabled && !restore.IsEnabled, "privacy controls locked for managed diagnostics");
        foreach (var language in new[] { "en-US", "ru-RU" })
            check(buttons.All(b => UiTranslations.Translate((string)b.Content, language) != (string)b.Content),
                "privacy buttons translated " + language);
    }
}
