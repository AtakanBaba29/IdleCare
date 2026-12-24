using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace IdleCare.Desktop;

internal static class WindowsNotificationService
{
    public static void ShowMaintenanceComplete(MaintenanceSettings settings, MaintenanceResult result)
    {
        var app = Application.Current;
        if (app is null || app.Dispatcher.HasShutdownStarted) return;
        var message = result.SummaryForLanguage(settings.Language);
        if (result.SummaryLines.Any(line => line.Split('|', 3) is [_, "W" or "E", _]))
            message += "\n" + UiTranslations.Translate("Bakım notlarını İzleme sekmesinde görebilirsiniz.", settings.Language);
        _ = ShowWhenNotGamingAsync(app, settings, result.Outcome == "Completed" ? "IdleCare Bakımı Tamamlandı" :
            MaintenanceResult.Title(result.Outcome), message, messageIsLocalized: true);
    }

    public static void ShowAppUpdateComplete(MaintenanceSettings settings, AppUpdateSummary summary, string outcome)
    {
        if (!settings.Bildirim) return;
        var app = Application.Current;
        if (app is null || app.Dispatcher.HasShutdownStarted) return;
        var message = summary.Format(settings.Language);
        _ = ShowWhenNotGamingAsync(app, settings, MaintenanceResult.Title(outcome, appsOnly: true), message, messageIsLocalized: true);
    }

    private static async Task ShowWhenNotGamingAsync(Application app, MaintenanceSettings settings, string title, string message, bool messageIsLocalized = false)
    {
        var deadline = DateTimeOffset.UtcNow.AddHours(3);
        while (DateTimeOffset.UtcNow < deadline && !app.Dispatcher.HasShutdownStarted)
        {
            if (GameActivityDetector.IsFullscreenGameForeground())
            {
                await Task.Delay(TimeSpan.FromSeconds(20));
                continue;
            }

            var shown = false;
            await app.Dispatcher.InvokeAsync(() =>
            {
                if (GameActivityDetector.IsFullscreenGameForeground() || app.Dispatcher.HasShutdownStarted) return;
            var toast = new Window
            {
                Title = "IdleCare",
                Width = 360,
                MinHeight = 118,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual
            };
            toast.Left = SystemParameters.WorkArea.Right - toast.Width - 18;
            toast.SizeChanged += (_, _) => toast.Top = Math.Max(SystemParameters.WorkArea.Top,
                SystemParameters.WorkArea.Bottom - toast.ActualHeight - 18);
            var border = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(24, 42, 70)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(76, 119, 183)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16)
            };
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = UiTranslations.Translate(title, settings.Language), Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 14 });
            content.Children.Add(new TextBlock { Text = messageIsLocalized ? message : UiTranslations.Translate(message, settings.Language), Foreground = new SolidColorBrush(Color.FromRgb(218, 228, 240)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 0) });
            border.Child = content;
            toast.Content = border;
            toast.Show();
            shown = true;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            timer.Tick += (_, _) => { timer.Stop(); toast.Close(); };
            timer.Start();
            }, DispatcherPriority.Background);
            if (shown) return;
            await Task.Delay(TimeSpan.FromSeconds(10));
        }
    }
}
