using System.Text.Json;
using CodexUsage.Daily;
using CodexUsage.DailyPanel;

internal static class SourceLimitTests
{
    public static async Task RunAsync()
    {
        const int initial = 32;
        var home = Path.Combine(Path.GetTempPath(), "CodexDaily-source-limit-" + Guid.NewGuid().ToString("N"));
        var sessions = Path.Combine(home, "sessions");
        var archive = Path.Combine(home, "archived_sessions");
        var now = new DateTimeOffset(2026, 10, 23, 12, 0, 0, TimeSpan.Zero);
        Directory.CreateDirectory(sessions);
        Directory.CreateDirectory(archive);
        try
        {
            var paths = Enumerable.Range(1, initial).Select(id => Write(sessions, id, now)).ToArray();
            using var monitor = new SessionLogMonitor(home, TimeZoneInfo.Utc);

            Check(await monitor.RefreshAsync(now), 32, 32);
            var extra = Write(archive, initial + 1, now.AddDays(-1));
            Check(await monitor.RefreshAsync(now), 32, 32);
            Console.WriteLine("PASS: old archive stays out of the current source set");

            File.SetLastWriteTimeUtc(extra, now.UtcDateTime);
            Check(await monitor.RefreshAsync(now), 33, 33);
            Console.WriteLine("PASS: the 33rd file contributes its newly active archived request");

            for (int id = 34; id <= 49; id++) Write(sessions, id, now);
            File.Copy(paths[1], Path.Combine(archive, "mirror.jsonl"));
            Check(await monitor.RefreshAsync(now), 50, 49);
            Console.WriteLine("PASS: 49 sessions and an archive mirror count each root request once");

            using (new FileStream(paths[0], FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Check(await monitor.RefreshAsync(now), 50, 48, unreadable: true);
            }
            Console.WriteLine("PASS: one locked file does not hide later readable sources");

            Check(await monitor.RefreshAsync(now), 50, 49);
            using var fresh = new SessionLogMonitor(home, TimeZoneInfo.Utc);
            Check(await fresh.RefreshAsync(now), 50, 49);
            Console.WriteLine("PASS: unlock and fresh start agree across both directories");

            // Every eligible file has a cursor, but a completed row must not
            // pin one peak-sized text buffer per idle file until midnight.
            var bufferPath = Path.Combine(home, "buffer.jsonl");
            File.WriteAllText(bufferPath, new string('a', 1_000_000) + "\n");
            using var reader = new DailyLogReader(bufferPath);
            int delivered = 0;
            await reader.ReadAvailableAsync(_ => delivered++);
            Need(delivered == 1 && reader.RetainedLineBytes == 0, "Idle source still holds the completed line buffer");
            File.AppendAllText(bufferPath, "part");
            var half = await reader.ReadAvailableAsync(_ => delivered++);
            Need(half.WaitingForCompleteLine && delivered == 1, "Unfinished row delivered or discarded");
            File.AppendAllText(bufferPath, "ial\n");
            string? resumed = null;
            await reader.ReadAvailableAsync(s => resumed = s);
            Need(resumed == "partial" && reader.RetainedLineBytes == 0, "Incomplete row was not preserved through EOF");
            Console.WriteLine("PASS: idle cursors release large line storage and preserve unfinished input");

            string Write(string directory, int id, DateTimeOffset modifiedAt)
            {
                var thread = "synthetic-root-" + id;
                var path = Path.Combine(directory, thread + ".jsonl");
                var totals = new { input_tokens = 100, cached_input_tokens = 60, output_tokens = 25, reasoning_output_tokens = 10, total_tokens = 125 };
                var metadata = JsonSerializer.Serialize(new
                {
                    type = "session_meta", timestamp = now.AddMinutes(-1), payload = new { id = thread, source = "cli" }
                });
                var usage = JsonSerializer.Serialize(new
                {
                    type = "token_usage_record", timestamp = now.AddMinutes(-1),
                    payload = new
                    {
                        thread_id = thread, session_id = "run", turn_id = "turn", root_turn_id = "turn", response_id = "request-" + id,
                        usage = totals, turn_token_usage = totals, thread_token_usage = totals
                    }
                });
                File.WriteAllText(path, metadata + "\n" + usage + "\n");
                File.SetLastWriteTimeUtc(path, modifiedAt.UtcDateTime);
                return path;
            }
        }
        finally { Directory.Delete(home, recursive: true); }
    }

    private static void Check(DailySnapshot snapshot, int files, int readableSources, bool unreadable = false)
    {
        bool Has(string code) => snapshot.Issues.Any(issue => issue.Code == code);
        var label = $"files={snapshot.SourceCount}/{files}, input={snapshot.InputTokens}/{100 * readableSources}, unreadable={unreadable}";
        Need(snapshot.SourceCount == files && snapshot.InputTokens == 100 * readableSources
            && snapshot.OutputTokens == 25 * readableSources && snapshot.CachedInputTokens == 60 * readableSources
            && snapshot.ReasoningTokens == 10 * readableSources, "Incorrect source count or verifiable subtotal: " + label);
        Need(snapshot.IsPartial == unreadable, "Incorrect Partial state: " + label);
        Need(!Has(DailyIssueCodes.SourceLimitReached), "Spurious source-limit reason: " + label);
        Need(Has(DailyIssueCodes.SourceUnreadable) == unreadable, "Incorrect unreadable classification: " + label);
        Need(Has(DailyIssueCodes.SourcePartial) == unreadable, "Incorrect loading/read failure: " + label);
        Need(!Has(DailyIssueCodes.CoverageLost), "A lock must not introduce history loss: " + label);
    }

    private static void Need(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
