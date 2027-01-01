using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;

namespace IdleCare.Desktop;

internal sealed class BackupRestoreWindow : Window
{
    internal BackupSnapshot? Snapshot { get; private set; }
    internal BackupEntry[] Files { get; private set; } = [];
    internal string? Folder { get; private set; }
    internal enum Choice { Cancel, Replace, Skip, Copy }
    internal enum Conflict { None, File, Folder }

    internal static Conflict ConflictAt(string path) =>
        File.Exists(path) ? Conflict.File : Directory.Exists(path) ? Conflict.Folder : Conflict.None;

    internal BackupRestoreWindow(Window owner, IReadOnlyList<BackupSnapshot> backups, string language, string? recoveryFolder = null)
    {
        Folder = recoveryFolder;
        string T(string text) => UiTranslations.Translate(text, language);
        Owner = owner;
        Title = T("Dosyaları Geri Yükle");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = 860;
        Height = 620;
        MainWindow.FitWindow(this);
        var panel = new DockPanel { Margin = new Thickness(14) };
        Content = panel;
        void DockItem(UIElement item, Dock side)
        {
            DockPanel.SetDock(item, side);
            panel.Children.Add(item);
        }
        var dates = new ComboBox { MinHeight = 32, Margin = new Thickness(0, 0, 0, 8) };
        var culture = CultureInfo.GetCultureInfo(language);
        foreach (var snapshot in backups.OrderByDescending(b => b.Created))
        {
            var caption = snapshot.Created.ToLocalTime().ToString("G", culture) + "   ·   " +
                string.Format(culture, T("{0:N0} dosya"), snapshot.Files.Count) +
                (snapshot.Complete ? "" : "   ·   " + T("Eksik yedek"));
            dates.Items.Add(new ComboBoxItem { Content = caption, Tag = snapshot });
        }
        DockItem(dates, Dock.Top);
        var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        searchRow.Children.Add(new TextBlock { Text = T("Dosya ara"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0) });
        var search = new TextBox();
        searchRow.Children.Add(search);
        DockItem(searchRow, Dock.Top);
        var grid = new DataGrid
        {
            IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
            SelectionUnit = DataGridSelectionUnit.FullRow, SelectionMode = DataGridSelectionMode.Extended,
            HeadersVisibility = DataGridHeadersVisibility.Column
        };
        grid.Columns.Add(new DataGridTextColumn { Header = T("Özgün dosya yolu"),
            Binding = new Binding(nameof(BackupEntry.OriginalPath)), Width = DataGridLength.SizeToCells, MinWidth = 260 });
        grid.Columns.Add(new DataGridTextColumn { Header = T("Bayt"),
            Binding = new Binding(nameof(BackupEntry.Size)) { StringFormat = "N0" }, MinWidth = 100 });
        var commands = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var start = new Button { Content = T("Dosyaları Geri Yükle"), IsEnabled = false, Style = (Style)FindResource("MonitorPrimaryButton") };
        commands.Children.Add(start);
        commands.Children.Add(new Button { Content = T("İptal"), IsCancel = true, Style = (Style)FindResource("MonitorButton") });
        DockItem(commands, Dock.Bottom);
        var destination = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 5) };
        DockItem(destination, Dock.Bottom);
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        Button ActionButton(string key, Action action)
        {
            var button = new Button { Content = T(key), Style = (Style)FindResource("MonitorButton") };
            button.Click += (_, _) => action();
            actions.Children.Add(button);
            return button;
        }
        void UpdateDestination()
        {
            var current = Folder == null ? T("Özgün konum") : Folder;
            if (grid.SelectedItems.Count == 1 && grid.SelectedItem is BackupEntry item)
            {
                try { current = Destination(item.OriginalPath, Folder); }
                catch (Exception) { start.IsEnabled = false; current = T("Dosya işlemi tamamlanamadı."); }
            }
            destination.Text = string.Format(culture, T("{0:N0} dosya seçildi   ·   Hedef {1}"), grid.SelectedItems.Count, current);
        }
        ActionButton("Tümünü Seç", grid.SelectAll);
        if (recoveryFolder == null)
        {
            ActionButton("Özgün konum", () => { Folder = null; UpdateDestination(); });
            ActionButton("Başka Klasöre", () =>
            {
                var picker = new OpenFolderDialog { Title = T("Başka Klasöre") };
                if (picker.ShowDialog(this) != true) return;
                Folder = picker.FolderName;
                UpdateDestination();
            });
        }
        else
            DockItem(new TextBlock { Text = T("Yalnızca güvendiğiniz yedekleri açın. Dosyalar yeni bir klasöre çıkarılır."),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) }, Dock.Top);
        DockItem(actions, Dock.Bottom);
        panel.Children.Add(grid);
        void Filter()
        {
            grid.UnselectAll();
            var query = search.Text.Trim();
            grid.ItemsSource = Snapshot?.Files.Where(f => f.OriginalPath.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
            start.IsEnabled = false;
            UpdateDestination();
        }
        dates.SelectionChanged += (_, _) =>
        {
            Snapshot = (dates.SelectedItem as ComboBoxItem)?.Tag as BackupSnapshot;
            Filter();
        };
        search.TextChanged += (_, _) => Filter();
        grid.SelectionChanged += (_, _) => { start.IsEnabled = grid.SelectedItems.Count > 0; UpdateDestination(); };
        start.Click += (_, _) =>
        {
            Files = grid.SelectedItems.Cast<BackupEntry>().ToArray();
            if (Files.Length > 0) DialogResult = true;
        };
        dates.SelectedIndex = 0;
    }

    // Preserve the original directory tree under an alternate destination. Two
    // selected files with the same basename must not silently replace each other.
    internal static string Destination(string original, string? folder)
    {
        if (!Path.IsPathFullyQualified(original) || original.StartsWith(@"\\?\") || original.StartsWith(@"\\.\") ||
            !string.Equals(original, Path.GetFullPath(original), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Dosya yolu geçersiz.");
        if (folder == null) return original;
        var root = Path.GetPathRoot(original)!;
        var prefix = root.StartsWith(@"\\", StringComparison.Ordinal)
            ? Path.Combine("Network", root.Trim('\\')) : root.Trim('\\').TrimEnd(':');
        var path = Path.GetFullPath(Path.Combine(folder, prefix, original[root.Length..].TrimStart('\\')));
        var boundary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!Path.EndsInDirectorySeparator(boundary)) boundary += Path.DirectorySeparatorChar;
        if (!path.StartsWith(boundary, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Dosya yolu geçersiz.");
        return path;
    }

    internal static string UnusedPath(string path, CancellationToken token)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var n = 2; n <= 10000; n++)
        {
            token.ThrowIfCancellationRequested();
            // Windows long-path support does not raise the 255 UTF-16 unit limit
            // for a single filename. Leave room for a growing conflict counter.
            var suffix = $" ({n})";
            var stem = name;
            var ending = extension;
            if (stem.Length == 0 || ending.Length + suffix.Length >= 255)
            {
                stem = Path.GetFileName(path);
                ending = "";
            }
            var length = Math.Min(stem.Length, 255 - suffix.Length - ending.Length);
            if (length > 0 && char.IsHighSurrogate(stem[length - 1])) length--;
            var candidate = Path.Combine(Path.GetDirectoryName(path)!, stem[..length] + suffix + ending);
            if (ConflictAt(candidate) == Conflict.None) return candidate;
        }
        throw new IOException("Dosya adı kullanılıyor.");
    }

    internal static Choice ConfirmConflict(Window owner, string destination, Conflict conflict, Func<string, string> translate)
    {
        var window = new Window
        {
            Owner = owner, Title = translate(conflict == Conflict.Folder ? "Aynı adda bir klasör var" : "Dosya zaten var"),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(SystemParameters.WorkArea.Width, 600), MaxHeight = SystemParameters.WorkArea.Height,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize
        };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = destination, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
        var actions = new WrapPanel();
        panel.Children.Add(actions);
        window.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var choice = Choice.Cancel;
        foreach (var (label, result) in new[] { ("Üzerine Yaz", Choice.Replace), ("İkisini de Sakla", Choice.Copy),
                     ("Atla", Choice.Skip), ("İptal", Choice.Cancel) })
        {
            if (result == Choice.Replace && conflict != Conflict.File) continue;
            var button = new Button { Content = translate(label), IsCancel = result == Choice.Cancel,
                Style = (Style)window.FindResource("MonitorButton") };
            if (result != Choice.Cancel)
                button.Click += (_, _) => { choice = result; window.DialogResult = true; };
            actions.Children.Add(button);
        }
        window.ShowDialog();
        return choice;
    }
}
