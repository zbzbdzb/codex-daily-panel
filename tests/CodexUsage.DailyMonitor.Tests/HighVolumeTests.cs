using System.Globalization;
using System.Text;
using System.Text.Json;
using CodexUsage.Daily;
using CodexUsage.DailyPanel;

internal static class HighVolumeTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 23, 12, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync(string? scenario = null)
    {
        if (scenario is null or "history") await HistoryAsync();
        if (scenario is null or "today") await TodayAsync();
        if (scenario is null or "many") await ManyAsync();
        if (scenario is null or "rollover") await RetiredAsync(rollover: true);
        if (scenario is null or "replacement") await RetiredAsync(rollover: false);
        if (scenario is null or "generations") await RepeatedReplacementsAsync();
        if (scenario is null or "backlog") await BacklogAsync();
        if (scenario is null or "idle") await IdleAsync();
        if (scenario is null or "parallel") await ParallelActivityAsync();
    }

    private static async Task HistoryAsync()
    {
        using var files = new Fixture();
        var path = files.Write("root", Now.AddDays(-1), 25_001);
        // A correction for yesterday stays there even when it arrives after
        // midnight. Two distinct new requests arrive beyond the old boundary.
        Append(path, Row("root", 1, Now.AddMinutes(-5), 8) + Row("root", 25_002, Now.AddMinutes(-4)));
        using var monitor = new SessionLogMonitor(files.Home, TimeZoneInfo.Utc);
        Check(await ReadAsync(monitor), 10, 2, 7, 1);
        Append(path, Row("root", 25_003, Now.AddMinutes(-3)) + Row("root", 25_002, Now.AddMinutes(-2), 5));
        Check(await ReadAsync(monitor), 20, 7, 14, 2);
        Check(await ReadAsync(monitor), 20, 7, 14, 2);
        using var fresh = new SessionLogMonitor(files.Home, TimeZoneInfo.Utc);
        Check(await ReadAsync(fresh), 20, 7, 14, 2);
        Console.WriteLine("PASS: historical requests cannot evict today's tail or move a correction into today");
    }

    private static async Task IdleAsync()
    {
        using var files = new Fixture();
        var path = files.Write("root", Now.AddMinutes(-1), 10_000);
        var starts = new[] { "t", "other" }.Select((id, i) => JsonSerializer.Serialize(new
        {
            timestamp = Now.AddSeconds(-90 + 10 * i), type = "event_msg",
            payload = new { type = "task_started", turn_id = id }
        }));
        var quota = JsonSerializer.Serialize(new
        {
            timestamp = Now, type = "event_msg", payload = new
            {
                type = "token_count", rate_limits = new
                {
                    limit_id = "synthetic", secondary = new
                    { used_percent = 38, window_minutes = 10080, resets_at = Now.AddSeconds(30).ToUnixTimeSeconds() }
                }
            }
        });
        Append(path, string.Join("\n", starts) + "\n" + quota + "\n" + Row("root", 10_001, Now.AddSeconds(20)));
        using var monitor = new SessionLogMonitor(files.Home, TimeZoneInfo.Utc);
        var first = await monitor.ReadSnapshotAsync(Now);
        if (first.InputTokens != 100_000 || first.ActiveTurns != 1 || first.ActiveSeconds != 80 || first.Weekly is null)
            throw new InvalidOperationException($"Unexpected initial idle sample {first.InputTokens}/{first.ActiveTurns}/{first.ActiveSeconds}.");
        long before = GC.GetTotalAllocatedBytes(precise: true);
        var idle = await monitor.ReadSnapshotAsync(Now.AddSeconds(10));
        long allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        if (idle.InputTokens != 100_000 || idle.ActiveSeconds != 90 || idle.UpdatedAt != Now.AddSeconds(10))
            throw new InvalidOperationException("Idle reading froze the clock or included a future request.");
        var due = await monitor.ReadSnapshotAsync(Now.AddSeconds(20));
        if (due.InputTokens != 100_010 || due.ActiveSeconds != 100 || due.Weekly is null)
            throw new InvalidOperationException("Future request not counted when its event time arrived.");
        var expired = await monitor.ReadSnapshotAsync(Now.AddSeconds(30));
        if (expired.Weekly is not null || expired.ActiveSeconds != 110)
            throw new InvalidOperationException("Expired weekly window remained visible.");
        var edge = Now.AddMinutes(15).AddSeconds(-80);
        if ((await monitor.ReadSnapshotAsync(edge)).ActiveTurns != 1 ||
            (await monitor.ReadSnapshotAsync(edge.AddTicks(1))).ActiveTurns != 0)
            throw new InvalidOperationException("Recent activity expiration boundary changed.");
        if ((await monitor.ReadSnapshotAsync(Now)).InputTokens != 100_000)
            throw new InvalidOperationException("Future request survived a clock rewind.");
        Append(path, Row("root", 10_002, Now));
        long beforeAppend = GC.GetTotalAllocatedBytes(precise: true);
        if ((await monitor.ReadSnapshotAsync(Now)).InputTokens != 100_010)
            throw new InvalidOperationException("Append at the same observation time was not read.");
        long appendBytes = GC.GetTotalAllocatedBytes(precise: true) - beforeAppend;
        if (allocated > 4 * 1024 * 1024)
            throw new InvalidOperationException($"An unchanged cursor reallocated {allocated} bytes for 10,000 requests.");
        if (appendBytes > 16 * 1024 * 1024)
            throw new InvalidOperationException($"An append allocated {appendBytes} bytes for 10,000 distinct requests.");
        Console.WriteLine("PASS: idle polling stays small and follows request, activity, quota and clock boundaries");
    }

    private static async Task ParallelActivityAsync()
    {
        using var files = new Fixture();
        foreach (var root in new[] { "alpha", "beta" })
        {
            var at = root == "alpha" ? Now.AddMinutes(-1) : Now;
            var path = files.Write(root, at, 1);
            Append(path, JsonSerializer.Serialize(new
            {
                timestamp = at, type = "event_msg", payload = new { type = "task_started", turn_id = "t" }
            }) + "\n");
        }
        using var monitor = new SessionLogMonitor(files.Home, TimeZoneInfo.Utc);
        foreach (var (when, active, seconds) in new[]
        {
            (Now, 2, 60), (Now.AddSeconds(13), 2, 73), (Now.AddMinutes(14), 2, 900),
            (Now.AddMinutes(14).AddSeconds(5), 1, 845), (Now.AddMinutes(15), 1, 900)
        })
        {
            var result = await monitor.ReadSnapshotAsync(when);
            if (result.ActiveTurns != active || result.ActiveSeconds != seconds || result.RequestCount != 2)
                throw new InvalidOperationException("Parallel activity must extend the time union only once per poll.");
        }
        Console.WriteLine("PASS: parallel roots share elapsed time and expire independently during idle polling");
    }

    private static async Task BacklogAsync()
    {
        using var files = new Fixture();
        var path = files.Write("large", Now, 0);
        using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write))
        {
            stream.Write("{\"type\":\"compacted\",\"payload\":{\"text\":\""u8);
            var block = new byte[1024 * 1024];
            Array.Fill(block, (byte)'x');
            for (int i = 0; i < 65; i++) stream.Write(block);
            stream.Write("\"}}\n"u8);
        }
        Append(path, Row("large", 1, Now.AddMinutes(-1)));
        using var sliced = new SessionLogMonitor(files.Home, TimeZoneInfo.Utc);
        var firstSlice = await sliced.RefreshAsync(Now);
        if (!sliced.IsLoading || !firstSlice.IsPartial || firstSlice.InputTokens is not null)
            throw new InvalidOperationException("A 64 MiB partial scan was presented as a finished snapshot.");
        using var monitor = new SessionLogMonitor(files.Home, TimeZoneInfo.Utc);
        Check(await monitor.ReadSnapshotAsync(Now), 10, 2, 7, 1);
        Append(path, Row("large", 2, Now));
        Check(await monitor.ReadSnapshotAsync(Now), 20, 4, 14, 2);
        Check(await sliced.ReadSnapshotAsync(Now), 20, 4, 14, 2);
        Console.WriteLine("PASS: snapshot completes the initial backlog and incremental appends without intermediate totals");
    }

    private static async Task TodayAsync()
    {
        using var files = new Fixture();
        var file = files.Write("one", Now.AddMinutes(-1), 25_010);
        using var monitor = new SessionLogMonitor(files.Home, TimeZoneInfo.Utc);
        Check(await ReadAsync(monitor), 250_100, 50_020, 175_070, 25_010);
        Append(file, Row("one", 25_010, Now.AddMinutes(-1)) + Row("one", 25_011, Now));
        Check(await ReadAsync(monitor), 250_110, 50_022, 175_077, 25_011);
        Console.WriteLine("PASS: a long single day includes requests before and after the former per-file boundary");
    }

    private static async Task ManyAsync()
    {
        using var files = new Fixture();
        foreach (var root in new[] { "a", "b", "c" }) files.Write(root, Now.AddHours(-1), 17_000);
        using var monitor = new SessionLogMonitor(files.Home, TimeZoneInfo.Utc);
        var result = await ReadAsync(monitor);
        Check(result, 510_000, 102_000, 357_000, 51_000);
        if (result.ChatCount != 3 || result.TurnCount != 3 || result.SourceCount != 3)
            throw new InvalidOperationException("Some high-volume sources disappeared.");
        Console.WriteLine("PASS: concurrent logs cannot consume one another's daily event budget");
    }

    private static async Task RetiredAsync(bool rollover)
    {
        using var files = new Fixture();
        var path = files.Write("root", Now.AddDays(-1), 50_002);
        using var monitor = new SessionLogMonitor(files.Home, TimeZoneInfo.Utc);
        var first = await monitor.RefreshAsync(rollover ? Now.AddDays(-1) : Now);
        if (monitor.IsLoading || (rollover ? first.InputTokens != 500_020 : first.InputTokens is not null))
            throw new InvalidOperationException("Initial high-volume history was not read.");
        // Only the last historical identity is replayed after the original
        // disappears. It must not become a new request, even without its file.
        File.Delete(path);
        var replacement = files.Write("root", Now.AddMinutes(-3), 0);
        Append(replacement, Row("root", 50_002, Now.AddMinutes(-2), 8) + Row("root", 50_003, Now.AddMinutes(-1)));
        var result = await ReadAsync(monitor);
        if (result.InputTokens != 10 || result.OutputTokens != 2 || !result.IsPartial)
            throw new InvalidOperationException($"Retired request changed today's total at rollover={rollover}, " +
                $"expected 10/2 partial, found {result.InputTokens}/{result.OutputTokens} partial={result.IsPartial}.");
        Console.WriteLine($"PASS: a revision beyond 50,000 stays on its original day after replacement (rollover={rollover})");
    }

    private static async Task RepeatedReplacementsAsync()
    {
        using var files = new Fixture();
        using var monitor = new SessionLogMonitor(files.Home, TimeZoneInfo.Utc);
        for (var generation = 0; generation < 6; generation++)
        {
            var path = files.Write($"old{generation}", Now.AddDays(-1), 10_001);
            if ((await ReadAsync(monitor)).InputTokens is not null)
                throw new InvalidOperationException("Prior-day rows leaked into today.");
            File.Delete(path);
        }
        var last = files.Write("old5", Now.AddMinutes(-2), 0);
        Append(last, Row("old5", 10_001, Now.AddMinutes(-1), 8) + Row("old5", 10_002, Now));
        var result = await ReadAsync(monitor);
        if (result.InputTokens != 10 || result.OutputTokens != 2 || !result.IsPartial)
            throw new InvalidOperationException($"Revisions after repeated rotations counted as new usage: {result.OutputTokens}.");
        Console.WriteLine("PASS: repeated rotations retain request dates after the detailed recovery budget fills");
    }

    private static void Check(DailySnapshot s, long input, long output, long cached, long reasoning)
    {
        if (s.InputTokens != input || s.OutputTokens != output || s.CachedInputTokens != cached ||
            s.ReasoningTokens != reasoning || s.IsPartial)
            throw new InvalidOperationException($"Expected {input}/{output}/{cached}/{reasoning}, found " +
                $"{s.InputTokens}/{s.OutputTokens}/{s.CachedInputTokens}/{s.ReasoningTokens}, " +
                string.Join(", ", s.Issues.Select(i => i.Code)));
    }

    private static async Task<DailySnapshot> ReadAsync(SessionLogMonitor monitor)
    {
        for (var i = 0; i < 10; i++)
        {
            var result = await monitor.RefreshAsync(Now);
            if (!monitor.IsLoading) return result;
        }
        throw new InvalidOperationException("The fixture did not drain.");
    }

    private static string Row(string thread, int id, DateTimeOffset at, int output = 2) =>
        JsonSerializer.Serialize(new
        {
            timestamp = at, type = "token_usage_record",
            payload = new
            {
                thread_id = thread, session_id = "run", turn_id = "t", root_turn_id = "t",
                response_id = id.ToString(CultureInfo.InvariantCulture),
                usage = new
                {
                    input_tokens = 10, output_tokens = output, cached_input_tokens = 7,
                    reasoning_output_tokens = 1, total_tokens = 10 + output
                }
            }
        }) + "\n";

    private static void Append(string path, string data)
    {
        File.AppendAllText(path, data);
        File.SetLastWriteTimeUtc(path, Now.UtcDateTime);
    }

    private sealed class Fixture : IDisposable
    {
        public string Home { get; } = Directory.CreateTempSubdirectory("CodexDaily-volume-").FullName;
        public string Write(string thread, DateTimeOffset at, int count)
        {
            var folder = Directory.CreateDirectory(Path.Combine(Home, "sessions", "old-date"));
            var file = Path.Combine(folder.FullName, thread + ".jsonl");
            using (var writer = new StreamWriter(file, false, new UTF8Encoding(false)))
            {
                writer.WriteLine(JsonSerializer.Serialize(new { timestamp = at, type = "session_meta", payload = new { id = thread, source = "cli" } }));
                for (int i = 1; i <= count; i++) writer.Write(Row(thread, i, at));
            }
            File.SetLastWriteTimeUtc(file, Now.UtcDateTime);
            return file;
        }
        public void Dispose() => Directory.Delete(Home, true);
    }
}
