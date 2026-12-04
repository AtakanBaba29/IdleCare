using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace IdleCare.Desktop;

public sealed record MonitorSegment(string Text, string Tone = "Gray", bool Bold = false);
public sealed record MonitorLine(IReadOnlyList<MonitorSegment> Segments, bool IsBlank = false)
{
    public static MonitorLine Text(string text, string tone = "Gray", bool bold = false) => new([new MonitorSegment(text, tone, bold)]);
    public static MonitorLine Pair(string label, string value, string valueTone = "White") => new([new MonitorSegment(label, "Gray"), new MonitorSegment(value, valueTone)]);
    public static MonitorLine Blank() => new([], true);
}

public static class MonitorStatusReader
{
    private sealed record Step(string Name, string Short, int ExpectedSeconds);
    private sealed record State(DateTime LastRun, DateTime LastHeavy, List<string> Done, List<string> Summary, Dictionary<string, double> StepDurations);
    private sealed record Status(string? Phase, string? Step, string? StepName, string? Info, double IdleMin, int NeedMin, DateTime? StepStarted, DateTime? Updated, int Pid, bool Manual, DateTime? Until, string? RestartPhase);
    private static readonly object CacheLock = new();
    private static DateTimeOffset _scheduledTaskStateCachedAt = DateTimeOffset.MinValue;
    private static int? _scheduledTaskStateCache;
    private static DateTimeOffset _recentEventsCachedAt = DateTimeOffset.MinValue;
    private static string[] _recentEventsCache = [];
    private static readonly TimeSpan ScheduledTaskCacheDuration = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan RecentEventsCacheDuration = TimeSpan.FromSeconds(10);

    private static readonly Step[] Steps =
    [
        new("GeriYukleme", "Geri yükleme noktası", 25), new("Temp", "Geçici dosyalar", 5),
        new("Indirilenler", "İndirilenler temizliği", 3), new("Onbellek", "Önbellekler (DNS/Store)", 10),
        new("Disk", "Disk ve sistem sağlığı", 5), new("Olaylar", "Olay günlüğü taraması", 3),
        new("WinUpdate", "Windows güncellemeleri", 45), new("Suruculer", "Sürücü güncellemeleri", 30),
        new("Uygulamalar", "Uygulamalar (winget)", 70), new("Kullanilmayanlar", "Kullanılmayan uygulamalar", 6),
        new("DefenderGuncelle", "Defender tanımları", 12), new("DefenderTarama", "Defender hızlı tarama", 85),
        new("AgirIsler", "Bileşen temizliği (DISM)", 150)
    ];

    public static IReadOnlyList<MonitorLine> Build(
        MaintenanceSettings settings,
        bool localMaintenanceRunning = false,
        string? localMaintenanceMessage = null,
        string? localStepName = null,
        DateTime? localStepStartedAt = null,
        bool applicationUpdateOnly = false)
    {
        var now = DateTime.Now;
        var state = ReadState();
        if (settings.LastMaintenanceAt is { } lastMaintenance && lastMaintenance.LocalDateTime > state.LastRun)
            state = state with { LastRun = lastMaintenance.LocalDateTime, Done = [], Summary = [] };
        var background = ReadStatus("durum.json");
        var manual = ReadStatus("durum-elle.json");
        var restart = ReadStatus("restart.json");
        var task = GetCachedScheduledTaskState();
        var active = IsLiveMaintenance(manual) ? manual : IsLiveMaintenance(background) ? background : null;
        var done = applicationUpdateOnly ? new List<string>() : state.Done;
        if (localMaintenanceRunning && active is null)
        {
            active = new Status("Bakim", localMaintenanceMessage ?? "C# bakım adımı çalışıyor", localStepName ?? "Local", localMaintenanceMessage, -1, 0,
                localStepStartedAt ?? now, now, Environment.ProcessId, true, null, null);
        }

        var lastHeavy = settings.LastHeavyMaintenanceAt?.LocalDateTime ?? state.LastHeavy;
        var manualHeavy = !applicationUpdateOnly && (localMaintenanceRunning || (manual is { Manual: true } && IsLiveMaintenance(manual)))
            && settings.EskiBilesenleriTemizle && settings.ResetBase;
        var heavyDue = manualHeavy || (settings.HaftalikAgirIsler && (lastHeavy == DateTime.MinValue || (now - lastHeavy).TotalDays >= 7 || done.Contains("AgirIsler")));
        var steps = applicationUpdateOnly
            ? Steps.Where(step => step.Name == "Uygulamalar").ToArray()
            : Steps.Where(step => step.Name != "AgirIsler" || heavyDue).ToArray();
        var restartActive = restart is { Pid: > 0 } && IsProcessRunning(restart.Pid);
        var completionStatus = manual?.Phase == "Tamamlandi" ? manual : background?.Phase == "Tamamlandi" ? background : null;
        var recentCompletion = (completionStatus?.Updated is { } completedAt && (now - completedAt).TotalSeconds is >= 0 and <= 30)
            || (!applicationUpdateOnly && state.LastRun > DateTime.MinValue && (now - state.LastRun).TotalSeconds is >= 0 and <= 30);
        var lines = new List<MonitorLine>
        {
            new([new MonitorSegment("IdleCare  ", "Cyan", true), new MonitorSegment("• Bilgisayar Bakım & Güncelleme Sistemi", "White", true), new MonitorSegment($"   {now:HH:mm:ss}", "DarkGray")]),
            MonitorLine.Text(new string('─', 64), "DarkGray")
        };

        if (task is null)
            lines.Add(MonitorLine.Pair("Arka plan    : ", "KURULU DEĞİL  (otomatik izleme görevi bulunamadı)", "Red"));
        else if (task == 4)
            lines.Add(MonitorLine.Pair("Arka plan    : ", "● Çalışıyor, bilgisayarı izliyor", "Green"));
        else
            lines.Add(MonitorLine.Pair("Arka plan    : ", $"ÇALIŞMIYOR (görev durumu: {task})", "Red"));

        if (active is not null)
        {
            var kind = active.Manual ? "elle başlatıldı" : "otomatik başlatıldı";
            lines.Add(MonitorLine.Pair("Durum        : ", $"▶ BAKIM ÇALIŞIYOR ({kind})", "Green"));
            var remaining = GetEstimatedRemainingSeconds(active, steps, done, state.StepDurations, now);
            var percent = GetEstimatedProgress(active, steps, done, state.StepDurations, now);
            var stepOverdue = IsCurrentStepOverdue(active, steps, done, state.StepDurations, now);
            lines.Add(new MonitorLine([new("İlerleme     : ", "Gray"), new('[' + GetBar(percent / 100d, 24) + ']', "Cyan"), new($" %{percent}  ({done.Count}/{steps.Length} adım)", "White")]));
            var etaSegments = new List<MonitorSegment> { new("Kalan Süre   : ", "Gray") };
            if (stepOverdue)
            {
                etaSegments.Add(new("Aktif adımın bitişi ölçülüyor", "Yellow"));
                if (remaining > 0)
                {
                    etaSegments.Add(new("; sonraki adımlar yaklaşık ", "Yellow"));
                    etaSegments.Add(new(FormatSpan(TimeSpan.FromSeconds(remaining), settings.Language), "Yellow"));
                }
                etaSegments.Add(new(".", "Yellow"));
            }
            else
                etaSegments.Add(new($"~{FormatSpan(TimeSpan.FromSeconds(remaining), settings.Language)}   (Tahmini bitiş: {now.AddSeconds(remaining):dd.MM HH:mm})", "Yellow"));
            lines.Add(new MonitorLine(etaSegments));
            if (!string.IsNullOrWhiteSpace(active.Step)) lines.Add(MonitorLine.Pair("Aktif Adım   : ", active.Step, "White"));
        }
        else
        {
            if (recentCompletion)
            {
                lines.Add(MonitorLine.Pair("Durum        : ", "✓ Bakım tamamlandı", "Green"));
                lines.Add(MonitorLine.Pair("Kalan Süre   : ", "~0 sn (Bakım tamamlandı)", "Green"));
            }
            else
            {
                lines.Add(MonitorLine.Pair("Durum        : ", "○ Bekliyor", "Yellow"));
                lines.Add(MonitorLine.Pair("             : ", string.IsNullOrWhiteSpace(background?.Info) ? "bilgi bekleniyor" : background.Info, "DarkGray"));
                if (background is { NeedMin: > 0, IdleMin: >= 0 })
                {
                    var idle = background.IdleMin;
                    if (background.Updated is { } updated)
                    {
                        var ageSeconds = (now - updated).TotalSeconds;
                        if (ageSeconds is >= 0 and < 65) idle += ageSeconds / 60d;
                    }
                    idle = Math.Min(idle, background.NeedMin);
                    lines.Add(new([new("Hareketsiz   : ", "Gray"), new('[' + GetBar(idle / background.NeedMin, 24) + ']', "Cyan"), new($" {idle:N1} / {background.NeedMin} dk", "Gray")]));
                }
            }
        }

        if (restartActive)
        {
            if (restart is { RestartPhase: "RestartCountdown", Until: { } until })
            {
                var left = Math.Max(0, (until - now).TotalSeconds);
                lines.Add(MonitorLine.Pair("Yeniden başlatma: ", $"boşta · {Math.Floor(left / 60):0} dk {left % 60:0} sn kaldı (İzleme'den iptal edilebilir)", "Yellow"));
            }
            else lines.Add(MonitorLine.Pair("Yeniden başlatma: ", "güncelleme istedi; bilgisayarın boşta kalması bekleniyor (iptal edilebilir)", "Yellow"));
        }

        if (state.LastRun > DateTime.MinValue)
        {
            var next = state.LastRun.AddHours(settings.BakimAraligiSaat);
            lines.Add(MonitorLine.Pair("Son bakım    : ", $"{state.LastRun:dd.MM.yyyy HH:mm}   ({FormatSpan(now - state.LastRun, settings.Language)} önce)", "White"));
            lines.Add(MonitorLine.Pair("Sonraki      : ", next > now ? $"en erken {next:dd.MM.yyyy HH:mm}   ({FormatSpan(next - now, settings.Language)} sonra)" : "zamanı geldi, bilgisayar boşta kalınca başlar", next > now ? "White" : "Yellow"));
        }
        else lines.Add(MonitorLine.Pair("Son bakım    : ", "henüz tamamlanmadı", "Yellow"));

        var inCycle = active is not null || done.Count > 0;
        if (inCycle)
        {
            lines.Add(MonitorLine.Blank());
            lines.Add(MonitorLine.Text("Adımlar", "Cyan", true));
            foreach (var step in steps)
            {
                if (done.Contains(step.Name)) lines.Add(new([new("  [x] ", "Green", true), new(step.Short, "Gray")]));
                else if (active?.StepName == step.Name) lines.Add(new([new("  [>] ", "Cyan", true), new(step.Short, "White", true), new(active.StepStarted is { } started ? "  (" + FormatSpan(now - started, settings.Language) + ")" : string.Empty, "Yellow")]));
                else lines.Add(new([new("  [ ] ", "DarkGray"), new(step.Short, "DarkGray")]));
            }
        }

        var summaries = GetSummaryItems(state.Summary);
        if (summaries.Count > 0)
        {
            lines.Add(MonitorLine.Blank());
            lines.Add(MonitorLine.Text(inCycle ? "Bu bakımın sonuçları" : "Son bakımın sonuçları", "Cyan", true));
            lines.AddRange(summaries.Select(item => new MonitorLine([new(item.Warn ? "  ! " : "  ✓ ", item.Warn ? "Yellow" : "Green", true), new(item.Text, item.Warn ? "Yellow" : "Gray")])));
        }

        lines.Add(MonitorLine.Blank());
        lines.Add(MonitorLine.Text("Son olaylar", "Cyan", true));
        foreach (var entry in ReadRecentEvents()) lines.Add(MonitorLine.Text("  " + entry, "DarkGray"));
        return lines;
    }

    private static string GetBar(double value, int width)
    {
        var blocks = (int)Math.Round(Math.Clamp(value, 0, 1) * width);
        return new string('=', blocks) + new string('-', width - blocks);
    }

    private static string FormatSpan(TimeSpan span, string language)
    {
        if (span.TotalSeconds < 0) span = TimeSpan.Zero;
        if (language == "ru-RU")
        {
            if (span.TotalHours >= 1) return $"{(int)Math.Floor(span.TotalHours)} ч {span.Minutes} мин";
            if (span.TotalMinutes >= 1) return $"{(int)Math.Floor(span.TotalMinutes)} мин {span.Seconds} с";
            return $"{(int)span.TotalSeconds} с";
        }
        if (language is "en-GB" or "en-US")
        {
            if (span.TotalHours >= 1) return $"{(int)Math.Floor(span.TotalHours)} hr {span.Minutes} min";
            if (span.TotalMinutes >= 1) return $"{(int)Math.Floor(span.TotalMinutes)} min {span.Seconds} sec";
            return $"{(int)span.TotalSeconds} sec";
        }
        if (span.TotalHours >= 1) return $"{(int)Math.Floor(span.TotalHours)} sa {span.Minutes} dk";
        if (span.TotalMinutes >= 1) return $"{(int)Math.Floor(span.TotalMinutes)} dk {span.Seconds} sn";
        return $"{(int)span.TotalSeconds} sn";
    }

    private static int GetEstimatedRemainingSeconds(Status active, IReadOnlyList<Step> steps, IReadOnlyCollection<string> done, IReadOnlyDictionary<string, double> durations, DateTime now)
    {
        var total = 0d;
        foreach (var step in steps)
        {
            if (done.Contains(step.Name)) continue;
            var expected = GetExpectedSeconds(step, durations);
            if (step.Name == active.StepName && active.StepStarted is { } started)
            {
                var elapsed = Math.Max(0, (now - started).TotalSeconds);
                expected = Math.Max(0, expected - elapsed);
            }
            total += expected;
        }
        return Math.Clamp((int)Math.Ceiling(total), 0, 24 * 60 * 60);
    }

    private static bool IsCurrentStepOverdue(Status active, IReadOnlyList<Step> steps, IReadOnlyCollection<string> done, IReadOnlyDictionary<string, double> durations, DateTime now)
    {
        var current = steps.FirstOrDefault(step => step.Name == active.StepName);
        if (current is null || done.Contains(current.Name)) return true;
        if (active.StepStarted is not { } started) return false;
        return Math.Max(0, (now - started).TotalSeconds) >= GetExpectedSeconds(current, durations);
    }

    private static int GetEstimatedProgress(Status active, IReadOnlyList<Step> steps, IReadOnlyCollection<string> done, IReadOnlyDictionary<string, double> durations, DateTime now)
    {
        var total = steps.Sum(step => GetExpectedSeconds(step, durations));
        if (total <= 0) return 0;
        var completed = steps.Where(step => done.Contains(step.Name)).Sum(step => GetExpectedSeconds(step, durations));
        var current = steps.FirstOrDefault(step => step.Name == active.StepName);
        if (current is not null && active.StepStarted is { } started && !done.Contains(current.Name))
        {
            var expected = GetExpectedSeconds(current, durations);
            var elapsed = Math.Max(0, (now - started).TotalSeconds);
            var fraction = Math.Clamp(elapsed / expected, 0.02, 0.95);
            completed += expected * fraction;
        }
        return Math.Clamp((int)Math.Round(100d * completed / total), 0, 99);
    }

    private static double GetExpectedSeconds(Step step, IReadOnlyDictionary<string, double> durations)
        => durations.TryGetValue(step.Name, out var historic) && historic is >= 3 and <= 86400
            ? historic
            : step.ExpectedSeconds;

    private static State ReadState()
    {
        var root = ReadJson("state.json");
        if (root is null) return new(DateTime.MinValue, DateTime.MinValue, [], [], new(StringComparer.Ordinal));
        var done = GetArray(root.Value, "Done").Select(item => item.GetString() ?? "").Where(item => item.Length > 0).ToList();
        var summary = GetArray(root.Value, "Summary").Select(item => item.GetString() ?? "").Where(item => item.Length > 0).ToList();
        var durations = new Dictionary<string, double>(StringComparer.Ordinal);
        if (root.Value.TryGetProperty("StepDurations", out var durationObject) && durationObject.ValueKind == JsonValueKind.Object)
            foreach (var property in durationObject.EnumerateObject()) if (property.Value.TryGetDouble(out var value)) durations[property.Name] = value;
        return new(ReadDate(root.Value, "LastRun") ?? DateTime.MinValue, ReadDate(root.Value, "LastHeavy") ?? DateTime.MinValue, done, summary, durations);
    }

    private static Status? ReadStatus(string name)
    {
        var root = ReadJson(name);
        if (root is null) return null;
        return new(
            GetString(root.Value, "Phase"), GetString(root.Value, "Step"), GetString(root.Value, "StepName"), GetString(root.Value, "Info"),
            GetDouble(root.Value, "IdleMin", -1), GetInt(root.Value, "NeedMin"), ReadDate(root.Value, "StepStarted"), ReadDate(root.Value, "Updated"),
            GetInt(root.Value, "Pid"), GetBool(root.Value, "Manual"), ReadDate(root.Value, "Until"), GetString(root.Value, "Phase"));
    }

    private static JsonElement? ReadJson(string name)
    {
        foreach (var path in IdleCarePaths.FindStateFiles(name))
        {
            try { using var document = JsonDocument.Parse(File.ReadAllText(path)); return document.RootElement.Clone(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (JsonException) { }
        }
        return null;
    }

    private static bool IsLiveMaintenance(Status? status) => status is { Phase: "Bakim", Pid: > 0 } && IsProcessRunning(status.Pid);
    private static bool IsProcessRunning(int pid) { try { using var process = Process.GetProcessById(pid); return !process.HasExited; } catch (ArgumentException) { return false; } catch (InvalidOperationException) { return false; } }

    public static int? GetScheduledTaskState()
    {
        object? service = null;
        try
        {
            var serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType is null) return null;
            service = Activator.CreateInstance(serviceType);
            serviceType.InvokeMember("Connect", System.Reflection.BindingFlags.InvokeMethod, null, service, null);
            var folder = serviceType.InvokeMember("GetFolder", System.Reflection.BindingFlags.InvokeMethod, null, service, ["\\"]);
            if (folder is null) return null;
            var task = folder.GetType().InvokeMember("GetTask", System.Reflection.BindingFlags.InvokeMethod, null, folder, ["IdleCare"]);
            if (task is null) return null;
            return Convert.ToInt32(task.GetType().InvokeMember("State", System.Reflection.BindingFlags.GetProperty, null, task, null), CultureInfo.InvariantCulture);
        }
        catch { return null; }
        finally { if (service is not null && Marshal.IsComObject(service)) Marshal.ReleaseComObject(service); }
    }

    public static int? GetCachedScheduledTaskState()
    {
        lock (CacheLock)
        {
            var now = DateTimeOffset.UtcNow;
            if (now - _scheduledTaskStateCachedAt >= ScheduledTaskCacheDuration)
            {
                _scheduledTaskStateCache = GetScheduledTaskState();
                _scheduledTaskStateCachedAt = now;
            }
            return _scheduledTaskStateCache;
        }
    }

    public static void InvalidateScheduledTaskStateCache()
    {
        lock (CacheLock) _scheduledTaskStateCachedAt = DateTimeOffset.MinValue;
    }

    public static bool IsMaintenanceRunning() => IsLiveMaintenance(ReadStatus("durum-elle.json")) || IsLiveMaintenance(ReadStatus("durum.json"));
    public static bool IsManualMaintenanceRunning() => IsLiveMaintenance(ReadStatus("durum-elle.json"));

    public static string? GetManualMaintenanceProgress()
    {
        var status = ReadStatus("durum-elle.json");
        if (!IsLiveMaintenance(status)) return null;
        return string.IsNullOrWhiteSpace(status!.Info) ? status.Step : status.Info;
    }

    public static bool IsRestartPending()
    {
        var restart = ReadStatus("restart.json");
        return restart is { Pid: > 0 } && IsProcessRunning(restart.Pid);
    }

    private static List<(string Text, bool Warn, int Order)> GetSummaryItems(IEnumerable<string> raw)
    {
        var order = new[] { "GeriYukleme", "Temp", "Indirilenler", "Onbellek", "Disk", "PilSagligi", "Sistem", "Olaylar", "WinUpdate", "Suruculer", "Uygulamalar", "Kullanilmayanlar", "Defender", "Agir", "SaglikEgilimi", "SaglikGecmisi" };
        return raw.Select(line => line.Split('|', 3))
            .Where(parts => parts.Length == 3)
            .Select(parts => (parts[2], parts[1] == "W", Array.IndexOf(order, parts[0]) is var index && index >= 0 ? index : 99))
            .OrderBy(item => item.Item3).ToList();
    }

    private static IEnumerable<string> ReadRecentEvents()
    {
        lock (CacheLock)
        {
            var now = DateTimeOffset.UtcNow;
            if (now - _recentEventsCachedAt < RecentEventsCacheDuration) return _recentEventsCache;
            var path = Path.Combine(IdleCarePaths.LogDirectory, "idlecare.log");
            try { _recentEventsCache = File.ReadLines(path).Where(line => line.Length >= 10 && char.IsDigit(line[0]) && line[2] == ':' && line[5] == ':' && line[8] == ' ').TakeLast(5).ToArray(); }
            catch (IOException) { _recentEventsCache = []; }
            catch (UnauthorizedAccessException) { _recentEventsCache = []; }
            _recentEventsCachedAt = now;
            return _recentEventsCache;
        }
    }

    private static IEnumerable<JsonElement> GetArray(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : [];
    private static string? GetString(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static int GetInt(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;
    private static double GetDouble(JsonElement root, string name, double fallback = 0) => root.TryGetProperty(name, out var value) && value.TryGetDouble(out var number) ? number : fallback;
    private static bool GetBool(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    private static DateTime? ReadDate(JsonElement root, string name) => root.TryGetProperty(name, out var value) && DateTime.TryParse(value.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date) ? date.ToLocalTime() : null;
}
