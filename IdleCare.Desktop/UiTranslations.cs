using System.Reflection;
using System.Text.Json;

namespace IdleCare.Desktop;

public static class UiTranslations
{
    private static readonly Dictionary<string, string[]> Entries = Load();
    private static readonly string[] KeysByLength = Entries.Keys
        // Column labels and singular counts are exact matches. Do not replace
        // "Tür" inside a word or "1 IdleCare" inside "11 IdleCare".
        .Where(key => !key.StartsWith("1 IdleCare ", StringComparison.Ordinal))
        .Where(key => key is not ("Dil" or "Ayarlar" or "Çıkış" or "Hakkında" or "Araçlar" or "Bakım sürüyor" or "Otomatik Bakım"))
        .Where(key => key is not ("Sürücü" or "Tür" or "Durum" or "Sıcaklık" or "Yıpranma" or "Hatalar" or "Kapasite"))
        .OrderByDescending(key => key.Length).ToArray();

    public static string Translate(string? text, string language)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var statusTranslation = TranslateStatus(text, language);
        if (statusTranslation is not null) return statusTranslation;
        if (language == "tr-TR")
            return text;
        // UiTranslations.json keeps one English column: Turkish, English, Russian.
        var column = language == "ru-RU" ? 2 : 1;
        if (Entries.TryGetValue(text, out var exact) && exact.Length > column) return exact[column];
        foreach (var source in KeysByLength)
        {
            if (Entries.TryGetValue(source, out var translations) && translations.Length > column && text.Contains(source, StringComparison.Ordinal))
                text = text.Replace(source, translations[column], StringComparison.Ordinal);
        }
        return text;
    }

    private static string? TranslateStatus(string text, string language)
    {
        var isTurkish = language == "tr-TR";
        var isRussian = language == "ru-RU";
        return text switch
        {
            "Unverified" => isTurkish ? "Sürüm doğrulanamadı" : isRussian ? "Версия не подтверждена" : "Version unverified",
            "Updated" => isTurkish ? "Güncellendi" : isRussian ? "Обновлено" : "Updated",
            "Failed" => isTurkish ? "Başarısız" : isRussian ? "Ошибка" : "Failed",
            "RestartRequired" => isTurkish ? "Yeniden başlatma gerekli" : isRussian ? "Требуется перезагрузка" : "Restart required",
            "ApplicationOpenRequired" => isTurkish ? "Uygulamayı açın" : isRussian ? "Откройте приложение" : "Open the app",
            "WindowsRestartRequired" => isTurkish ? "Windows yeniden başlatılmalı" : isRussian ? "Перезагрузите Windows" : "Restart Windows",
            "Skipped" => isTurkish ? "Atlandı" : isRussian ? "Пропущено" : "Skipped",
            "NotAvailable" => isTurkish ? "Artık listede değil" : isRussian ? "Больше не доступно" : "No longer listed",
            _ => null
        };
    }

    private static Dictionary<string, string[]> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("IdleCare.Desktop.UiTranslations.json")
            ?? throw new InvalidOperationException("Embedded UI translations are missing.");
        return JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream)
            ?? new Dictionary<string, string[]>(StringComparer.Ordinal);
    }
}
