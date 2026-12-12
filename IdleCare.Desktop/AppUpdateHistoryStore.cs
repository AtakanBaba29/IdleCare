using System.Text.Json;

namespace IdleCare.Desktop;

internal static class AppUpdateHistoryStore
{
    private const int RetainedEntries = 1000;
    private const string MutexName = @"Local\IdleCare.AppUpdateHistory";
    private static string HistoryPath => Path.Combine(IdleCarePaths.UserStateDirectory, "app-update-history.jsonl");

    public static void Append(AppUpdateOutcome outcome)
    {
        try
        {
            Directory.CreateDirectory(IdleCarePaths.UserStateDirectory);
            var path = HistoryPath;
            var line = JsonSerializer.Serialize(outcome with { Detail = HistoryFile.LimitDetail(outcome.Detail) });
            HistoryFile.WithLock(MutexName, () =>
            {
                if (HistoryFile.TryAppend(path, line)) return;
                // Leave space for the next updates instead of rewriting the entire file on every append.
                var existing = HistoryFile.ReadNewest(path).Where(row => ParseOutcome(row) is not null);
                HistoryFile.Replace(path, existing.Prepend(line), RetainedEntries, HistoryFile.MaximumBytes * 3 / 4);
            });
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static IReadOnlyList<AppUpdateOutcome> ReadLatest(int count = 300)
    {
        try { return ReadValid(HistoryFile.ReadNewest(HistoryPath), count); }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    internal static AppUpdateOutcome[] ReadValid(IEnumerable<string> newestFirst, int count)
        => newestFirst.Select(ParseOutcome).OfType<AppUpdateOutcome>()
            .Take(Math.Clamp(count, 1, RetainedEntries)).ToArray();

    private static AppUpdateOutcome? ParseOutcome(string line)
    {
        try
        {
            var item = JsonSerializer.Deserialize<AppUpdateOutcome>(line);
            return item is { Id.Length: > 0, Status.Length: > 0, Source: not null,
                CurrentVersion: not null, AvailableVersion: not null } ? item : null;
        }
        catch (JsonException) { return null; }
    }
}
