namespace IdleCare.Desktop;

internal sealed class UpdateHistoryRow
{
    public string Date { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Current { get; init; } = string.Empty;
    public string Available { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
}

public partial class MainWindow
{
    private void RefreshUpdateHistory()
    {
        if (!IsLoaded || UpdateHistoryGrid is null) return;
        var headers = new[] { "Tarih", "Uygulama Adı", "Mevcut Sürüm", "Yeni Sürüm", "Durum", "Ayrıntı" };
        for (var index = 0; index < Math.Min(headers.Length, UpdateHistoryGrid.Columns.Count); index++)
            UpdateHistoryGrid.Columns[index].Header = T(headers[index]);
        var rows = AppUpdateHistoryStore.ReadLatest(300)
            .Select(outcome => new UpdateHistoryRow
            {
                Date = outcome.At.LocalDateTime.ToString("dd.MM.yyyy HH:mm"),
                Name = outcome.Name,
                Id = outcome.Id,
                Current = outcome.CurrentVersion,
                Available = outcome.AvailableVersion,
                Status = UiTranslations.Translate(outcome.Status, _settings.Language),
                Detail = UiTranslations.Translate(outcome.Detail, _settings.Language)
            })
            .ToArray();
        UpdateHistoryGrid.ItemsSource = rows;
        UpdateHistoryStatusText.Text = rows.Length == 0
            ? T("Henüz kayıt yok")
            : T("Güncelleme kayıtları:") + " " + rows.Length.ToString();
    }
}
