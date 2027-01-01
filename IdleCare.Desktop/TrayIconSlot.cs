namespace IdleCare.Desktop;

internal readonly record struct TrayFrame(string Style, string Glyph, bool Running, int Size, bool Light)
{
    internal nint Create() => TrayNative.CreateTrayIcon(
        TrayIconRenderer.Render(Style, Glyph, Running, Size, Light), Size);
}

// Only the tray thread owns these handles. Explorer must accept a replacement
// before the previous handle can be released. The original stays available.
internal sealed class TrayIconSlot(nint original, Func<TrayFrame, nint> create, Action<nint> release) : IDisposable
{
    private TrayFrame? _frame;
    private nint _generated;
    private bool _disposed;

    internal bool Apply(TrayFrame? next, Func<nint, bool> publish)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_frame == next) return true;
        nint candidate = next is { } frame ? create(frame) : 0;
        bool failed = next.HasValue && candidate == 0;
        try
        {
            if (!publish(candidate != 0 ? candidate : original)) return false;
            var previous = _generated;
            _generated = candidate;
            candidate = 0;
            _frame = failed ? null : next;
            if (previous != 0) release(previous);
            return !failed;
        }
        finally
        {
            if (candidate != 0) release(candidate);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_generated != 0) release(_generated);
        release(original);
    }
}
