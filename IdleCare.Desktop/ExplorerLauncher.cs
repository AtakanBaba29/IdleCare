using System.Runtime.InteropServices;

namespace IdleCare.Desktop;

// Obtain IShellDispatch2 from Explorer's desktop view. Creating Shell.Application
// in the scheduled process would not guarantee an unelevated launch.
internal static class ExplorerLauncher
{
    private const string Project = "https://github.com/AtakanBaba29/IdleCare";

    internal static bool Open(TrayCommand action)
    {
        if (action != TrayCommand.Website && !TrayCommandLine.OpensWindow(action)) return false;
        var path = action == TrayCommand.Website ? Project : Environment.ProcessPath;
        if (string.IsNullOrEmpty(path)) return false;
        object? windows = null, desktop = null, browser = null, view = null, background = null, shell = null;
        try
        {
            windows = Activator.CreateInstance(Type.GetTypeFromCLSID(new("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), true)!);
            object location = 0, root = null!;
            desktop = ((IShellWindows)windows!).FindWindowSW(ref location, ref root, 8, out _, 1);
            if (desktop is not IServiceProvider services) return false;
            Guid top = new("4C96BE40-915C-11CF-99D3-00AA004AE837"), browserId = typeof(IShellBrowser).GUID;
            browser = services.QueryService(ref top, ref browserId);
            view = ((IShellBrowser)browser).QueryActiveShellView();
            Guid dispatch = new("00020400-0000-0000-C000-000000000046");
            background = ((IShellView)view).GetItemObject(0, ref dispatch);
            shell = ((dynamic)background).Application;
            ((dynamic)shell).ShellExecute(path, action == TrayCommand.Website ? "" : "--tray " + action,
                AppContext.BaseDirectory, "open", 1);
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException
            or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidComObjectException) { return false; }
        finally
        {
            foreach (var instance in new[] { shell, background, view, browser, desktop, windows })
                if (instance != null && Marshal.IsComObject(instance)) Marshal.ReleaseComObject(instance);
        }
    }

    // Only the called methods are marshalled. The preceding slots preserve the
    // inherited vtable layout (including IOleWindow on both shell interfaces).
    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        void Count(); void Item(); void NewEnum(); void Register(); void RegisterPending();
        void Revoke(); void OnNavigate(); void OnActivated();
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object FindWindowSW(ref object location, ref object root, int type, out int window, int options);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object QueryService(ref Guid service, ref Guid iid);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow(); void Help(); void InsertMenus(); void SetMenu(); void RemoveMenus(); void Status();
        void EnableModeless(); void TranslateAccelerator(); void Browse(); void Stream(); void Control(); void Send();
        [return: MarshalAs(UnmanagedType.Interface)] IShellView QueryActiveShellView();
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        void GetWindow(); void Help(); void TranslateAccelerator(); void EnableModeless(); void Activate(); void Refresh();
        void Create(); void Destroy(); void Info(); void AddPages(); void Save(); void SelectItem();
        [return: MarshalAs(UnmanagedType.IUnknown)] object GetItemObject(uint area, ref Guid iid);
    }
}
