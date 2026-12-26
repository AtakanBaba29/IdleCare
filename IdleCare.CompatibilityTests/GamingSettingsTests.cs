using System.IO;
using System.Windows;
using System.Windows.Controls;
using IdleCare.Desktop;

internal static class GamingSettingsTests
{
    internal static void Run(Action<bool, string> check)
    {
        var dir = Directory.CreateTempSubdirectory("IdleCare-games-");
        const string dvr = @"Software\Microsoft\Windows\CurrentVersion\GameDVR";
        const string gameBar = @"Software\Microsoft\GameBar";
        const string config = @"System\GameConfigStore";
        var capture = (dvr, "HistoricalCaptureEnabled");
        var manual = (dvr, "AppCaptureEnabled");
        var bar = (config, "GameDVR_Enabled");
        var controller = (gameBar, "UseNexusForGameBarEnabled");
        var gameMode = (gameBar, "AutoGameModeEnabled");
        var registry = new Dictionary<(string, string), int> { [capture] = 1, [manual] = 1, [bar] = 0, [gameMode] = 1 };
        var writes = 0;
        bool deny = false;
        var games = new GamingSettings((key, name) => registry.TryGetValue((key, name), out var value) ? value : null,
            (key, name, value) =>
            {
                if (deny && (key, name) == controller) throw new UnauthorizedAccessException();
                writes++;
                if (value is int number) registry[(key, name)] = number;
                else registry.Remove((key, name));
            });
        var file = Path.Combine(dir.FullName, "settings.json");
        try
        {
            File.WriteAllText(file, """{"OyunModuAcikTut":true}""");
            var store = new SettingsStore(dir.FullName, games);
            var settings = store.LoadAsync().GetAwaiter().GetResult();
            void Save() => store.SaveAsync(settings).GetAwaiter().GetResult();
            check(!settings.ArkaPlanOyunKaydiniKapat && !settings.XboxGameBarKapat && settings.OyunModuAcikTut,
                "legacy profiles default to no game recording or Game Bar changes");
            Save();
            check(writes == 0 && registry[capture] == 1, "saving defaults leaves Windows unchanged");
            settings.ArkaPlanOyunKaydiniKapat = true;
            Save();
            check(registry[capture] == 0 && registry[manual] == 1 && !registry.ContainsKey(controller),
                "background game recording leaves manual recording and controller alone");
            settings.XboxGameBarKapat = true;
            Save();
            var loaded = new SettingsStore(dir.FullName, games).LoadAsync().GetAwaiter().GetResult();
            check(loaded.XboxGameBarKapat && loaded.ArkaPlanOyunKaydiniKapat && registry[manual] == 0
                && registry[controller] == 0 && registry[bar] == 0 && registry[gameMode] == 1, "Game Bar saved without changing Game Mode");
            var count = writes;
            Save();
            check(writes == count, "unchanged settings never overwrite backups");
            settings.ArkaPlanOyunKaydiniKapat = false;
            Save();
            check(registry[capture] == 1 && registry[manual] == 0, "independent recording rollback");
            store.SaveAsync(new MaintenanceSettings(), resetVersions: true).GetAwaiter().GetResult();
            check(registry.Count == 4 && registry[manual] == 1 && registry[bar] == 0 && !registry.ContainsKey(controller)
                && registry[gameMode] == 1, "reset restores original Game Bar settings including missing values");
            deny = true;
            var failed = false;
            settings = store.LoadAsync().GetAwaiter().GetResult();
            settings.XboxGameBarKapat = true;
            settings.ArkaPlanOyunKaydiniKapat = true;
            try { Save(); } catch (GamingSettingsException) { failed = true; }
            check(failed && registry.Count == 4 && registry[capture] == 1 && registry[manual] == 1
                && !store.LoadAsync().GetAwaiter().GetResult().XboxGameBarKapat, "denied Game Bar write rolls back both choices");
            deny = false;
            Save();
            registry[controller] = 1;
            settings.XboxGameBarKapat = false;
            settings.ArkaPlanOyunKaydiniKapat = false;
            Save();
            check(registry[controller] == 1 && registry[capture] == 1, "external changes take priority when restoring");
            bool diskError = false;
            try
            {
                games.Save(settings, new MaintenanceSettings { ArkaPlanOyunKaydiniKapat = true, XboxGameBarKapat = true },
                    () => throw new IOException("Full disk"));
            }
            catch (IOException) { diskError = true; }
            check(diskError && registry.Count == 5 && registry[capture] == 1 && registry[controller] == 1 && registry[manual] == 1,
                "failed profile save restores Windows preferences and backups");
            check(new MaintenanceSettings() is { XboxGameBarKapat: false, ArkaPlanOyunKaydiniKapat: false },
                "both new gaming options are opt-in on first run");

            var other = new SettingsStore(dir.FullName, games);
            var stale = other.LoadAsync().GetAwaiter().GetResult();
            settings.ArkaPlanOyunKaydiniKapat = true;
            settings.XboxGameBarKapat = true;
            Save();
            var writesAfterOptIn = writes;
            stale.BostaDakika = 21;
            other.SaveAsync(stale).GetAwaiter().GetResult();
            check(writes == writesAfterOptIn && registry[capture] == 0 && registry[manual] == 0
                && store.LoadAsync().GetAwaiter().GetResult() is
                    { ArkaPlanOyunKaydiniKapat: true, XboxGameBarKapat: true, BostaDakika: 21 },
                "an unrelated save in another window must not undo gaming preferences");
            stale.XboxGameBarKapat = false;
            other.SaveAsync(stale).GetAwaiter().GetResult();
            check(registry[capture] == 0 && registry[manual] == 1 && registry[controller] == 1,
                "the merged window can still undo an explicit Game Bar choice independently");
            var afterRestore = writes;
            settings.BostaDakika = 25;
            Save();
            check(writes == afterRestore && !settings.XboxGameBarKapat && registry[manual] == 1,
                "an older window cannot silently reapply a restored Game Bar setting");
        }
        finally
        {
            File.Delete(file);
            dir.Delete();
        }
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
        window.BuildGamingSettings();
        var boxes = Children(window.SystemSettingsPanel).OfType<CheckBox>().ToArray();
        check(boxes.Length == 3 && boxes.All(b => b.IsChecked == false && b.IsEnabled), "WPF Game Bar and recording default off");
        boxes[1].IsChecked = true;
        check(window.TryReadSettingsFromUi(out var recording) && recording.ArkaPlanOyunKaydiniKapat
            && !recording.XboxGameBarKapat && !recording.OyunModuAcikTut, "WPF background recording selection is independent");
        boxes[1].IsChecked = false;
        boxes[2].IsChecked = true;
        check(window.TryReadSettingsFromUi(out var bar) && !bar.ArkaPlanOyunKaydiniKapat
            && bar.XboxGameBarKapat && !bar.OyunModuAcikTut, "WPF Game Bar selection is independent");
        boxes[2].IsChecked = false;
        foreach (var lang in new[] { "en-US", "ru-RU" })
            check(boxes.All(b => UiTranslations.Translate((string)b.Content, lang) != (string)b.Content), "game recording labels translated " + lang);
    }
}
