using System.Diagnostics;
using System.Text.Json.Serialization;

namespace IdleCare.Desktop;

internal sealed record AppBatchProgress(int Total, int Processed, int Updated, DateTimeOffset? Started,
    double CurrentSeconds, double QueuedSeconds)
{
    [JsonIgnore]
    public bool IsValid => Total is > 0 and <= 100000 && Processed >= 0 && Processed <= Total
        && Updated >= 0 && Updated <= Processed && CurrentSeconds is >= 0 and <= 86400
        && QueuedSeconds is >= 0 and <= 8640000000
        && (Started is { } start ? start != default && CurrentSeconds > 0 && Processed < Total : CurrentSeconds == 0)
        && (Processed < Total || QueuedSeconds == 0);

    public static string Ratio(int count, int total, string language)
    {
        var culture = System.Globalization.CultureInfo.GetCultureInfo(language switch
        {
            "tr-TR" => "tr-TR", "ru-RU" => "ru-RU", _ => "en-US"
        });
        var rounded = Math.Round(100d * count / total, 1, MidpointRounding.AwayFromZero);
        var percent = (count < total ? Math.Min(99.9, rounded) : 100).ToString("0.#", culture);
        var value = language == "tr-TR" ? $"%{percent}" : $"{percent}%";
        return $"{value} ({count}/{total})";
    }
}

internal sealed record WindowsUpdateProgress(bool Installing, int Percent, DateTimeOffset Started, double? ProjectedSeconds);

internal sealed class AppBatchTracker
{
    private int _storeLeft;
    private int _wingetLeft;
    private double _storeSeconds = 40;
    private double _wingetSeconds = 30;
    private readonly Stopwatch _clock = new();
    public AppBatchProgress Snapshot { get; private set; }

    public AppBatchTracker(IReadOnlyCollection<WingetUpgradeEntry> updates, int alreadyProcessed = 0)
    {
        _storeLeft = updates.Count(item => item.Source == StoreAppUpdates.Source);
        _wingetLeft = updates.Count - _storeLeft;
        foreach (var previous in AppUpdateHistoryStore.ReadLatest(60).Reverse()) Learn(previous);
        Snapshot = new(updates.Count + alreadyProcessed, alreadyProcessed, 0, null, 0, QueuedSeconds);
    }

    private double QueuedSeconds => _storeLeft * _storeSeconds + _wingetLeft * _wingetSeconds;

    public void Begin(string source)
    {
        var store = source == StoreAppUpdates.Source;
        if (store) _storeLeft--;
        else _wingetLeft--;
        Snapshot = Snapshot with
        {
            Started = DateTimeOffset.Now,
            CurrentSeconds = store ? _storeSeconds : _wingetSeconds,
            QueuedSeconds = QueuedSeconds
        };
        _clock.Restart();
    }

    public AppUpdateOutcome Finish(AppUpdateOutcome outcome)
    {
        _clock.Stop();
        outcome = outcome with { DurationSeconds = _clock.Elapsed.TotalSeconds };
        Learn(outcome);
        Snapshot = Snapshot with
        {
            Processed = Snapshot.Processed + 1,
            Updated = Snapshot.Updated + (outcome.IsUpdated ? 1 : 0),
            Started = null,
            CurrentSeconds = 0,
            QueuedSeconds = QueuedSeconds
        };
        return outcome;
    }

    private void Learn(AppUpdateOutcome outcome)
    {
        // A quick failure or a skipped package says little about the next installation.
        if (!outcome.IsUpdated || outcome.DurationSeconds is not (>= 1 and <= 86400)) return;
        ref double average = ref (outcome.Source == StoreAppUpdates.Source ? ref _storeSeconds : ref _wingetSeconds);
        var sample = Math.Clamp(outcome.DurationSeconds, average / 4, average * 4);
        average += 0.3 * (sample - average);
    }
}
