using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace IdleCare.Desktop;

internal static class UpdateTable
{
    internal static DataGridTextColumn Column(string title, string property, DataGridLength width, double minimum)
    {
        var binding = new Binding(property);
        var cell = new Style(typeof(TextBlock));
        cell.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        cell.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(8, 0, 4, 0)));
        cell.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        cell.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, binding));
        return new DataGridTextColumn { Header = title, Binding = binding, Width = width, MinWidth = minimum, ElementStyle = cell, IsReadOnly = true };
    }
}
