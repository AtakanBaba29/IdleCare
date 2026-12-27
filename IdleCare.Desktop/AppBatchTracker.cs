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
    private sealed class SourceTiming(int left, double seconds)
    {
        internal int Left = left;
        internal double Seconds = seconds;
        internal int Samples;
        internal bool HasHistory => Samples >= 2;
    }

    private readonly Dictionary<string, SourceTiming> _sources;
    private long _phaseStart;
    private readonly Stopwatch _clock = new();
    public AppBatchProgress Snapshot { get; private set; }

    public AppBatchTracker(IReadOnlyCollection<WingetUpgradeEntry> updates, int alreadyProcessed = 0,
        IEnumerable<AppUpdateOutcome>? history = null)
    {
        // A working WinGet estimate says nothing about the separate Store or Epic installer.
        _sources = updates.GroupBy(item => item.Source, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => new SourceTiming(group.Count(),
                group.Key.Equals(StoreAppUpdates.Source, StringComparison.OrdinalIgnoreCase) ? 40 : 30),
                StringComparer.OrdinalIgnoreCase);
        foreach (var previous in history ?? AppUpdateHistoryStore.ReadLatest(60).Reverse()) Learn(previous);
        Snapshot = new(updates.Count + alreadyProcessed, alreadyProcessed, 0, null, 0, QueuedSeconds);
    }

    private double QueuedSeconds => _sources.Values.Sum(source => source.Left * source.Seconds);
    private bool QueueKnown => _sources.Values.All(source => source.Left == 0 || source.HasHistory);

    public void Begin(string source, long? nowTick = null)
    {
        var timing = _sources[source];
        timing.Left--;
        _phaseStart = nowTick ?? Environment.TickCount64;
        Snapshot = Snapshot with
        {
            Started = DateTimeOffset.Now,
            StartedTick = _phaseStart,
            Sample = null,
            HasHistory = timing.HasHistory,
            QueueKnown = QueueKnown,
            CurrentSeconds = timing.Seconds,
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
        if (!_sources.TryGetValue(outcome.Source, out var timing)) return;
        if (++timing.Samples == 1)
        {
            timing.Seconds = outcome.DurationSeconds;
            return;
        }
        var sample = Math.Clamp(outcome.DurationSeconds, timing.Seconds / 4, timing.Seconds * 4);
        timing.Seconds += 0.3 * (sample - timing.Seconds);
    }
}
