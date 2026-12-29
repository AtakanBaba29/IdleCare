using static IdleCare.Desktop.TrayNative;

namespace IdleCare.Desktop;

// HWNDs are scoped to the current desktop. The account suffix also separates
// processes started under a different account in the same interactive session.
internal static class TrayBridge
{
    internal static readonly string Key = "IdleCare." + WindowsContext.CurrentUserSid();
    internal static readonly string MonitorClass = Key + ".Monitor";
    internal static readonly string FallbackClass = Key + ".Tray";
    internal static readonly uint UiMessage = RegisterWindowMessageW(Key + ".WindowCommand");
    internal static readonly uint StopMessage = RegisterWindowMessageW(Key + ".FinishMonitoring");
    internal const string Ready = "IdleCare.IconReady";
    internal const string Working = "IdleCare.Working";

    internal static nint Monitor => FindWindowW(MonitorClass, null);
    internal static bool HasIcon
    {
        get
        {
            var monitor = Monitor;
            return monitor != 0 && GetPropW(monitor, Ready) != 0;
        }
    }

    internal static nint Window
    {
        get
        {
            nint found = 0;
            EnumWindows((h, _) =>
            {
                if (GetPropW(h, Key) == 0) return true;
                found = h;
                return false;
            }, 0);
            return found;
        }
    }

    internal static bool Send(nint window, TrayCommand command)
    {
        if (window == 0 || UiMessage == 0) return false;
        if (TrayCommandLine.OpensWindow(command) || command == TrayCommand.Exit)
        {
            GetWindowThreadProcessId(window, out var pid);
            if (pid != 0) AllowSetForegroundWindow(pid);
        }
        return PostMessageW(window, UiMessage, (nuint)command);
    }

    internal static bool StopMonitoring()
    {
        var monitor = Monitor;
        return monitor != 0 && StopMessage != 0 && PostMessageW(monitor, StopMessage);
    }
}
