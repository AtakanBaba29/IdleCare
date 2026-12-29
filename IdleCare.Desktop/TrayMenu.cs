namespace IdleCare.Desktop;

internal enum TrayCommand
{
    None, Show, Hide, Start, Monitor, Updates, Diagnostics, History, General, Cleanup, SystemSettings,
    Language, About, Website, DeferHour, DeferFourHours, Resume, Exit, Refresh, MonitorReady, MonitorGone
}

internal static class TrayCommandLine
{
    internal static bool OpensWindow(TrayCommand command) =>
        command == TrayCommand.Show || command is >= TrayCommand.Start and <= TrayCommand.About;

    internal static TrayCommand Parse(string[] args) =>
        args is ["--tray", var name] && Enum.TryParse<TrayCommand>(name, out var action)
        && OpensWindow(action) && action.ToString() == name ? action : TrayCommand.Show;
}

internal sealed record TrayItem(string Text, TrayCommand Command = TrayCommand.None,
    bool Enabled = true, TrayItem[]? Children = null);

internal readonly record struct TrayState(bool Monitoring, bool Visible, bool Busy, DateTimeOffset? PauseUntil, bool Restart)
{
    internal TrayCommand Primary => Visible ? TrayCommand.Hide : TrayCommand.Show;
    internal bool CanStart => !Busy && !Restart;
    internal bool CanDefer => Monitoring && CanStart;
    internal bool CanResume => PauseUntil.HasValue;
    internal bool DeferExit => Busy || Restart;
    internal string Status => Restart ? "Yeniden başlatma bekleniyor." : Busy ? "Bakım sürüyor" :
        !Monitoring ? "İzleme kapalı" : CanResume ? "Otomatik bakım ertelendi" : "İzleme açık";

    internal TrayItem[] Menu() =>
    [
        new(Visible ? "IdleCare’i Gizle" : "IdleCare’i Göster", Primary),
        new(""),
        CanStart ? new("Bakımı Başlat", TrayCommand.Start) : new("Bakımı Görüntüle", TrayCommand.Monitor),
        new("Otomatik Bakım", Enabled: CanDefer || CanResume, Children:
        [
            new("1 Saat Ertele", TrayCommand.DeferHour, CanDefer),
            new("4 Saat Ertele", TrayCommand.DeferFourHours, CanDefer),
            new("Ertelemeyi Kaldır", TrayCommand.Resume, CanResume)
        ]),
        new("Uygulama güncellemelerini denetle", TrayCommand.Updates, CanStart),
        new(""),
        new("Araçlar", Children:
        [
            new("İzleme", TrayCommand.Monitor),
            new("Tanılama ve Onarım", TrayCommand.Diagnostics),
            new("Temizlik Geçmişi", TrayCommand.History)
        ]),
        new("Ayarlar", Children:
        [
            new("Genel", TrayCommand.General),
            new("Temizlik", TrayCommand.Cleanup),
            new("Sistem ve Güncellemeler", TrayCommand.SystemSettings),
            new("Dil", TrayCommand.Language)
        ]),
        new(""),
        new("GitHub Sayfası", TrayCommand.Website),
        new("Hakkında", TrayCommand.About),
        new(""),
        new(DeferExit ? "Bakım Bitince Çık" : "Çıkış", TrayCommand.Exit)
    ];
}
