using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace IdleCare.Desktop;

internal sealed class UpdatePreviewWindow : Window
{
    private readonly InstalledAppEntry[] _rows;
    private readonly HashSet<InstalledAppEntry> _initialSkips;
    private DataGrid? _grid;

    public bool SaveOnly { get; private set; }
    public IReadOnlyList<InstalledAppEntry> VersionChanges =>
        _rows.Where(row => row.SkipVersion != _initialSkips.Contains(row)).ToArray();
    public IReadOnlyList<PackageKey> SelectedPackageIds => _rows.Where(row => row.Update).Select(row => new PackageKey(row.Id, row.Source)).ToArray();

    public UpdatePreviewWindow(Window owner, IEnumerable<InstalledAppEntry> apps, string notice, string language,
        Func<string, string, string, CancellationToken, Task<string>> packageDetailsProvider)
    {
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = UiTranslations.Translate("Güncelleme Önizlemesi", language);
        Width = 970;
        Height = 540;
        MinWidth = 650;
        MinHeight = 420;
        Background = (System.Windows.Media.Brush)FindResource("PageBrush");
        _rows = apps.Select(app => new InstalledAppEntry
        {
            Update = app.Update,
            Name = app.Name,
            Id = app.Id,
            Version = app.Version,
            Available = app.Available,
            Source = app.Source,
            SkipVersion = app.SkipVersion
        }).ToArray();
        _initialSkips = _rows.Where(row => row.SkipVersion).ToHashSet();

        var layout = new Grid { Margin = new Thickness(18) };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MaxHeight = string.IsNullOrWhiteSpace(notice) ? 72 : 150 });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 98 });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        header.Children.Add(new TextBlock
        {
            Text = UiTranslations.Translate("Yüklenecek güncellemeleri gözden geçir; istemediklerinin işaretini kaldır.", language),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        header.Children.Add(new TextBlock
        {
            Text = UiTranslations.Translate("Atlanan sürüm bakımda yüklenmez. Geri almak için işareti kaldır. Yeni sürümler otomatik olarak değerlendirilir.", language),
            Margin = new Thickness(0, 5, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });
        if (!string.IsNullOrWhiteSpace(notice))
            header.Children.Add(new TextBlock
            {
                Margin = new Thickness(0, 6, 0, 0),
                Text = notice, Foreground = System.Windows.Media.Brushes.DarkGoldenrod,
                TextWrapping = TextWrapping.Wrap
            });
        layout.Children.Add(new ScrollViewer { Content = header, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var details = new TextBox
        {
            Height = 82,
            Margin = new Thickness(0, 8, 0, 0),
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Text = UiTranslations.Translate("Paket bilgisi için satır seçip ‘Paket Bilgisini Gör’ düğmesine bas.", language)
        };
        Grid.SetRow(details, 2);
        bool showingDetails = false;
        void RefreshDetails() => details.Visibility = showingDetails || layout.ActualHeight >= 390
            ? Visibility.Visible : Visibility.Collapsed;
        RefreshDetails();

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = UiTranslations.Translate("İptal", language), MinWidth = 78, MinHeight = 34, Margin = new Thickness(0, 2, 8, 2), IsCancel = true };
        cancel.Click += (_, _) => DialogResult = false;
        var packageInfo = new Button { Content = UiTranslations.Translate("Paket Bilgisini Gör", language), MinHeight = 34, Margin = new Thickness(0, 2, 8, 2) };
        CancellationTokenSource? detailsRequest = null;
        Closed += (_, _) => detailsRequest?.Cancel();
        packageInfo.Click += async (_, _) =>
        {
            _grid?.CommitEdit(DataGridEditingUnit.Cell, true);
            showingDetails = true;
            RefreshDetails();
            if (_grid?.SelectedItem is not InstalledAppEntry selected)
            {
                details.Text = UiTranslations.Translate("Önce bir paket satırı seç.", language);
                return;
            }
            using var request = new CancellationTokenSource();
            detailsRequest = request;
            packageInfo.IsEnabled = false;
            details.Text = UiTranslations.Translate("Paket bilgisi alınıyor…", language);
            try
            {
                var report = await packageDetailsProvider(selected.Id, selected.Available, selected.Source, request.Token);
                if (!request.IsCancellationRequested) details.Text = report;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception exception) when (SystemMaintenanceSteps.IsUpdateSourceError(exception))
            {
                if (!request.IsCancellationRequested) details.Text = UiTranslations.Translate("Paket bilgisi alınamadı:", language) + " " + exception.Message;
            }
            finally { detailsRequest = null; packageInfo.IsEnabled = true; }
        };
        var update = new Button { Content = UiTranslations.Translate("Seçilenleri Güncelle", language), MinHeight = 34, Margin = new Thickness(0, 2, 0, 2), IsDefault = true, Style = (Style)FindResource("PrimaryButton") };
        var save = new Button { Content = UiTranslations.Translate("Atlamaları Kaydet", language), MinHeight = 34, Margin = new Thickness(0, 2, 8, 2) };
        void RefreshSelection()
        {
            update.IsEnabled = _rows.Any(row => row.Update);
            save.IsEnabled = _rows.Any(row => row.SkipVersion != _initialSkips.Contains(row));
        }
        foreach (var row in _rows)
            row.PropertyChanged += (_, _) => RefreshSelection();
        RefreshSelection();
        save.Click += (_, _) =>
        {
            _grid?.CommitEdit(DataGridEditingUnit.Cell, true);
            _grid?.CommitEdit(DataGridEditingUnit.Row, true);
            if (VersionChanges.Count == 0) return;
            SaveOnly = true;
            DialogResult = true;
        };
        update.Click += (_, _) =>
        {
            _grid?.CommitEdit(DataGridEditingUnit.Cell, true);
            _grid?.CommitEdit(DataGridEditingUnit.Row, true);
            if (_rows.Any(row => row.Update)) DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(packageInfo);
        buttons.Children.Add(save);
        buttons.Children.Add(update);
        Grid.SetRow(buttons, 3);
        layout.Children.Add(buttons);
        layout.Children.Add(details);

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
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = UiTranslations.Translate("Güncelle", language), Binding = new Binding(nameof(InstalledAppEntry.Update)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = DataGridLength.SizeToHeader });
        var skipCell = new Style(typeof(DataGridCell), TryFindResource(typeof(DataGridCell)) as Style);
        skipCell.Setters.Add(new Setter(IsEnabledProperty, new Binding(nameof(InstalledAppEntry.CanSkipVersion))));
        _grid.Columns.Add(new DataGridCheckBoxColumn
        {
            Header = UiTranslations.Translate("Bu sürümü atla", language),
            Binding = new Binding(nameof(InstalledAppEntry.SkipVersion)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            CellStyle = skipCell, Width = DataGridLength.SizeToHeader
        });
        _grid.Columns.Add(UpdateTable.Column(UiTranslations.Translate("Uygulama Adı", language), nameof(InstalledAppEntry.Name), new DataGridLength(2, DataGridLengthUnitType.Star), 154));
        _grid.Columns.Add(UpdateTable.Column(UiTranslations.Translate("Mevcut Sürüm", language), nameof(InstalledAppEntry.Version), new DataGridLength(1, DataGridLengthUnitType.Star), 120));
        _grid.Columns.Add(UpdateTable.Column(UiTranslations.Translate("Yeni Sürüm", language), nameof(InstalledAppEntry.Available), new DataGridLength(1, DataGridLengthUnitType.Star), 118));
        _grid.Columns.Add(UpdateTable.Column(UiTranslations.Translate("Paket Kimliği", language), nameof(InstalledAppEntry.Id), new DataGridLength(2, DataGridLengthUnitType.Star), 168));
        _grid.Columns.Add(UpdateTable.Column(UiTranslations.Translate("Kaynak", language), nameof(InstalledAppEntry.Source), DataGridLength.Auto, 80));
        _grid.SelectionChanged += (_, _) =>
        {
            detailsRequest?.Cancel();
            showingDetails = false;
            RefreshDetails();
            details.Text = UiTranslations.Translate("Paket bilgisi için satır seçip ‘Paket Bilgisini Gör’ düğmesine bas.", language);
        };
        Grid.SetRow(_grid, 1);
        layout.Children.Add(_grid);
        layout.SizeChanged += (_, e) =>
        {
            layout.Margin = ActualHeight < 450 ? new Thickness(12, 8, 12, 8) : new Thickness(18);
            details.Height = Math.Clamp(44 + (e.NewSize.Height - 300) * 0.3, 44, 82);
            RefreshDetails();
        };
        Content = layout;
        MainWindow.FitWindow(this);
    }
}
