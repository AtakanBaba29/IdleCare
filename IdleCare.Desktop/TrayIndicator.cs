using System.Globalization;

namespace IdleCare.Desktop;

internal enum TrayPhase { Scheduled, Deferred, Running, Off, Waiting, Invalid, Restart }

internal readonly record struct TrayIndicator(TrayPhase Phase, string Glyph, TimeSpan Remaining = default)
{
    internal bool Running => Phase == TrayPhase.Running;

    internal static TrayIndicator Resolve(MaintenanceSettings settings, bool monitoring, DateTimeOffset now,
        DateTimeOffset? pauseUntil, MonitorStatusReader.Estimate? active, bool restarting)
    {
        if (active != null)
            return active is { WaitingForCurrent: false, Seconds: > 0 }
                ? Countdown(TrayPhase.Running, TimeSpan.FromSeconds(active.Seconds))
                : new(TrayPhase.Running, "?");
        if (restarting) return new(TrayPhase.Restart, "!");
        if (!monitoring) return new(TrayPhase.Off, "X");
        if (settings.InvalidMaintenanceTimestamp || settings.LastMaintenanceAt > now)
            return new(TrayPhase.Invalid, "?");

        var due = now;
        if (settings.LastMaintenanceAt is { } last)
        {
            if (MaintenancePlan.NextRun(last, settings.BakimAraligiSaat) is not { } next)
                return new(TrayPhase.Invalid, "?");
            due = next;
        }
        if (pauseUntil is { } pause && pause > now && pause > due)
            return Countdown(TrayPhase.Deferred, pause - now);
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
        if (Running || Phase == TrayPhase.Restart) return TimeSpan.FromSeconds(5);
        if (Remaining <= TimeSpan.Zero) return null;
        var boundary = Remaining.TotalHours >= 100 ? TimeSpan.FromDays(Remaining.Days)
            : Remaining.TotalHours >= 1 ? TimeSpan.FromHours((int)Remaining.TotalHours)
            : TimeSpan.FromMinutes(Remaining.Minutes);
        if (Remaining.TotalHours >= 100 && boundary.TotalHours < 100) boundary = TimeSpan.FromHours(100);
        return Remaining - boundary + TimeSpan.FromMilliseconds(100);
    }
}
