using System.Text;
using System.Text.Json;

namespace IdleCare.Desktop;

internal static class AppUpdateHistoryStore
{
    private static readonly object Sync = new();
    private const int RetainedEntries = 1000;
    private const long MaximumHistoryBytes = 2 * 1024 * 1024;
    private static string HistoryPath => Path.Combine(IdleCarePaths.UserStateDirectory, "app-update-history.jsonl");

    public static void Append(AppUpdateOutcome outcome)
    {
        lock (Sync)
        {
            try
            {
                Directory.CreateDirectory(IdleCarePaths.UserStateDirectory);
                var path = HistoryPath;
                File.AppendAllText(path, JsonSerializer.Serialize(outcome) + Environment.NewLine, new UTF8Encoding(false));
                if (new FileInfo(path).Length <= MaximumHistoryBytes) return;
                var retained = File.ReadLines(path).TakeLast(RetainedEntries).ToArray();
                File.WriteAllLines(path, retained, new UTF8Encoding(false));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public static IReadOnlyList<AppUpdateOutcome> ReadLatest(int count = 300)
    {
        lock (Sync)
        {
            try
            {
                if (!File.Exists(HistoryPath)) return [];
                return File.ReadLines(HistoryPath)
                    .TakeLast(Math.Clamp(count, 1, RetainedEntries))
                    .Reverse()
                    .Select(ParseOutcome)
                    .Where(outcome => outcome is not null)
                    .Cast<AppUpdateOutcome>()
                    .ToArray();
            }
            catch (IOException) { return []; }
            catch (UnauthorizedAccessException) { return []; }
        }
    }

    private static AppUpdateOutcome? ParseOutcome(string line)
    {
        try
        {
            var item = JsonSerializer.Deserialize<AppUpdateOutcome>(line);
            return item is { Id.Length: > 0, Status.Length: > 0, CurrentVersion: not null, AvailableVersion: not null } ? item : null;
        }
        catch (JsonException) { return null; }
    }
}
