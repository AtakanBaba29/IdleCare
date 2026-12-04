using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace IdleCare.Desktop;

internal sealed class UpdatePreviewRow
{
    public bool Selected { get; set; } = true;
    public string Name { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Current { get; init; } = string.Empty;
    public string Available { get; init; } = string.Empty;
}

internal sealed class UpdatePreviewWindow : Window
{
    private readonly ObservableCollection<UpdatePreviewRow> _rows;
    private DataGrid? _grid;

    public IReadOnlyList<string> SelectedPackageIds => _rows.Where(row => row.Selected).Select(row => row.Id).ToArray();

    public UpdatePreviewWindow(Window owner, IEnumerable<InstalledAppEntry> apps, string notice, string language)
    {
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = UiTranslations.Translate("Güncelleme Önizlemesi", language);
        Width = 800;
        Height = 540;
        MinWidth = 650;
        MinHeight = 420;
        Background = System.Windows.Media.Brushes.White;
        _rows = new ObservableCollection<UpdatePreviewRow>(apps.Select(app => new UpdatePreviewRow
        {
            Selected = app.Update,
            Name = app.Name,
            Id = app.Id,
            Current = app.Version,
            Available = app.Available
        }));

        var layout = new DockPanel { Margin = new Thickness(18) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        header.Children.Add(new TextBlock
        {
            Text = UiTranslations.Translate("Yüklenecek güncellemeleri gözden geçir; istemediklerinin işaretini kaldır.", language),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        if (!string.IsNullOrWhiteSpace(notice))
            header.Children.Add(new TextBlock
            {
                Text = notice,
                Margin = new Thickness(0, 8, 0, 0),
                Foreground = System.Windows.Media.Brushes.DarkGoldenrod,
                TextWrapping = TextWrapping.Wrap
            });
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = UiTranslations.Translate("İptal", language), Width = 100, Height = 34, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        cancel.Click += (_, _) => DialogResult = false;
        var update = new Button { Content = UiTranslations.Translate("Seçilenleri Güncelle", language), Width = 190, Height = 34, IsDefault = true, Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(233, 245, 238)), Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(35, 105, 60)) };
        update.Click += (_, _) =>
        {
            _grid?.CommitEdit(DataGridEditingUnit.Cell, true);
            _grid?.CommitEdit(DataGridEditingUnit.Row, true);
            DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(update);
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);

        _grid = new DataGrid
        {
            ItemsSource = _rows,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            SelectionMode = DataGridSelectionMode.Extended,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            AlternatingRowBackground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(247, 249, 252))
        };
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = UiTranslations.Translate("Güncelle", language), Binding = new Binding(nameof(UpdatePreviewRow.Selected)) { Mode = BindingMode.TwoWay }, Width = 75 });
        _grid.Columns.Add(new DataGridTextColumn { Header = UiTranslations.Translate("Uygulama Adı", language), Binding = new Binding(nameof(UpdatePreviewRow.Name)), IsReadOnly = true, Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(new DataGridTextColumn { Header = UiTranslations.Translate("Mevcut Sürüm", language), Binding = new Binding(nameof(UpdatePreviewRow.Current)), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(new DataGridTextColumn { Header = UiTranslations.Translate("Yeni Sürüm", language), Binding = new Binding(nameof(UpdatePreviewRow.Available)), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(new DataGridTextColumn { Header = UiTranslations.Translate("Paket Kimliği", language), Binding = new Binding(nameof(UpdatePreviewRow.Id)), IsReadOnly = true, Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        layout.Children.Add(_grid);
        Content = layout;
    }
}
