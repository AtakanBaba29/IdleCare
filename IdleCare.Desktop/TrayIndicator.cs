using System.Globalization;

namespace IdleCare.Desktop;

internal enum TrayPhase { Scheduled, Deferred, Running, Off, Waiting, Invalid, Restart }

internal readonly record struct TrayIndicator(TrayPhase Phase, string Glyph, TimeSpan Remaining = default)
{
    internal bool Running => Phase == TrayPhase.Running;

    internal string Tooltip(string language)
    {
        var message = Phase switch
        {
            TrayPhase.Running when Glyph == "?" => "İşlem sürüyor · Kalan süre hesaplanamıyor",
            TrayPhase.Running => "Bakım sürüyor · Tahmini kalan süre {0}",
            TrayPhase.Off => "İzleme kapalı",
            TrayPhase.Restart => "Yeniden başlatma bekleniyor.",
            TrayPhase.Invalid => "Sonraki bakım zamanı hesaplanamıyor.",
            TrayPhase.Waiting => "Bakım için uygun koşullar bekleniyor.",
            TrayPhase.Deferred => "Otomatik bakım ertelendi · Kalan süre {0}",
            _ => "Sonraki bakım en erken {0} sonra."
        };
        var text = UiTranslations.Translate(message, language);
        if (Remaining > TimeSpan.Zero)
            text = text.Replace("{0}", MonitorStatusReader.FormatCountdown(Remaining, language), StringComparison.Ordinal);
        return "IdleCare · " + text;
    }

    internal static TrayIndicator Resolve(MaintenanceSettings settings, bool monitoring, DateTimeOffset now,
        DateTimeOffset? pauseUntil, MonitorStatusReader.Estimate? active, bool restarting)
    {
        if (active != null)
            return active is { WaitingForCurrent: false, Seconds: > 0 }
                ? Countdown(TrayPhase.Running, TimeSpan.FromSeconds(active.Seconds))
                : new(TrayPhase.Running, "?");
        if (restarting) return new(TrayPhase.Restart, "!");
        if (!monitoring) return new(TrayPhase.Off, "X");
        if (settings.InvalidMaintenanceTimestamp) return new(TrayPhase.Invalid, "?");
        if (settings.LastMaintenanceAt is { } future && future > now)
            return new(TrayPhase.Invalid, "?", future - now);

        var due = now;
        if (settings.LastMaintenanceAt is { } last)
        {
            if (MaintenancePlan.NextRun(last, settings.BakimAraligiSaat) is not { } next)
                return new(TrayPhase.Invalid, "?");
            due = next;
        }
        var eligible = MaintenancePlan.ApplyDeferral(due, now, pauseUntil);
        if (eligible > due) return Countdown(TrayPhase.Deferred, eligible - now);
        return due <= now ? new(TrayPhase.Waiting, "clock") : Countdown(TrayPhase.Scheduled, due - now);
    }

    private static TrayIndicator Countdown(TrayPhase phase, TimeSpan remaining)
    {
        string text = remaining.TotalHours >= 100 ? FormattableString.Invariant($"{remaining.Days}D")
            : remaining.TotalHours >= 1 ? FormattableString.Invariant($"{(int)remaining.TotalHours}H")
            : remaining.TotalMinutes >= 1 ? remaining.Minutes.ToString(CultureInfo.InvariantCulture) : "<1";
        return new(phase, text, remaining);
    }

    // Sleep until the visible unit changes. Active progress can change the estimate sooner.
    internal TimeSpan? NextRefresh()
    {
        var poll = TimeSpan.FromSeconds(5);
        if (Phase == TrayPhase.Restart || (Running && Remaining <= TimeSpan.Zero)) return poll;
        if (Remaining <= TimeSpan.Zero) return null;
        // A clock rollback can become valid again without another time-change message.
        if (Phase == TrayPhase.Invalid) return Remaining + TimeSpan.FromMilliseconds(100);
        var boundary = Remaining.TotalHours >= 100 ? TimeSpan.FromDays(Remaining.Days)
            : Remaining.TotalHours >= 1 ? TimeSpan.FromHours((int)Remaining.TotalHours)
            : TimeSpan.FromMinutes(Remaining.Minutes);
        if (Remaining.TotalHours >= 100 && boundary.TotalHours < 100) boundary = TimeSpan.FromHours(100);
        var delay = Remaining - boundary;
        // Live ETA is rounded up to whole seconds. At 60 it will first show
        // "<1" after the next second, whereas the schedule uses exact time.
        if (Running && boundary > TimeSpan.Zero) delay += TimeSpan.FromSeconds(1);
        delay += TimeSpan.FromMilliseconds(100);
        return Running && delay > poll ? poll : delay;
    }
}
