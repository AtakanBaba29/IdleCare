using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace IdleCare.Desktop;

public partial class MainWindow
{
    private readonly Dictionary<string, (DockPanel Panel, TextBlock Change, Button Undo)> _editHints = new();

    private void AddEditorWithUndo(Panel host, string name, FrameworkElement row)
    {
        var group = new StackPanel();
        group.SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = row });
        group.Children.Add(row);
        var hint = new DockPanel { Margin = new Thickness(6, 0, 6, 8), Visibility = Visibility.Collapsed };
        var undo = new Button { Content = "Geri al", MinHeight = 26, Padding = new Thickness(9, 1, 9, 1) };
        var editor = _settingEditors[name];
        undo.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled)) { Source = editor });
        undo.Click += (_, _) =>
        {
            if (!_savedEditorValues.TryGetValue(name, out var saved)) return;
            switch (editor)
            {
                case CheckBox check: check.IsChecked = bool.Parse(saved); break;
                case ComboBox combo: combo.SelectedValue = saved; break;
                case TextBox input: input.Text = saved; break;
            }
            editor.Focus();
        };
        DockPanel.SetDock(undo, Dock.Right);
        hint.Children.Add(undo);
        var change = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        hint.Children.Add(change);
        _editHints.Add(name, (hint, change, undo));
        group.Children.Add(hint);
        host.Children.Add(group);
    }

    private void RefreshEditHints()
    {
        LanguageChangePanel.Visibility = _languageBeforeChange is null ? Visibility.Collapsed : Visibility.Visible;
        if (_languageBeforeChange is not null && LanguageCombo.SelectedItem is ComboBoxItem selected)
        {
            var previous = LanguageCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, _languageBeforeChange));
            LanguageChangeText.Text = $"{previous?.Content ?? _languageBeforeChange} → {selected.Content}";
        }
        foreach (var (name, hint) in _editHints)
        {
            var editor = _settingEditors[name];
            var current = EditorValue(editor);
            if (!_savedEditorValues.TryGetValue(name, out var saved) || saved == current)
            {
                hint.Panel.Visibility = Visibility.Collapsed;
                continue;
            }
            string Display(string value)
            {
                if (editor is CheckBox) return T(value == bool.TrueString ? "Açık" : "Kapalı");
                if (editor is ComboBox combo)
                    return combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, value))?.Content?.ToString() ?? value;
                if (string.IsNullOrWhiteSpace(value)) return T("Boş");
                var unit = SettingUnit(name);
                return unit.Length == 0 ? value : unit == "%" && _settings.Language == "tr-TR" ? "%" + value : value + " " + T(unit);
            }
            hint.Change.Text = Display(saved) + " → " + Display(current);
            hint.Undo.Content = T("Geri al");
            AutomationProperties.SetName(hint.Undo, T("Geri al") + " · " + T(SettingLabel(name)));
            hint.Panel.Visibility = Visibility.Visible;
        }
    }
}
