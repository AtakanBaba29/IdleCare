namespace IdleCare.Desktop;

// Old records hold a moving average without a sample count. Treat it as one observation.
internal sealed class StepHistory : Dictionary<string, double>
{
    internal Dictionary<string, int> Samples { get; } = new(StringComparer.Ordinal);

    internal bool CanEstimate(string name) => ContainsKey(name) && Samples.GetValueOrDefault(name) >= 2;

    internal void Learn(string name, double seconds)
    {
        if (seconds is not (>= 3 and <= 86400)) return;
        if (TryGetValue(name, out var average))
        {
            this[name] = average * 0.65 + seconds * 0.35;
            Samples[name] = Math.Min(10000, Samples.GetValueOrDefault(name, 1) + 1);
        }
        else
        {
            this[name] = seconds;
            Samples[name] = 1;
        }
    }

    internal static StepHistory Read(JsonElement root)
    {
        var history = new StepHistory();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("StepDurations", out var durations)
            || durations.ValueKind != JsonValueKind.Object) return history;
        root.TryGetProperty("StepSamples", out var samples);
        foreach (var property in durations.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetDouble(out var seconds)
                || seconds is not (>= 3 and <= 86400)) continue;
            history[property.Name] = seconds;
            history.Samples[property.Name] = samples.ValueKind == JsonValueKind.Object
                && samples.TryGetProperty(property.Name, out var value) && value.ValueKind == JsonValueKind.Number
                && value.TryGetInt32(out var count) && count is >= 1 and <= 10000 ? count : 1;
        }
        return history;
    }
}
