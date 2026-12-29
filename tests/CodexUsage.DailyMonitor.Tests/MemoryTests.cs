using System.Text;
using System.Text.Json;
using CodexUsage.Core;
using CodexUsage.Daily;
using CodexUsage.DailyPanel;

internal static class MemoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = new(2026, 12, 12);
    private static string Row(string kind, object payload, int seconds = -10) =>
        JsonSerializer.Serialize(new { timestamp = Now.AddSeconds(seconds), type = kind, payload }) + "\n";
    private static string Header => Row("session_meta", new { id = "main" }, -60)
        + Row("event_msg", new { type = "task_started", turn_id = "turn" }, -30);
    private static string Request(int i)
    {
        object Tokens(long n) => new { input_tokens = n * 10, cached_input_tokens = n * 8, output_tokens = n * 2,
            reasoning_output_tokens = n, total_tokens = n * 12 };
        return Row("token_usage_record", new { thread_id = "main", session_id = "main", turn_id = "turn",
            root_turn_id = "turn", response_id = $"req-{i}", usage = Tokens(1), turn_token_usage = Tokens(i),
            thread_token_usage = Tokens(i) }, -20 + Math.Min(i, 15));
    }

    public static async Task RunAsync()
    {
        EvidenceRoundTrip();
        PackedCounters();
        TimingIdentity();
        InvalidFieldNames();
        await LargeMessages();
        await OtherBodies();
        await NestedBodies();
        await QuotaBurst();
        await RetainedEvidence();
    }

    private static void PackedCounters()
    {
        const int count = 2048;
        var buffer = new DailyEvidenceBuffer();
        static TokenVector Values(int n) => new(2048L * n, 1024L * n, 64L * n, 16L * n, 2112L * n);
        for (int i = 1; i <= count; i++)
        {
            var snapshot = Values(i);
            buffer.Add(new(new UsageEvent("session", "turn", "turn", EventParser.Key("request", i.ToString()),
                Now.AddMilliseconds(i), i, Values(1), snapshot, snapshot), Hint: new(EventParser.Key("response", i.ToString()), "model")));
        }
        buffer.ReleaseRows();
        long bytes = buffer.PackedPayloadBytes;
        // Keep both 32-byte identities. Budget at most 24 more bytes per
        // request on average for the repeated counters and scope fields.
        if (bytes < count * 64 || bytes > count * 88)
            throw new InvalidOperationException($"Repeated counters and their identities took {bytes} bytes.");
        for (int i = 1; i <= count; i++)
        {
            var fact = buffer.Rows[i - 1];
            if (fact.Event is not UsageEvent u || u.ThreadSnapshot != Values(i) || u.TurnSnapshot != Values(i)
                || u.Usage != Values(1) || u.RequestKey != EventParser.Key("request", i.ToString())
                || fact.Hint.Response != EventParser.Key("response", i.ToString()) || u.Timestamp != Now.AddMilliseconds(i))
                throw new InvalidOperationException($"Packed request {i} changed.");
        }
        Console.WriteLine($"PASS: {count} repeated counter rows and two full identities each use {bytes} packed bytes");
    }

    private static void InvalidFieldNames()
    {
        foreach (int length in new[] { 800, 12_000 })
        {
            // A mismatching prefix can make NameEquals return before the
            // escaped, unpaired surrogate. The original parser decodes each key.
            string line = "{\"type\":\"event_msg\",\"payload\":{\"type\":\"agent_message\",\"bad\\ud800\":0,\"text\":\""
                + new string('x', length) + "\"}}";
            if (!new EventParser().Parse(line, new SourceContext("s")).Malformed
                || DailyToolTimingParser.TryProjectBody(Encoding.UTF8.GetBytes(line), new(), new("s"), out _))
                throw new InvalidOperationException("The envelope path missed a malformed payload field name.");
        }
        Console.WriteLine("PASS: invalid Unicode in non-statistical field names reaches the original parser");
    }

    private static void TimingIdentity()
    {
        var session = EventParser.Key("session", "多字节");
        var context = new SourceContext(session);
        var parser = new DailyToolTimingParser(session);
        var projected = new DailyToolTimingParser(session);
        var start = Row("event_msg", new { type = "task_started", turn_id = "t" }, -40);
        var events = new EventParser().Parse(start, context).Events;
        parser.Parse(start, events, session, out _);
        projected.Parse(start, events, session, out _);
        var body = string.Concat(Enumerable.Repeat("测试🌿", 5000));
        foreach (string type in new[] { "function_call", "function_call_output" })
        {
            string line = "{\"timestamp\":\"2026-12-12T12:00:00Z\",\"type\":\"response_item\",\"payload\":{" +
                "\"type\":\"" + type + "\",\"text\":\"" + body + "\",\"call_id\":\"甲🌻\",\"turn_id\":\"t\"}}";
            byte[] bytes = Encoding.UTF8.GetBytes(line);
            var expected = parser.Parse(line, [], session, out _);
            if (DailyToolTimingParser.TimingDigest(session, bytes, line.Length) != EventParser.Key("daily-raw-timing", session, line)
                || !DailyToolTimingParser.TryProjectBody(bytes, new(), projected, out var actual)
                || expected.Count != 1 || !actual.SequenceEqual(expected))
                throw new InvalidOperationException("The projected UTF-8 timing identity or tool event changed.");
        }
        Console.WriteLine("PASS: multibyte tool timings and raw coverage digests agree with the original parser");
    }

    private static void EvidenceRoundTrip()
    {
        var buffer = new DailyEvidenceBuffer();
        var all = new List<DailySourceEvidence>();
        void Add(DailySourceEvidence row) { all.Add(row); buffer.Add(row); }
        void Check()
        {
            if (!buffer.ReleaseRows() || buffer.Count != all.Count || buffer.HintCount != all.Count(x => x.Hint != default))
                throw new InvalidOperationException("Evidence page count changed.");
            for (int i = 0; i < all.Count; i++)
            {
                var row = buffer.Rows[i];
                if (row != all[i] || row.GetHashCode() != all[i].GetHashCode()
                    || row.Event != all[i].Event || row.Hint != all[i].Hint || row.RawTimingDigest != all[i].RawTimingDigest
                    || !row.Event.Timestamp.EqualsExact(all[i].Event.Timestamp)
                    || row.Event is DailyToolTimingParser.InferredTool tool &&
                        !tool.Start.EqualsExact(((DailyToolTimingParser.InferredTool)all[i].Event).Start))
                    throw new InvalidOperationException($"Round-trip mismatch at row {i}.");
            }
        }
        var abnormal = new TokenVector(long.MaxValue, null, long.MinValue, -10, 0);
        var quota = new QuotaEvent("s", Now, "a", new QuotaWindow(32, 60, Now), null);
        Add(new(quota));
        for (int i = 1; i <= 401; i++)
        {
            var at = i switch
            {
                1 => DateTimeOffset.MinValue, 2 => DateTimeOffset.MaxValue,
                _ => Now.AddTicks(-i * 10001).ToOffset(TimeSpan.FromMinutes(i % 10 == 1 ? -210 : 345))
            };
            var key = EventParser.Key("call", i.ToString());
            var request = new UsageEvent("s", "t", "根", i % 6 == 0 ? null : key, at, i % 2 == 0 ? null : long.MinValue,
                abnormal, i % 5 == 0 ? null : TokenVector.Unknown, TokenVector.Zero, i % 6 == 0);
            Add(new(request, Hint: new(i % 6 == 0 ? null : key, "模型🧵")));
            Add(new(new DailyToolTimingParser.InferredTool("s", null, key, DailyToolPhase.Call, at, Now, i % 2 == 0, "t"),
                EventParser.Key("raw-a", key)));
            Add(new(new DailyToolEvent("s", "t", key, DailyToolPhase.Result, at), EventParser.Key("raw-b", key)));
            if (i == 170) { Add(new(quota)); Check(); } // End exactly on a page boundary.
            if (i == 220) Check();
        }
        Check();
        buffer.Replace(0, all[0] = new(quota with { Timestamp = Now.AddMinutes(1) }));
        Add(new(new DailyToolEvent("s", null, null, DailyToolPhase.Result, Now)));
        Check();
        buffer.Clear();
        if (buffer.Count != 0 || buffer.HintCount != 0 || buffer.Rows.Count != 0)
            throw new InvalidOperationException("Retired evidence survived a file reset.");
        Console.WriteLine("PASS: compact pages preserve keys, signed and missing values, offsets, old quota updates and tails");
    }

    private static async Task QuotaBurst()
    {
        var home = Directory.CreateTempSubdirectory("daily-quota-");
        try
        {
            var path = Path.Combine(home.CreateSubdirectory("sessions").FullName, "bucket.jsonl");
            static string Quota(int used, int seconds) => Row("event_msg", new { type = "token_count",
                rate_limits = new { limit_id = "account", secondary = new { used_percent = used, window_minutes = 10080 } }
            }, seconds);
            File.WriteAllText(path, Header + Quota(3, -500) + string.Concat(Enumerable.Range(1, 600).Select(Request)));
            File.SetLastWriteTimeUtc(path, Now.UtcDateTime);
            using var monitor = new SessionLogMonitor(home.FullName, TimeZoneInfo.Utc);
            var first = await monitor.ReadSnapshotAsync(Now);
            if (first.Weekly?.UsedPercent != 3) throw new InvalidOperationException("Missing initial quota.");
            File.AppendAllText(path, string.Concat(Enumerable.Range(1, 240).Select(i => Quota(i % 100, i - 241)))
                + Quota(12, -100) + Quota(40, -1));
            long before = GC.GetTotalAllocatedBytes(true);
            var next = await monitor.ReadSnapshotAsync(Now.AddSeconds(1));
            long bytes = GC.GetTotalAllocatedBytes(true) - before;
            if (next.Weekly?.UsedPercent != 40 || next.RequestCount != 600 || bytes > 6 * 1024 * 1024)
                throw new InvalidOperationException($"Quota burst used {bytes} bytes, last {next.Weekly?.UsedPercent}.");
            File.AppendAllText(path, Quota(99, -1));
            if ((await monitor.ReadSnapshotAsync(Now.AddSeconds(2))).Weekly != null)
                throw new InvalidOperationException("A conflicting quota lost its ambiguity.");
            File.AppendAllText(path, Quota(42, 0));
            if ((await monitor.ReadSnapshotAsync(Now.AddSeconds(3))).Weekly?.UsedPercent != 42)
                throw new InvalidOperationException("A new quota did not supersede a conflict.");
            Console.WriteLine($"PASS: quota burst keeps the latest sample with {bytes} allocated bytes");
        }
        finally { home.Delete(true); }
    }

    // A long-lived rollout must not pin one object graph per request/tool and an
    // ownership dictionary for every historical endpoint after each projection.
    private static async Task RetainedEvidence()
    {
        var home = Directory.CreateTempSubdirectory("daily-evidence-");
        try
        {
            var file = Path.Combine(home.CreateSubdirectory("sessions").FullName, "live.jsonl");
            const int count = 12_000;
            using (var writer = new StreamWriter(file, false, new UTF8Encoding(false)))
            {
                writer.Write(Header);
                for (int i = 1; i <= count; i++)
                {
                    writer.Write(Request(i));
                    writer.Write(Row("response_item", new { type = "function_call", call_id = i.ToString() }, -12));
                    writer.Write(Row("response_item", new { type = "function_call_output", call_id = i.ToString() }, -11));
                }
            }
            File.SetLastWriteTimeUtc(file, Now.UtcDateTime);
            long before = GC.GetTotalMemory(true);
            using var monitor = new SessionLogMonitor(home.FullName, TimeZoneInfo.Utc);
            var first = await monitor.ReadSnapshotAsync(Now);
            if (first.Analysis!.Days[^1].Combined.Total != 144_000) throw new InvalidOperationException("Missing retained requests.");
            // Leave the inline I/O completion stack before measuring standby.
            await Task.Yield();
            var retained = GC.GetTotalMemory(true) - before;
            // Conversation text alone cannot require a full month of evidence.
            File.AppendAllText(file, Row("response_item", new { type = "message", content = new string('a', 64_000) })
                + Row("event_msg", new { type = "agent_message", message = "text" }));
            long bodyStart = GC.GetTotalAllocatedBytes(true);
            var idle = await monitor.ReadSnapshotAsync(Now.AddMilliseconds(100));
            long bodyBytes = GC.GetTotalAllocatedBytes(true) - bodyStart;
            if (idle.RequestCount != count || bodyBytes > 2 * 1024 * 1024)
                throw new InvalidOperationException($"A text-only append allocated {bodyBytes} bytes.");
            File.AppendAllText(file, Row("turn_context", new { turn_id = "turn", root_turn_id = "turn",
                cwd = @"C:\work", model = "late-model", detail = new string('b', 12_000) }));
            var context = await monitor.ReadSnapshotAsync(Now.AddMilliseconds(200));
            if (context.Analysis!.Report(Day, Day).Rank(UsageDimension.Model).Single().Label != "late-model")
                throw new InvalidOperationException("A context-only change failed to refresh existing labels.");
            File.AppendAllText(file, Request(count + 1) + Request(5));
            long allocated = GC.GetTotalAllocatedBytes(true);
            var next = await monitor.ReadSnapshotAsync(Now.AddSeconds(1));
            long delta = GC.GetTotalAllocatedBytes(true) - allocated;
            if (next.Analysis!.Days[^1].Combined.Total != 144_012 || next.RequestCount != 12_001)
                throw new InvalidOperationException("History was evicted or an old request was counted again.");
            GC.KeepAlive(first);
            GC.KeepAlive(monitor);
            if (retained > 8 * 1024 * 1024)
                throw new InvalidOperationException($"36,000 request/tool entries retained {retained} bytes.");
            if (delta > 30 * 1024 * 1024)
                throw new InvalidOperationException($"Appending to a busy rollout allocated {delta} bytes.");
            Console.WriteLine($"PASS: compact evidence retains corrections and replays with {retained} live, {bodyBytes} text and {delta} append bytes");
        }
        finally { home.Delete(true); }
    }

    private static async Task NestedBodies()
    {
        var home = Directory.CreateTempSubdirectory("daily-nested-");
        try
        {
            var file = Path.Combine(home.CreateSubdirectory("sessions").FullName, "nested.jsonl");
            // The number of elements inside an irrelevant payload must not
            // determine the size of the parser's retained JSON index.
            var array = "[" + string.Concat(Enumerable.Repeat("0,", 300_000)) + "1]";
            var body = "{\"type\":\"response_item\",\"payload\":{\"content\":" + array + ",\"type\":\"message\"}}\n";
            File.WriteAllText(file, Header + body + Request(1));
            File.SetLastWriteTimeUtc(file, Now.UtcDateTime);
            using var monitor = new SessionLogMonitor(home.FullName, TimeZoneInfo.Utc);
            long before = GC.GetTotalAllocatedBytes(true);
            var s = await monitor.ReadSnapshotAsync(Now);
            long bytes = GC.GetTotalAllocatedBytes(true) - before;
            if (s.InputTokens != 10 || s.IsPartial || bytes > 4 * 1024 * 1024)
                throw new InvalidOperationException($"Nested non-statistics allocated {bytes} bytes.");
            File.AppendAllText(file, body.Replace(",1]", ",]") + Request(2));
            var bad = await monitor.ReadSnapshotAsync(Now);
            if (!bad.IsPartial || bad.InputTokens != 20) throw new InvalidOperationException("Invalid nested JSON went unnoticed.");
            Console.WriteLine($"PASS: nested content is validated without an index of its elements ({bytes} bytes)");
        }
        finally { home.Delete(true); }
    }

    private static async Task OtherBodies()
    {
        var home = Directory.CreateTempSubdirectory("daily-other-");
        try
        {
            var file = Path.Combine(home.CreateSubdirectory("sessions").FullName, "other.jsonl");
            var body = new string('z', 1_500_000);
            using (var writer = new StreamWriter(file, false, new UTF8Encoding(false)))
            {
                writer.Write(Header + Request(1));
                for (int i = 0; i < 4; i++)
                {
                    writer.Write(Row("compacted", new { message = body, data = new[] { "token_usage_record" } }));
                    writer.Write(Row("event_msg", new { type = "other_log_notice", body }));
                }
            }
            File.SetLastWriteTimeUtc(file, Now.UtcDateTime);
            using var monitor = new SessionLogMonitor(home.FullName, TimeZoneInfo.Utc);
            long before = GC.GetTotalAllocatedBytes(true);
            var s = await monitor.ReadSnapshotAsync(Now);
            var bytes = GC.GetTotalAllocatedBytes(true) - before;
            if (s.InputTokens != 10 || s.IsPartial || bytes > 9 * 1024 * 1024)
                throw new InvalidOperationException($"Compaction/non-counter rows: {s.InputTokens} tokens, partial {s.IsPartial}, {bytes} bytes.");
            // Duplicate keys (including escaped ones) and corrupt JSON still matter.
            File.AppendAllText(file, "{\"type\":\"event_msg\",\"payload\":{\"type\":\"token_usage_record\",\"t\\u0079pe\":\"agent_message\",\"text\":\""
                + body + "\"}}\n" + Request(2));
            var invalid = await monitor.ReadSnapshotAsync(Now);
            if (!invalid.IsPartial || invalid.InputTokens != 20)
                throw new InvalidOperationException("A duplicate type was hidden or a later valid request was lost.");
            Console.WriteLine($"PASS: compacted rows and duplicate keys with {bytes} allocated bytes");
        }
        finally { home.Delete(true); }
    }

    // Multi-megabyte bodies must not become ordinary managed strings (or copies in the timing hash).
    private static async Task LargeMessages()
    {
        var home = Directory.CreateTempSubdirectory("daily-memory-");
        try
        {
            var body = new string('z', 380_000);
            var file = Path.Combine(home.CreateSubdirectory("sessions").FullName, "large.jsonl");
            using (var writer = new StreamWriter(file, false, new UTF8Encoding(false)))
            {
                writer.Write(Header + Request(1));
                writer.Write(Row("turn_context", new { turn_id = "turn", root_turn_id = "turn",
                    model = "from-context", cwd = @"C:\work", metadata = new { data = body } }));
                writer.Write(Row("response_item", new { type = "function_call", call_id = "a", arguments = body }, -17));
                writer.Write(Row("response_item", new { type = "function_call_output", call_id = "a", output = body }, -14));
                for (int i = 0; i < 16; i++)
                {
                    writer.Write(Row("response_item", new { type = "message", content = new[] { new { text = body } } }));
                    writer.Write(Row("event_msg", new { type = "agent_message", message = body }));
                }
                writer.Write(Row("event_msg", new { type = "task_complete", turn_id = "turn",
                    duration_ms = 29_000, time_to_first_token_ms = 1000 }, -1));
            }
            File.SetLastWriteTimeUtc(file, Now.UtcDateTime);
            using var monitor = new SessionLogMonitor(home.FullName, TimeZoneInfo.Utc);
            long before = GC.GetTotalAllocatedBytes(true);
            var s = await monitor.ReadSnapshotAsync(Now);
            long bytes = GC.GetTotalAllocatedBytes(true) - before;
            if (s.InputTokens != 10 || s.ProcessingSeconds != 25 || s.ExcludedWaitSeconds != 4 ||
                s.Analysis!.Report(Day, Day).Rank(UsageDimension.Model).Single().Label != "from-context")
                throw new InvalidOperationException($"Usage or timing changed: {s.InputTokens}, {s.ProcessingSeconds}, {s.ExcludedWaitSeconds}");
            if (bytes > 9 * 1024 * 1024)
                throw new InvalidOperationException($"Large non-statistical bodies allocated {bytes} bytes.");
            Console.WriteLine($"PASS: large envelopes keep timing and context with {bytes} allocated bytes");
        }
        finally { home.Delete(true); }
    }
}
