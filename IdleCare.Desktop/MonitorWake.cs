using Microsoft.Win32;

namespace IdleCare.Desktop;

// Notifications are hints only. Timed rechecks also handle unsupported file systems
// and lost events. Only scheduling inputs can wake us, never our own status/log writes.
internal sealed class MonitorWake : IDisposable
{
    private readonly SemaphoreSlim _changed = new(0, 1);
    private readonly FileSystemWatcher? _watcher;
    private volatile bool _fallback;
    private bool _power, _clock;
    private int _fileChanged;
    private volatile bool _watchBattery = true;

    // The watchdog checks metadata to catch a lost event. Reading the files
    // themselves every half hour or on every battery update is unnecessary.
    internal readonly record struct Inputs(DateTime Settings, DateTime Review, DateTime LastRun, DateTime Pause)
    {
        internal static Inputs Read(string directory)
        {
            DateTime Stamp(string name) => File.GetLastWriteTimeUtc(Path.Combine(directory, name));
            return new(Stamp("settings.json"), Stamp("settings.json.needs-review"),
                Stamp("last-maintenance.txt"), Stamp("automatic-maintenance-pause.txt"));
        }
    }

    internal MonitorWake(string directory)
    {
        try
        {
            _watcher = new FileSystemWatcher(directory)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite
            };
            foreach (var name in new[] { "settings.json", "settings.json.needs-review",
                "automatic-maintenance-pause.txt", "last-maintenance.txt", CacheCleanup.ShaderQueue.FileName })
                _watcher.Filters.Add(name);
            _watcher.Changed += Changed;
            _watcher.Created += Changed;
            _watcher.Deleted += Changed;
            _watcher.Renamed += Changed;
            _watcher.Error += (_, _) => { _fallback = true; Wake(); };
            _watcher.EnableRaisingEvents = true;
            SystemEvents.PowerModeChanged += PowerChanged;
            _power = true;
            SystemEvents.TimeChanged += ClockChanged;
            _clock = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            _fallback = true;
        }
    }

    internal bool ConsumeFileChange() => Interlocked.Exchange(ref _fileChanged, 0) != 0;
    internal void WatchBattery(bool enabled) => _watchBattery = enabled;
    private void Changed(object sender, FileSystemEventArgs e)
    {
        Interlocked.Exchange(ref _fileChanged, 1);
        Wake();
    }
    private void ClockChanged(object? sender, EventArgs e) => Wake();
    private void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume || (_watchBattery && e.Mode == PowerModes.StatusChange)) Wake();
    }

    private void Wake()
    {
        if (Pending) return;
        try { _changed.Release(); }
        catch (SemaphoreFullException) { } // A refresh is already pending.
    }

    internal bool Pending => _changed.CurrentCount != 0;
    internal bool Fallback => _fallback;

    internal async Task<bool> WaitAsync(TimeSpan requested, CancellationToken token)
    {
        var max = _fallback ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(30);
        var timeout = requested > max ? max : requested;
        if (!await _changed.WaitAsync(timeout, token).ConfigureAwait(false))
            return _fallback || timeout >= max;
        // Coalesce an atomic settings save and its companion timestamps.
        await Task.Delay(150, token).ConfigureAwait(false);
        _changed.Wait(0);
        return true;
    }

    public void Dispose()
    {
        if (_clock) SystemEvents.TimeChanged -= ClockChanged;
        if (_power) SystemEvents.PowerModeChanged -= PowerChanged;
        _watcher?.Dispose();
        // A queued callback may still be completing. No native semaphore handle is requested.
    }
}
