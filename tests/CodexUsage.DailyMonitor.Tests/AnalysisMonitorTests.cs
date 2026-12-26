using System.Text.Json;
using CodexUsage.Daily;
using CodexUsage.DailyPanel;

internal static class AnalysisMonitorTests
{
    internal static async Task RunAsync()
    {
        var home = Directory.CreateTempSubdirectory("analysis-read-");
        try
        {
            var sessions = home.CreateSubdirectory("sessions");
            var archive = home.CreateSubdirectory("archived_sessions");
            var now = new DateTimeOffset(2026, 12, 25, 16, 0, 0, TimeSpan.Zero);
            var day = DateOnly.FromDateTime(now.Date);
            string Row(string type, object payload, int minutes = -10) =>
                JsonSerializer.Serialize(new { timestamp = now.AddMinutes(minutes), type, payload }) + "\n";
            string Meta(string id, bool child = false) => Row("session_meta", new
            {
                id,
                cwd = @"C:\private\initial",
                forked_from_id = "another",
                source = child ? (object)new { subagent = new { thread_spawn = new { parent_thread_id = "main" } } } : "desktop"
            }, -1800);
            string Usage(string thread, string id, string? model, int minutes = -5)
            {
                var u = new { input_tokens = 100, cached_input_tokens = 75, output_tokens = 7, reasoning_output_tokens = 4, total_tokens = 107 };
                return Row("token_usage_record", new
                {
                    thread_id = thread,
                    session_id = thread,
                    turn_id = id,
                    root_turn_id = "shared",
                    response_id = "private-response-" + id,
                    model,
                    usage = u,
                    turn_token_usage = u
                }, minutes);
            }
            string Turn(string turn, string model, string cwd, int minutes = -2) => Row("turn_context", new
            {
                turn_id = turn,
                root_turn_id = "shared",
                model,
                cwd,
                metadata = new { input = "dialogue must stay private" }
            }, minutes);
            string Write(DirectoryInfo directory, string file, string lines, int minutes = -1)
            {
                var path = Path.Combine(directory.FullName, file + ".jsonl");
                File.WriteAllText(path, lines);
                File.SetLastWriteTimeUtc(path, now.AddMinutes(minutes).UtcDateTime);
                return path;
            }
            void Check(bool pass, string name) { if (!pass) throw new Exception(name); }
            var main = Meta("main") + Usage("main", "t1", "direct") + Turn("t1", "wrong", @"D:\secret\first");
            Write(sessions, "root", main);
            Write(archive, "mirror", main);
            var child = Write(sessions, "sub", Meta("agent", true) + Usage("agent", "t2", null));
            Write(archive, "old", Meta("agent", true) + Turn("old", "ancestor", @"D:\secret\past", -1450)
                + Usage("agent", "old", null, -1440), -1400);
            using var reader = new SessionLogMonitor(home.FullName, TimeZoneInfo.Utc);
            var original = await reader.ReadSnapshotAsync(now);
            var today = original.Analysis!.Report(day, day);
            Check(today.Main.Total == 107 && today.Agents.Total == 107 && today.Combined.Total == 214, "mirrors and agents");
            Check(today.UnknownModelRequests == 1 && today.FallbackDirectoryRequests == 1 && today.UnlinkedRequests == 0,
                "missing context is not a fabricated model");
            Check(original.Analysis.Report(day.AddDays(-1), day.AddDays(-1)).Rank(UsageDimension.Model).Single().Label == "ancestor",
                "older archive lost model");
            File.AppendAllText(child, Turn("t2", "delayed", @"d:\SECRET\first"));
            var later = await reader.ReadSnapshotAsync(now.AddSeconds(1));
            var labeled = later.Analysis!.Report(day, day);
            Check(labeled.Rank(UsageDimension.Project).Count == 1 && labeled.UnknownModelRequests == 0
                && labeled.InferredModelRequests == 1 && labeled.Rank(UsageDimension.Model).Select(x => x.Label)
                    .ToHashSet().SetEquals(["delayed", "direct"]), "late model, directory or direct precedence");
            Check(labeled.Rank(UsageDimension.Conversation).Single().Report.Agents.Requests == 1,
                "agent was not folded into its parent");
            var json = JsonSerializer.Serialize(later);
            Check(!json.Contains("secret") && !json.Contains("private") && !json.Contains("dialogue")
                && !json.Contains("delayed"), "snapshot leaked labels or log identifiers");
            File.WriteAllText(child, Meta("agent", true) + Usage("agent", "t2", "replacement"));
            var reread = await reader.ReadSnapshotAsync(now.AddSeconds(2));
            Check(reread.Analysis!.Report(day, day, UsageScope.Agents).Rank(UsageDimension.Model).Single().Label == "replacement",
                "source replacement retained an obsolete label");
            // Forked agents can carry the parent's envelope after their own file header.
            Write(sessions, "fork", Meta("fork", true) + Meta("main") + Usage("fork", "t3", null)
                + Turn("t3", "agent-context", @"E:\other"));
            var forked = (await reader.ReadSnapshotAsync(now.AddSeconds(3))).Analysis!.Report(day, day, UsageScope.Agents);
            Check(forked.Combined.Requests == 2 && forked.InferredModelRequests == 1 && forked.UnknownModelRequests == 0
                && forked.Rank(UsageDimension.Model).Any(x => x.Label == "agent-context")
                && forked.Rank(UsageDimension.Project).Any(x => x.Label == @"E:\other"),
                "a copied parent header stole the child context");
            File.Delete(child);
            var missing = await reader.ReadSnapshotAsync(now.AddSeconds(4));
            Check(missing.Analysis!.Days[^1].Agents.Total == 107 && missing.Analysis.HasGaps,
                "deleted agent silently shrank an otherwise complete day");
            Write(archive, "moved", Meta("agent", true) + Usage("agent", "t2", "replacement"));
            var restored = await reader.ReadSnapshotAsync(now.AddSeconds(5));
            Check(restored.Analysis!.Days[^1].Agents.Total == 214 && !restored.Analysis.HasGaps,
                "agent recovery from archive failed");
            Console.WriteLine("PASS: live and archived agent requests, late hints, replacement and privacy");
        }
        finally { home.Delete(true); }
    }
}
