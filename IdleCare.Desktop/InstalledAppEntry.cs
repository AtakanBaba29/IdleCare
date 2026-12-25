using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace IdleCare.Desktop;

public sealed class InstalledAppEntry : INotifyPropertyChanged
{
    private bool _update = true;
    private bool _close = true;

    private bool _skipVersion;
    public bool CanSkipVersion => !string.IsNullOrWhiteSpace(Id) && !string.IsNullOrWhiteSpace(Source)
        && VersionSkips.CanSkip(Available);
    public bool Update
    {
        get => _update;
        set
        {
            if (_update == value) return;
            _update = value;
            if (value) SkipVersion = false;
            OnPropertyChanged();
        }
    }
    public bool SkipVersion
    {
        get => _skipVersion;
        set
        {
            if (_skipVersion == value || (value && !CanSkipVersion)) return;
            _skipVersion = value;
            if (value) Update = false;
            OnPropertyChanged();
        }
    }
    public bool Close { get => _close; set { if (_close == value) return; _close = value; OnPropertyChanged(); } }
    public string Name { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string Available { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
