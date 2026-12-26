using System.Text.Json;
using CodexUsage.Daily;
using CodexUsage.DailyPanel;

internal static class UsageHistoryTests
{
    internal static async Task RunAsync()
    {
        var home = Directory.CreateTempSubdirectory("daily-history-");
        var live = home.CreateSubdirectory("sessions");
        var archived = home.CreateSubdirectory("archived_sessions");
        var zone = TimeZoneInfo.CreateCustomTimeZone("TestUTC8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
        var now = new DateTimeOffset(2027, 1, 2, 8, 0, 0, TimeSpan.FromHours(8));
        string Row(string type, DateTimeOffset at, object payload) =>
            JsonSerializer.Serialize(new { timestamp = at.ToUniversalTime(), type, payload }) + "\n";
        string Meta(string key = "main", bool child = false) => Row("session_meta", now.AddDays(-9),
            new { id = key, source = child ? (object)new { subagent = new { } } : "cli" });
        string Usage(string key, DateTimeOffset at, int input, string root = "main", int missing = 0)
        {
            var usage = new { input_tokens = input, cached_input_tokens = 0, output_tokens = 1,
                reasoning_output_tokens = 0, total_tokens = input + 1 };
            return Row("token_usage_record", at, new { thread_id = root, session_id = "run", turn_id = key,
                root_turn_id = key, response_id = key, usage,
                turn_token_usage = usage with { input_tokens = input + missing, total_tokens = input + 1 + missing } });
        }
        string Write(DirectoryInfo dir, string stem, string text, DateTimeOffset modified)
        {
            var file = Path.Combine(dir.FullName, stem + ".jsonl");
            File.WriteAllText(file, text);
            File.SetLastWriteTimeUtc(file, modified.UtcDateTime);
            return file;
        }
        static void Check(bool ok, string why) { if (!ok) throw new Exception(why); }
        try
        {
            var before = now.AddHours(-8).AddTicks(-1);
            // Windows can keep yesterday's file time while a writer appends today's work.
            var staleHome = home.CreateSubdirectory("file-time");
            var staleDir = staleHome.CreateSubdirectory("sessions");
            var localMidnight = before.AddTicks(1);
            string Start(string key, DateTimeOffset at) => Row("event_msg", at, new { type = "task_started", turn_id = key });
            string End(string key, DateTimeOffset at) => Row("event_msg", at, new { type = "task_complete", turn_id = key });
            var staleFile = Write(staleDir, "stale", Meta() + Start("cross", localMidnight.AddMinutes(-10))
                + Usage("cross", localMidnight.AddMinutes(4), 20) + End("cross", localMidnight.AddMinutes(5))
                + Start("next", localMidnight.AddHours(1)) + End("next", localMidnight.AddHours(1).AddSeconds(17)), before);
            using (var stale = new SessionLogMonitor(staleHome.FullName, zone))
            {
                var first = await stale.ReadSnapshotAsync(now);
                Check(first.ActiveSeconds == 317 && first.RequestCount == 1 && first.InputTokens == 20,
                    "Yesterday's file time dropped today's crossing or completed work");
                var unchanged = await stale.ReadSnapshotAsync(now.AddSeconds(1));
                Check(unchanged.ActiveSeconds == 317 && unchanged.RequestCount == 1 && unchanged.History?.HasGaps == false,
                    "Promotion replayed a request or lost evidence");
                File.AppendAllText(staleFile, Start("later", now.AddMinutes(-35)) + Usage("later", now.AddMinutes(-5), 7));
                File.SetLastWriteTimeUtc(staleFile, before.UtcDateTime);
                var updated = await stale.ReadSnapshotAsync(now.AddSeconds(2));
                Check(updated.ActiveSeconds == 2117 && updated.RequestCount == 2 && updated.InputTokens == 27,
                    "A resumed writer with stale file time did not update long work");
            }
            Write(staleDir, "stale-abort", Meta("abort") + Start("stop", before.AddMinutes(-1))
                + Row("event_msg", localMidnight.AddMinutes(6), new { type = "turn_aborted", turn_id = "stop" }), before);
            using (var stale = new SessionLogMonitor(staleHome.FullName, zone))
            {
                var interrupted = await stale.ReadSnapshotAsync(now.AddSeconds(3));
                Check(interrupted.ActiveSeconds == 2177 && interrupted.RequestCount == 2,
                    "A midnight-spanning abort without today's usage should contribute its non-overlapping minute");
            }
            Console.WriteLine("PASS: event time recovers work from a file with stale last-write metadata");
            var yesterday = Meta() + Usage("y", before, 9);
            Write(archived, "old", yesterday, before);
            Write(archived, "mirror", yesterday, before);
            Write(live, "december", Meta() + Usage("m", now.AddDays(-6), 39), now.AddDays(-6));
            Write(live, "child", Meta("ch", true) + Usage("other", before, 500, "ch"), before);
            var path = Write(live, "current", Meta() + Usage("t", now.AddHours(-8), 19)
                + Usage("y", now.AddHours(-4), 29), now);
            using var m = new SessionLogMonitor(home.FullName, zone);
            var s = await m.ReadSnapshotAsync(now);
            Check(s.InputTokens == 19 && s.RequestCount == 1 && s.SourceCount == 1,
                "An archived original must keep today's revision on its original day.");
            var json = JsonSerializer.SerializeToElement(s);
            Check(json.TryGetProperty("History", out var h) && h.ValueKind == JsonValueKind.Object, "History absent");
            Check(h.GetProperty("MonthTotal").GetInt64() == 50 && h.GetProperty("WeekTotal").GetInt64() == 90,
                "Calendar month, rolling week, mirror, revision or child totals differ.");
            var days = h.GetProperty("Days");
            Check(days.GetArrayLength() == 7 && days[0].GetProperty("Day").GetString() == "2026-12-27"
                && days[1].GetProperty("Total").ValueKind == JsonValueKind.Null
                && days[5].GetProperty("Total").GetInt64() == 30, "Calendar gaps or yesterday misrepresented.");
            File.AppendAllText(path, Usage("new", now, 99));
            File.SetLastWriteTimeUtc(path, now.UtcDateTime);
            var again = JsonSerializer.SerializeToElement(await m.ReadSnapshotAsync(now));
            Check(again.GetProperty("History").GetProperty("MonthTotal").GetInt64() == 150, "Append not visible");
            var rollover = JsonSerializer.SerializeToElement(await m.ReadSnapshotAsync(now.AddDays(1)));
            var next = rollover.GetProperty("History");
            Check(next.GetProperty("WeekTotal").GetInt64() == 150 && next.GetProperty("Days")[6].GetProperty("Total").ValueKind == JsonValueKind.Null,
                "Rolling dates must advance and an empty day is unknown");
            Console.WriteLine("PASS: monthly and weekly usage respect midnight, mirrors, revisions, gaps, child, append and rollover");
            var priorText = Meta() + Usage("prior", now, 6);
            var prior = Write(live, "resumed", priorText, now);
            var priorDay = await m.ReadSnapshotAsync(now.AddDays(1));
            Check(priorDay.History is { HasGaps: false, MonthTotal: 157 }, "Old session not present");
            using (File.Open(prior, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var locked = await m.ReadSnapshotAsync(now.AddDays(1));
                Check(locked.History?.HasGaps == true, "Locked historical file needs an explicit warning");
            }
            Check((await m.ReadSnapshotAsync(now.AddDays(1))).History?.HasGaps == false, "History lock failed to recover");
            File.AppendAllText(prior, Usage("resumed", now.AddDays(1), 10));
            File.SetLastWriteTimeUtc(prior, now.AddDays(1).UtcDateTime);
            var resumed = await m.ReadSnapshotAsync(now.AddDays(1));
            Check(resumed.History is { MonthTotal: 168, HasGaps: false } && resumed.InputTokens == 10,
                "Resuming an old conversation must not count the prefix twice or invent a coverage gap");
            var moved = Write(archived, "moving", Meta() + Usage("moved", now, 9), now);
            Check((await m.ReadSnapshotAsync(now.AddDays(1))).History?.WeekTotal == 178, "Archive append skipped");
            var backup = File.ReadAllText(moved);
            File.Delete(moved);
            var deleted = await m.ReadSnapshotAsync(now.AddDays(1));
            Check(deleted.History is { HasGaps: true, WeekTotal: 168 } && deleted.InputTokens == 10, "Missing history not flagged");
            Write(live, "moved", backup, now);
            var restored = await m.ReadSnapshotAsync(now.AddDays(1));
            Check(restored.History is { HasGaps: false, WeekTotal: 178 }, "An identical restored archive should recover");
            Console.WriteLine("PASS: locks, resumed conversations and restored archives preserve historical coverage");
            var gap = Write(archived, "shortfall", Meta() + Usage("historygap", now, 4, missing: 12), now);
            var historical = await m.ReadSnapshotAsync(now.AddDays(1));
            Check(historical.History is { HasGaps: true, WeekTotal: 183 } && historical.InputTokens == 10
                && !historical.Issues.Any(x => x.Code == DailyIssueCodes.TurnTokenMismatch),
                "A known historical turn shortfall must warn on history only, without inventing tokens");
            File.AppendAllText(gap, Usage("historygap", now.AddMinutes(1), 16));
            File.SetLastWriteTimeUtc(gap, now.AddMinutes(1).UtcDateTime);
            var corrected = await m.ReadSnapshotAsync(now.AddDays(1));
            Check(corrected.History is { HasGaps: false, WeekTotal: 195 } && corrected.InputTokens == 10,
                "A corrected history turn should reconcile and lift the subtotal warning");
            Console.WriteLine("PASS: prior-day shortfall and corrected usage do not change today's badge");
            var damaged = Write(live, "timing", Meta("secondary") + Row("event_msg", now.AddDays(1),
                new { type = "turn_aborted", reason = "interrupted" }), now.AddDays(1));
            var abort = await m.ReadSnapshotAsync(now.AddDays(1));
            bool TimingOnly(DailyIssue issue) => issue.Parameters.TryGetValue("scope", out var scope) && scope == "abort_timing";
            Check(abort.Issues.Count(i => (i.Code is DailyIssueCodes.SourceUnreadable or DailyIssueCodes.SourcePartial)
                && TimingOnly(i)) == 2, "An unidentifiable interruption must be scoped to timing");
            File.AppendAllText(damaged, "{broken\n");
            var mixed = await m.ReadSnapshotAsync(now.AddDays(1));
            Check(mixed.Issues.Any(i => i.Code == DailyIssueCodes.SourceUnreadable)
                && !mixed.Issues.Any(TimingOnly) && mixed.History?.HasGaps == true, "Unreadable rows cannot be dismissed");
            Console.WriteLine("PASS: unidentifiable interruptions separated from unreadable rows");
            using var advancing = new SessionLogMonitor(home.FullName, zone);
            var begin = now.AddDays(2);
            var end = begin.AddSeconds(15);
            Write(live, "inflight", Meta() + Usage("arrived", begin.AddSeconds(10), 4), end);
            var sampled = await advancing.ReadSnapshotAsync(begin);
            Check(sampled.InputTokens is null && sampled.Issues.Any(x => x.Code == DailyIssueCodes.TimestampFuture),
                "A fixed historical sample cannot see new arrivals");
            int reads = 0;
            var current = await advancing.ReadLiveSnapshotAsync(clock: () => reads++ == 0 ? begin : end);
            Check(current.UpdatedAt == end && current.InputTokens == 4
                && !current.Issues.Any(x => x.Code == DailyIssueCodes.TimestampFuture)
                && current.History?.Days[^1].Total == 5, "A record written during startup is not a future event");
            reads = 0;
            DateTimeOffset WritingClock()
            {
                if (reads++ == 0) return begin;
                if (reads == 2)
                {
                    Write(live, "during-retry", Meta() + Usage("retry", end.AddMilliseconds(5), 3), end);
                    return end;
                }
                return end.AddMilliseconds(25);
            }
            var concurrent = await advancing.ReadLiveSnapshotAsync(clock: WritingClock);
            Check(concurrent.InputTokens == 7 && concurrent.History?.Days[^1].Total == 9
                && concurrent.UpdatedAt == end.AddMilliseconds(25)
                && !concurrent.Issues.Any(x => x.Code == DailyIssueCodes.TimestampFuture),
                "Concurrent writes in the catch-up read must use its final observation time");
            Write(live, "clock-skew", Meta() + Usage("later", end.AddHours(1), 49), end);
            var future = await advancing.ReadLiveSnapshotAsync(clock: () => end);
            Check(future.InputTokens == 4 && future.Issues.Any(x => x.Code == DailyIssueCodes.TimestampFuture),
                "A genuinely future timestamp must remain visible and excluded");
            var midnight = begin.Date.AddDays(1);
            var nextDay = new DateTimeOffset(midnight, begin.Offset);
            reads = 0;
            var boundary = await advancing.ReadLiveSnapshotAsync(clock: () => reads++ == 0 ? nextDay.AddSeconds(-1) : nextDay);
            Check(boundary.Day == DateOnly.FromDateTime(midnight) && boundary.InputTokens is null
                && boundary.History?.Days[^2].Total == 59, "A live scan straddling midnight must roll forward");
            Console.WriteLine("PASS: live reads catch up once after a concurrent append or midnight and preserve genuine clock warnings");
        }
        finally { home.Delete(true); }
    }
}
