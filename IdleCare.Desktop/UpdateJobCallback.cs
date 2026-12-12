using System.Runtime.InteropServices;

namespace IdleCare.Desktop;

// WUA dispatches both completion and progress notifications to DISPID 0.
// The maintenance worker reads the job's progress on its own thread.
[ComVisible(true), ClassInterface(ClassInterfaceType.AutoDispatch)]
public sealed class UpdateJobCallback
{
    [DispId(0)]
    public void Invoke(object job, object args) { }
}
