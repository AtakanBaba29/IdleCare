using System.Diagnostics;
using System.Text.Json.Serialization;

namespace IdleCare.Desktop;

internal sealed record AppBatchProgress(int Total, int Processed, int Updated, DateTimeOffset? Started,
    double CurrentSeconds, double QueuedSeconds)
{
    public long? StartedTick { get; init; }
    public bool HasHistory { get; init; }
    public bool QueueKnown { get; init; }
    public PackageSample? Sample { get; init; }

    [JsonIgnore]
    public bool IsValid => Total is > 0 and <= 100000 && Processed >= 0 && Processed <= Total
        && Updated >= 0 && Updated <= Processed && CurrentSeconds is >= 0 and <= 86400
        && QueuedSeconds is >= 0 and <= 8640000000
        && (Sample is null || (StartedTick is { } startTick && Sample.Tick >= startTick
            && Sample.Percent is >= 0 and <= 100 && Sample.RemainingSeconds is null or (>= 0 and <= 86400)))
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

internal sealed record PackageSample(int Percent, long Tick, double? RemainingSeconds);

internal sealed record WindowsUpdateProgress(bool Installing, int Percent, DateTimeOffset Started, double? ProjectedSeconds,
    long? SampleTick = null);

internal sealed class AppBatchTracker
{
    private int _storeLeft;
    private int _wingetLeft;
    private double _storeSeconds = 40;
    private double _wingetSeconds = 30;
    private int _storeSamples;
    private int _wingetSamples;
    private long _phaseStart;
    private readonly Stopwatch _clock = new();
    public AppBatchProgress Snapshot { get; private set; }

    public AppBatchTracker(IReadOnlyCollection<WingetUpgradeEntry> updates, int alreadyProcessed = 0,
        IEnumerable<AppUpdateOutcome>? history = null)
    {
        _storeLeft = updates.Count(item => item.Source == StoreAppUpdates.Source);
        _wingetLeft = updates.Count - _storeLeft;
        foreach (var previous in history ?? AppUpdateHistoryStore.ReadLatest(60).Reverse()) Learn(previous);
        Snapshot = new(updates.Count + alreadyProcessed, alreadyProcessed, 0, null, 0, QueuedSeconds);
    }

    private double QueuedSeconds => _storeLeft * _storeSeconds + _wingetLeft * _wingetSeconds;
    private bool QueueKnown => (_storeLeft == 0 || _storeSamples >= 2) && (_wingetLeft == 0 || _wingetSamples >= 2);

    public void Begin(string source, long? nowTick = null)
    {
        var store = source == StoreAppUpdates.Source;
        if (store) _storeLeft--;
        else _wingetLeft--;
        _phaseStart = nowTick ?? Environment.TickCount64;
        Snapshot = Snapshot with
        {
            Started = DateTimeOffset.Now,
            StartedTick = _phaseStart,
            Sample = null,
            HasHistory = (store ? _storeSamples : _wingetSamples) >= 2,
            QueueKnown = QueueKnown,
            CurrentSeconds = store ? _storeSeconds : _wingetSeconds,
            QueuedSeconds = QueuedSeconds
        };
        _clock.Restart();
    }

    internal void BeginAttempt(bool retry = false)
    {
        _phaseStart = Environment.TickCount64;
        Snapshot = Snapshot with { Sample = null, HasHistory = !retry && Snapshot.HasHistory };
    }

    internal bool ReportPercent(int percent, long tick)
    {
        if (percent is < 0 or > 100 || Snapshot.Started is null || tick < _phaseStart) return false;
        if (Snapshot.Sample is { } previous)
        {
            if (tick < previous.Tick || percent == previous.Percent) return false;
            if (percent < previous.Percent)
            {
                if (previous.Percent < 100) return false;
                _phaseStart = tick;
            }
        }
        var elapsed = (tick - _phaseStart) / 1000d;
        double? remaining = percent >= 5 && elapsed >= 3 ? elapsed * (100 - percent) / percent : null;
        Snapshot = Snapshot with { Sample = new(percent, tick, remaining) };
        return true;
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
            StartedTick = null,
            Sample = null,
            QueueKnown = QueueKnown,
            CurrentSeconds = 0,
            QueuedSeconds = QueuedSeconds
        };
        return outcome;
    }

    private void Learn(AppUpdateOutcome outcome)
    {
        // A quick failure or a skipped package says little about the next installation.
        if (!outcome.IsUpdated || outcome.DurationSeconds is not (>= 1 and <= 86400)) return;
        var store = outcome.Source == StoreAppUpdates.Source;
        ref int samples = ref (store ? ref _storeSamples : ref _wingetSamples);
        ref double average = ref (store ? ref _storeSeconds : ref _wingetSeconds);
        if (++samples == 1)
        {
            average = outcome.DurationSeconds;
            return;
        }
        var sample = Math.Clamp(outcome.DurationSeconds, average / 4, average * 4);
        average += 0.3 * (sample - average);
    }
}
