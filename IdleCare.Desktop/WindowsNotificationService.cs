using System.Text;
using System.Xml.Linq;

namespace IdleCare.Desktop;

internal static class WindowsNotificationService
{
    public static void ShowMaintenanceComplete(MaintenanceSettings settings, MaintenanceResult result)
    {
        if (!settings.Bildirim || result.SafetyStopped || result.AppUpdatesCancelled) return;
        var (title, message) = MaintenanceNotice(settings.Language, result);
        // The maintenance worker has no UI context and may exit immediately after this call.
        SendAsync(title, message).GetAwaiter().GetResult();
    }

    internal static (string Title, string Message) MaintenanceNotice(string language, MaintenanceResult result)
    {
        var message = result.SummaryForLanguage(language);
        if (result.SummaryLines.Any(line => MaintenanceResult.SummaryLevel(line) is 'W' or 'E'))
            message += "\n" + UiTranslations.Translate("Bakım notlarını İzleme sekmesinde görebilirsiniz.", language);
        var outcome = result.Outcome;
        var title = outcome == "Completed" ? "IdleCare Bakımı Tamamlandı" : MaintenanceResult.Title(outcome);
        return (UiTranslations.Translate(title, language), message);
    }

    public static Task ShowAppUpdateComplete(MaintenanceSettings settings, AppUpdateSummary summary, string outcome) =>
        settings.Bildirim ? SendAsync(UiTranslations.Translate(MaintenanceResult.Title(outcome, appsOnly: true),
            settings.Language), summary.Format(settings.Language)) : Task.CompletedTask;

    internal static string ToastXml(string title, string message) =>
        new XElement("toast", new XElement("visual", new XElement("binding", new XAttribute("template", "ToastGeneric"),
            new XElement("text", title), new XElement("text", message)))).ToString(SaveOptions.DisableFormatting);

    // Windows owns delivery, quiet hours, expiry, and notification history. No custom popup fallback.
    internal static string ToastScript(string title, string message)
    {
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(ToastXml(title, message)));
        return "$ErrorActionPreference='Stop';" +
            "[Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime] | Out-Null;" +
            "[Windows.Data.Xml.Dom.XmlDocument,Windows.Data.Xml.Dom.XmlDocument,ContentType=WindowsRuntime] | Out-Null;" +
            "$xml=[Windows.Data.Xml.Dom.XmlDocument]::new();" +
            "$xml.LoadXml([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + payload + "')));" +
            "$toast=[Windows.UI.Notifications.ToastNotification]::new($xml);" +
            "[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('IdleCare.Desktop').Show($toast)";
    }

    private static async Task SendAsync(string title, string message)
    {
        try
        {
            var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var sent = await DiagnosticsService.RunProcessAsync(powershell,
                ["-NoProfile", "-NonInteractive", "-Command", ToastScript(title, message)], TimeSpan.FromSeconds(10),
                CancellationToken.None).ConfigureAwait(false);
            if (sent.ExitCode != 0) System.Diagnostics.Trace.TraceWarning("Windows notification unavailable.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
            or TimeoutException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            System.Diagnostics.Trace.TraceWarning("Windows notification unavailable: " + ex.GetType().Name);
        }
    }
}
