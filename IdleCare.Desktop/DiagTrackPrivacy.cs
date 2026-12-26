using System.ComponentModel;
using System.Security;
using System.Security.Principal;

namespace IdleCare.Desktop;

internal static class DiagTrackPrivacy
{
    // These numeric codes are stored in the machine backup.
    internal enum Startup { Automatic = 0, Delayed = 1, Manual = 2, Disabled = 3 }
    internal enum Result { Success, Unchanged, Managed, Failed, Incomplete, Cancelled, Account, Busy }
    internal readonly record struct State(Startup Mode, bool Running);
    internal readonly record struct Status(State Current, State? Backup, bool Managed)
    {
        // Startup can already be disabled if the worker exited before the stop
        // completed. Only our saved running state permits resuming that change.
        private bool StopInterrupted => Current is { Mode: Startup.Disabled, Running: true }
            && Backup is { Mode: not Startup.Disabled, Running: true };
        internal bool CanDisable => !Managed && (Current.Mode != Startup.Disabled || StopInterrupted);
        internal bool CanRestore => !Managed && (StopInterrupted ||
            (Current == Disabled && Backup is { Mode: not Startup.Disabled }));
    }

    private static readonly State Disabled = new(Startup.Disabled, false);
    internal interface IPlatform
    {
        Status Inspect();
        void Save(State? value);
        void Configure(Startup mode);
        void Run(bool running);
    }

    internal static bool Expected(Exception e) => e is IOException or UnauthorizedAccessException or InvalidOperationException
        or Win32Exception or SecurityException or TimeoutException or NotSupportedException or InvalidDataException;

    // The worker never takes a service name, configuration value or backup path from the user.
    internal static bool TryParseWorker(string[] args, out bool restore)
    {
        restore = args is ["--privacy-diagtrack", "restore", _];
        return args is ["--privacy-diagtrack", "disable" or "restore", var sid] && WindowsContext.SameAccount(sid);
    }

    internal static int Worker(string[] args)
    {
        try
        {
            if (!TryParseWorker(args, out var restore)) return (int)Result.Account;
            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return (int)Result.Failed;
            return (int)MaintenanceService.ExecuteWithMaintenanceLock(() => Change(new WindowsDiagTrack(), restore));
        }
        catch (InvalidOperationException) { return (int)Result.Busy; }
        catch (Exception ex) when (Expected(ex)) { return (int)Result.Failed; }
    }

    internal static Result Change(IPlatform service, bool restore)
    {
        Status before;
        try { before = service.Inspect(); }
        catch (Exception e) when (Expected(e)) { return Result.Failed; }
        if (before.Managed) return Result.Managed;
        if (restore ? !before.CanRestore : !before.CanDisable) return Result.Unchanged;

        void Apply(State desired)
        {
            var current = service.Inspect().Current;
            if (current.Mode != desired.Mode) service.Configure(desired.Mode);
            if (service.Inspect().Current.Running != desired.Running) service.Run(desired.Running);
            if (service.Inspect().Current != desired) throw new InvalidOperationException();
        }
        try
        {
            if (!restore && before.Current.Mode != Startup.Disabled)
            {
                service.Save(before.Current);
                if (service.Inspect().Backup != before.Current) throw new IOException();
            }
            Apply(restore ? before.Backup!.Value : Disabled);
            if (restore) service.Save(null);
            return Result.Success;
        }
        catch (Exception e) when (Expected(e))
        {
            try
            {
                Apply(before.Current);
                if (service.Inspect().Backup != before.Backup) service.Save(before.Backup);
                return Result.Failed;
            }
            catch (Exception rollback) when (Expected(rollback)) { return Result.Incomplete; }
        }
    }
}
