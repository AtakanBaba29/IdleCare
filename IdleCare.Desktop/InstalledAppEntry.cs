using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace IdleCare.Desktop;

public sealed class InstalledAppEntry : INotifyPropertyChanged
{
    private bool _update = true;
    private bool _close = true;

    public bool Update { get => _update; set { if (_update == value) return; _update = value; OnPropertyChanged(); } }
    public bool Close { get => _close; set { if (_close == value) return; _close = value; OnPropertyChanged(); } }
    public string Name { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string Available { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
