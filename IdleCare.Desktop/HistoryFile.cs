using System.Text;

namespace IdleCare.Desktop;

// Both histories are UTF-8 JSON lines. Keep complete records and include the final
// newline in the byte budget. The replacement is written beside the original.
internal static class HistoryFile
{
    internal const int MaximumBytes = 2 * 1024 * 1024;
    private const int DetailCharacters = 64 * 1024;
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private static readonly int NewlineBytes = Utf8.GetByteCount(Environment.NewLine);

    internal static string LimitDetail(string text, int maximum = DetailCharacters)
    {
        if (text.Length <= maximum) return text;
        int end = maximum - 1;
        if (end > 0 && char.IsHighSurrogate(text[end - 1])) end--;
        return text[..end] + "…";
    }

    internal static IEnumerable<string> LimitDetails(IEnumerable<string> details)
    {
        int left = DetailCharacters;
        foreach (var detail in details)
        {
            if (left <= 0) yield break;
            var saved = LimitDetail(detail, left);
            yield return saved;
            left -= saved.Length;
        }
    }

    internal static IEnumerable<string> ReadNewest(string path)
    {
        if (!File.Exists(path)) return [];
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // Earlier releases could leave an oversized file. Bound memory even during recovery.
        if (file.Length > MaximumBytes) file.Seek(-MaximumBytes, SeekOrigin.End);
        using var reader = new StreamReader(file, Utf8);
        var lines = new Stack<string>();
        while (reader.ReadLine() is { } line)
            if (!string.IsNullOrWhiteSpace(line)) lines.Push(line);
        return lines;
    }

    internal static bool TryAppend(string path, string line)
    {
        using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        if (file.Length + Utf8.GetByteCount(line) + NewlineBytes > MaximumBytes) return false;
        if (file.Length > 0)
        {
            file.Seek(-1, SeekOrigin.End);
            if (file.ReadByte() != '\n') return false; // Recover an interrupted write before appending.
        }
        file.Write(Utf8.GetBytes(line + Environment.NewLine));
        return true;
    }

    internal static IReadOnlyList<string> Retain(IEnumerable<string> newestFirst, int maximumEntries, int maximumBytes)
    {
        var retained = new List<string>();
        foreach (var line in newestFirst.Take(maximumEntries))
        {
            var size = Utf8.GetByteCount(line) + NewlineBytes;
            if (size > maximumBytes) break;
            retained.Add(line);
            maximumBytes -= size;
        }
        retained.Reverse();
        return retained;
    }

    internal static void Replace(string path, IEnumerable<string> newestFirst, int maximumEntries, int maximumBytes = MaximumBytes)
    {
        var lines = Retain(newestFirst, maximumEntries, maximumBytes);
        if (lines.Count == 0) throw new IOException("Geçmiş kaydı boyut sınırını aşıyor.");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temporary, lines, Utf8);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    internal static void WithLock(string name, Action action)
    {
        using var mutex = new Mutex(false, name);
        bool acquired;
        try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(15)); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) throw new IOException("Geçmiş kilidi alınamadı.");
        try { action(); }
        finally { mutex.ReleaseMutex(); }
    }
}
