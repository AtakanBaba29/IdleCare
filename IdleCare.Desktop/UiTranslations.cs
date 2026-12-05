using System.Reflection;
using System.Text.Json;

namespace IdleCare.Desktop;

public static class UiTranslations
{
    private static readonly Dictionary<string, string[]> Entries = Load();
    private static readonly string[] KeysByLength = Entries.Keys.OrderByDescending(key => key.Length).ToArray();

    public static string Translate(string? text, string language)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (language == "tr-TR")
            return text switch
            {
                "Updated" => "Güncellendi",
                "Failed" => "Başarısız",
                "RestartRequired" => "Yeniden başlatma gerekli",
                "Skipped" => "Atlandı",
                "NotAvailable" => "Artık listede değil",
                _ => text
            };
        var column = language switch { "en-GB" => 1, "en-US" => 2, "ru-RU" => 3, _ => 1 };
        foreach (var source in KeysByLength)
        {
            if (Entries.TryGetValue(source, out var translations) && translations.Length > column && text.Contains(source, StringComparison.Ordinal))
                text = text.Replace(source, translations[column], StringComparison.Ordinal);
        }
        return text;
    }

    private static Dictionary<string, string[]> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("IdleCare.Desktop.UiTranslations.json")
            ?? throw new InvalidOperationException("Embedded UI translations are missing.");
        return JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream)
            ?? new Dictionary<string, string[]>(StringComparer.Ordinal);
    }
}
