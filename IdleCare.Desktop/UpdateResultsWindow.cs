using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace IdleCare.Desktop;

internal sealed class UpdateResultRow
{
    public string Name { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Current { get; init; } = string.Empty;
    public string Available { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
}

internal sealed class UpdateResultsWindow : Window
{
    public bool RetryFailedRequested { get; private set; }

    public UpdateResultsWindow(Window owner, IEnumerable<AppUpdateOutcome> outcomes, string language)
    {
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = UiTranslations.Translate("Uygulama Güncelleme Sonuçları", language);
        Width = 1080;
        Height = 650;
        MinWidth = 850;
        MinHeight = 520;
        var latest = outcomes
            .GroupBy(outcome => outcome.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderBy(outcome => outcome.At).Last())
            .OrderBy(outcome => outcome.Status switch { "Failed" => 0, "RestartRequired" => 1, _ => 2 })
            .ThenBy(outcome => outcome.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(outcome => new UpdateResultRow
            {
                Name = outcome.Name,
                Id = outcome.Id,
                Current = outcome.CurrentVersion,
                Available = outcome.AvailableVersion,
                Status = TranslateStatus(outcome.Status, language),
                Detail = UiTranslations.Translate(outcome.Detail, language)
            })
            .ToArray();

        var layout = new DockPanel { Margin = new Thickness(18) };
        var summary = new TextBlock
        {
            Text = UiTranslations.Translate("Her uygulamanın sonucu ve varsa atlanma nedeni aşağıda.", language),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        };
        DockPanel.SetDock(summary, Dock.Top);
        layout.Children.Add(summary);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var close = new Button { Content = UiTranslations.Translate("Kapat", language), Width = 100, Height = 34, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        close.Click += (_, _) => DialogResult = false;
        buttons.Children.Add(close);
        if (latest.Any(row => row.Status == TranslateStatus("Failed", language)))
        {
            var retry = new Button
            {
                Content = UiTranslations.Translate("Başarısızları Yeniden Dene", language),
                Width = 220,
                Height = 34,
                IsDefault = true,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(233, 245, 238)),
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(35, 105, 60))
            };
            retry.Click += (_, _) => { RetryFailedRequested = true; DialogResult = true; };
            buttons.Children.Add(retry);
        }
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);

        var detailsPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        detailsPanel.Children.Add(new TextBlock
        {
            Text = UiTranslations.Translate("Ayrıntı", language),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        });
        var selectedDetails = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Height = 104,
            Padding = new Thickness(8),
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(247, 249, 252))
        };
        detailsPanel.Children.Add(selectedDetails);
        DockPanel.SetDock(detailsPanel, Dock.Bottom);
        layout.Children.Add(detailsPanel);

        var grid = new DataGrid
        {
            ItemsSource = latest,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            IsReadOnly = true,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            AlternatingRowBackground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(247, 249, 252))
        };
        var rowStyle = new Style(typeof(DataGridRow));
        rowStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 42d));
        grid.RowStyle = rowStyle;
        AddColumn(grid, UiTranslations.Translate("Uygulama Adı", language), nameof(UpdateResultRow.Name), 1.4);
        AddColumn(grid, UiTranslations.Translate("Durum", language), nameof(UpdateResultRow.Status), 0.8);
        AddColumn(grid, UiTranslations.Translate("Mevcut Sürüm", language), nameof(UpdateResultRow.Current), 0.8);
        AddColumn(grid, UiTranslations.Translate("Yeni Sürüm", language), nameof(UpdateResultRow.Available), 0.8);
        AddColumn(grid, UiTranslations.Translate("Ayrıntı", language), nameof(UpdateResultRow.Detail), 2.4);
        grid.SelectionChanged += (_, _) => selectedDetails.Text = grid.SelectedItem is UpdateResultRow row ? row.Detail : string.Empty;
        grid.SelectedItem = latest.FirstOrDefault(row => row.Status == TranslateStatus("Failed", language))
            ?? latest.FirstOrDefault(row => row.Status == TranslateStatus("RestartRequired", language))
            ?? latest.FirstOrDefault();
        layout.Children.Add(grid);
        Content = layout;
    }

    private static void AddColumn(DataGrid grid, string title, string property, double starWidth)
    {
        var column = new DataGridTextColumn { Header = title, Binding = new Binding(property), Width = new DataGridLength(starWidth, DataGridLengthUnitType.Star) };
        if (property == nameof(UpdateResultRow.Detail))
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 44d));
            style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(property)));
            column.ElementStyle = style;
        }
        grid.Columns.Add(column);
    }

    private static string TranslateStatus(string status, string language)
    {
        if (language == "tr-TR")
            return status switch
            {
                "Updated" => "Güncellendi",
                "Failed" => "Başarısız",
                "RestartRequired" => "Yeniden başlatma gerekli",
                "Skipped" => "Atlandı",
                "NotAvailable" => "Artık listede değil",
                _ => status
            };

        return UiTranslations.Translate(status, language);
    }
}

