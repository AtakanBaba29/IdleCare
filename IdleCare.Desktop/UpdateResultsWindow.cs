using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace IdleCare.Desktop;

internal sealed class UpdateResultRow
{
    public required AppUpdateOutcome Outcome { get; init; }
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
        : this(owner, outcomes, language, false) { }

    public UpdateResultsWindow(Window owner, IEnumerable<AppUpdateOutcome> outcomes, string language, bool cancelled)
    {
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = UiTranslations.Translate("Uygulama Güncelleme Sonuçları", language);
        Background = (System.Windows.Media.Brush)FindResource("PageBrush");
        Width = 1080;
        Height = 650;
        MinWidth = 850;
        MinHeight = 520;
        var totals = new AppUpdateSummary(outcomes);
        var latest = totals.Latest
            .OrderBy(outcome => outcome.Status switch { "Failed" => 0, "ApplicationOpenRequired" => 1, "WindowsRestartRequired" or "RestartRequired" => 2, _ => 3 })
            .ThenBy(outcome => outcome.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(outcome => new UpdateResultRow
            {
                Outcome = outcome,
                Name = outcome.Name,
                Id = outcome.Id,
                Current = outcome.CurrentVersion,
                Available = outcome.AvailableVersion,
                Status = TranslateStatus(outcome.Status, language),
                Detail = UiTranslations.Translate(outcome.Detail, language)
                    + Environment.NewLine + UiTranslations.Translate("Paket Kimliği", language) + ": " + outcome.Id
                    + (string.IsNullOrEmpty(outcome.Source) ? "" : Environment.NewLine + UiTranslations.Translate("Kaynak", language) + ": " + outcome.Source)
            })
            .ToArray();

        var layout = new DockPanel { Margin = new Thickness(18) };
        var summary = new TextBlock
        {
            Text = UiTranslations.Translate(cancelled ? "Güncelleme iptal edildi. İptale kadar sonucu alınan uygulamalar aşağıda." : "Her uygulamanın sonucu ve varsa atlanma nedeni aşağıda.", language),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        };
        if (!cancelled && latest.Length > 0)
        {
            var updated = totals.Updated;
            var caption = UiTranslations.Translate("Güncellenen", language);
            summary.Inlines.Add(new System.Windows.Documents.Run($"     {caption} {AppBatchProgress.Ratio(updated, latest.Length, language)}")
            {
                FontSize = 12,
                Foreground = System.Windows.Media.Brushes.Teal
            });
        }
        DockPanel.SetDock(summary, Dock.Top);
        layout.Children.Add(summary);

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var close = new Button { Content = UiTranslations.Translate("Kapat", language), MinWidth = 78, MinHeight = 34, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        close.Click += (_, _) => DialogResult = false;
        var copy = new Button
        {
            Content = UiTranslations.Translate("Hata Ayrıntısını Kopyala", language),
            MinHeight = 34, Margin = new Thickness(0, 0, 8, 0)
        };
        if (latest.Any(row => row.Outcome.Status is "Failed" or "Unverified")) buttons.Children.Add(copy);
        buttons.Children.Add(close);
        if (!cancelled && latest.Any(row => row.Outcome.Status == "Failed"))
        {
            var retry = new Button
            {
                Content = UiTranslations.Translate("Başarısızları Yeniden Dene", language),
                MinHeight = 34,
                IsDefault = true,
                Style = (Style)FindResource("PrimaryButton")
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
        grid.Columns.Add(UpdateTable.Column(UiTranslations.Translate("Uygulama Adı", language), nameof(UpdateResultRow.Name), new DataGridLength(1.4, DataGridLengthUnitType.Star), 145));
        grid.Columns.Add(UpdateTable.Column(UiTranslations.Translate("Durum", language), nameof(UpdateResultRow.Status), new DataGridLength(1.3, DataGridLengthUnitType.Star), 150));
        grid.Columns.Add(UpdateTable.Column(UiTranslations.Translate("Mevcut Sürüm", language), nameof(UpdateResultRow.Current), new DataGridLength(0.9, DataGridLengthUnitType.Star), 120));
        grid.Columns.Add(UpdateTable.Column(UiTranslations.Translate("Yeni Sürüm", language), nameof(UpdateResultRow.Available), new DataGridLength(0.9, DataGridLengthUnitType.Star), 118));
        grid.Columns.Add(UpdateTable.Column(UiTranslations.Translate("Ayrıntı", language), nameof(UpdateResultRow.Detail), new DataGridLength(2, DataGridLengthUnitType.Star), 180));
        grid.SelectionChanged += (_, _) =>
        {
            var row = grid.SelectedItem as UpdateResultRow;
            selectedDetails.Text = row?.Detail ?? string.Empty;
            copy.IsEnabled = row?.Outcome.Status is "Failed" or "Unverified";
            copy.Content = UiTranslations.Translate("Hata Ayrıntısını Kopyala", language);
        };
        copy.Click += (_, _) =>
        {
            if (grid.SelectedItem is not UpdateResultRow row || !copy.IsEnabled) return;
            var report = BuildFailureReport(row.Outcome, language);
            try
            {
                Clipboard.SetDataObject(report, true);
                copy.Content = UiTranslations.Translate("Kopyalandı", language);
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                selectedDetails.Text = report;
                selectedDetails.Focus();
                selectedDetails.SelectAll();
                copy.Content = UiTranslations.Translate("Kopyalamayı Tekrar Dene", language);
            }
        };
        grid.SelectedItem = latest.FirstOrDefault(row => row.Status == TranslateStatus("Failed", language))
            ?? latest.FirstOrDefault(row => row.Status == TranslateStatus("ApplicationOpenRequired", language))
            ?? latest.FirstOrDefault(row => row.Status == TranslateStatus("WindowsRestartRequired", language))
            ?? latest.FirstOrDefault(row => row.Status == TranslateStatus("RestartRequired", language))
            ?? latest.FirstOrDefault();
        layout.Children.Add(grid);
        SizeChanged += (_, e) =>
        {
            summary.Visibility = !cancelled && e.NewSize.Height < 450 ? Visibility.Collapsed : Visibility.Visible;
            layout.Margin = e.NewSize.Height < 450 ? new Thickness(12, 8, 12, 8) : new Thickness(18);
            selectedDetails.Height = Math.Clamp(44 + (e.NewSize.Height - 340) * 0.3, 44, 104);
        };
        Content = layout;
        MainWindow.FitWindow(this);
    }

    internal static string BuildFailureReport(AppUpdateOutcome outcome, string language)
    {
        string T(string value) => UiTranslations.Translate(value, language);
        string Field(string key, string value) => T(key) + ": " + (string.IsNullOrWhiteSpace(value) ? "—" : value);
        return string.Join(Environment.NewLine,
            Field("Uygulama Adı", outcome.Name), Field("Paket Kimliği", outcome.Id), Field("Kaynak", outcome.Source),
            Field("Mevcut Sürüm", outcome.CurrentVersion), Field("Yeni Sürüm", outcome.AvailableVersion),
            Field("Durum", T(outcome.Status)), string.Empty, outcome.Detail);
    }

    private static string TranslateStatus(string status, string language)
    {
        return UiTranslations.Translate(status, language);
    }
}
