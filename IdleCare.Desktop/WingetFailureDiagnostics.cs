namespace IdleCare.Desktop;

internal static class WingetFailureDiagnostics
{
    private static readonly string[] TransientText =
    [
        "0x80072ee2", "0x80072efe", "0x80072efd", "0x801901f7",
        "http 429", "http 502", "http 503", "http 504",
        "status code 429", "status code 502", "status code 503", "status code 504",
        "connection timed out", "connection reset", "connection refused",
        "failed to connect", "could not resolve host", "name resolution",
        "internet connection", "network connection", "temporarily unavailable",
        "temporary network", "another installation is in progress", "another install is in progress",
        "0x80070652"
    ];

    public static bool IsTransient(string message)
    {
        foreach (var marker in TransientText)
            if (message.Contains(marker, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static bool IsReportedInstallationFailure(string message) =>
        ContainsAny(message, "0x80073d02", "apps need to be closed", "unable to install because the following apps need to be closed", "deployment operation #1: error");

    public static bool IsApplicationRestartRequired(string message) =>
        ContainsAny(message,
            "restart the application to complete the upgrade", "restart the application", "restart the app",
            "close and reopen the application", "close and relaunch the application",
            "uygulamayı yeniden başlatıp tamamlayın", "uygulamayı kapatıp yeniden açın");

    public static bool IsWindowsRestartRequired(string message) =>
        ContainsAny(message,
            "reboot required", "requires a reboot", "restart your computer", "restart windows",
            "windows restart is required", "restart the system", "reboot the system",
            "bilgisayarı yeniden başlat", "windows'u yeniden başlat");

    public static string Describe(string message, int attempts, bool timedOut = false)
    {
        if (timedOut)
            return "WinGet zaman sınırını aştı; işlem güvenlik için otomatik tekrarlanmadı. Öneri: Uygulamanın güncellenip güncellenmediğini kontrol edin; gerekirse zaman aşımı ayarını artırıp yeniden deneyin.";

        if (IsWindowsRestartRequired(message))
            return "Kurulumun tamamlanması için Windows'un yeniden başlatılması gerekiyor. IdleCare bilgisayarı otomatik olarak yeniden başlatmaz.";

        if (IsApplicationRestartRequired(message))
            return "Güncelleme yüklendi; etkinleşmesi için yalnızca uygulamanın yeniden açılması gerekiyor. Bilgisayarı yeniden başlatmanız gerekmiyor.";

        if (ContainsAny(message, "0x80073d02", "apps need to be closed", "unable to install because the following apps need to be closed"))
            return "Windows, açık bir uygulama nedeniyle güncellemeyi kuramadı. Öneri: WinGet ayrıntısında adı geçen uygulamayı kapatıp yeniden deneyin.";

        if (ContainsAny(message, "kurulu sürüm değişmedi", "installed version did not change"))
            return "WinGet başarılı kod döndürdü ancak kurulu sürüm değişmedi. Güncelleme tamamlanmış sayılmadı; ayrıntıdaki engeli giderip yeniden deneyin.";

        if (ContainsAny(message, "another installation is in progress", "another install is in progress", "0x80070652"))
        {
            var retryText = attempts > 1 ? $" {attempts - 1} kısa tekrar denemesi yapıldı." : string.Empty;
            return "Windows Installer başka bir kurulumla meşgul." + retryText + " Öneri: Diğer kurulumun bitmesini bekleyip yeniden deneyin.";
        }

        if (IsTransient(message))
        {
            var retryText = attempts > 1
                ? $" İlk denemeye ek olarak {attempts - 1} kez otomatik denendi."
                : string.Empty;
            return "Ağ veya paket kaynağı geçici olarak erişilemedi." + retryText
                + " Öneri: İnternet/proxy bağlantısını kontrol edin; sonra WinGet kaynaklarını 'winget source update' komutuyla yenileyin.";
        }

        if (ContainsAny(message, "0x8a15007d", "not permitted from an administrator context"))
            return "Bu paket kullanıcı hesabına kurulu. Güncellemeyi IdleCare’i yönetici olarak açmadan yeniden deneyin.";
        if (ContainsAny(message, "0x8a150010", "no applicable installer"))
            return "WinGet bu kurulumla uyumlu paket bulamadı. Uygulamanın kendi güncelleyicisini kontrol edin.";
        if (ContainsAny(message, "0x80070005", "access is denied", "administrator", "elevation", "run as admin", "yönetici izni"))
            return "Yönetici izni gerekli olabilir. Öneri: IdleCare'i Yönetici olarak açıp yeniden deneyin.";
        if (ContainsAny(message, "in use", "being used", "file is open", "application is running", "uygulama açık", "dosya kullanımda"))
            return "Uygulama veya dosyaları kullanımda olduğu için kurulum tamamlanamadı. Öneri: Uygulamayı kapatıp yeniden deneyin.";
        if (ContainsAny(message, "source agreement", "package agreement", "terms of", "accept the agreement", "lisans koşulları", "sözleşme"))
            return "WinGet bir kaynak veya paket sözleşmesi onayı istiyor. Öneri: WinGet'i elle çalıştırıp gösterilen onayı inceleyin.";
        if (ContainsAny(message, "hash mismatch", "hash does not match", "failed to verify installer hash", "signature verification failed", "certificate validation failed", "certificate is invalid", "imza doğrulama başarısız", "karma uyuşmaz"))
            return "İndirilen kurulum dosyasının imzası veya özeti doğrulanamadı. Öneri: Güvenlik denetimini atlamayın; resmi kaynağı kontrol edip daha sonra yeniden deneyin.";
        if (ContainsAny(message, "version number cannot be determined", "include-unknown", "sürüm numarası belirlenemiyor"))
            return "WinGet kurulu sürümü belirleyemedi. Bilinmeyen sürümlere izin verildiyse güncelleme komutuna bu seçenek eklenmeli; ayarı kontrol edip yeniden deneyin.";
        if (ContainsAny(message, "no applicable upgrade", "no upgrade available", "package not found", "no package found", "paket bulunamadı"))
            return "WinGet paketi artık güncellenecekler listesinde bulamıyor. Öneri: Uygulama listesini yenileyip paket kimliğini kontrol edin.";
        if (ContainsAny(message, "source", "repository", "kaynak"))
            return "WinGet paket kaynağında sorun bildirdi. Öneri: 'winget source update' komutunu çalıştırın ve WinGet kaynaklarının kullanılabilir olduğunu kontrol edin.";

        return "WinGet güncellemeyi tamamlayamadı. Öneri: Ayrıntıdaki hata kodunu kontrol edin; gerekirse WinGet'i elle çalıştırıp yeniden deneyin.";
    }

    private static bool ContainsAny(string value, params string[] markers) =>
        markers.Any(marker => value.Contains(marker, StringComparison.OrdinalIgnoreCase));
}
