using System.Text.Json;
using CodexUsage.Core;
using CodexUsage.Daily;

internal static class UsageAnalysisTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.FromHours(8));
    private static readonly DateOnly Day = new(2026, 12, 25);
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("local", Now.Offset, "local", "local");
    private static readonly TokenVector A = new(100, 90, 15, 4, 115), B = new(25, 10, 5, 1, 30);
    private static MetadataEvent Meta(string id, string? parent = null) =>
        new(id, Now.AddDays(-6), parent is not null, parent);
    private static UsageEvent Request(string id, string req, TokenVector amount, string turn = "t", int minute = -5) =>
        new(id, turn, "shared-root-turn", req, Now.AddMinutes(minute), 1, amount, amount, null);
    private static DailySnapshot Read(IEnumerable<StatsEvent> events, UsageLabels? labels = null) =>
        DailyAggregator.Summarize(events, Day, Zone, Now, includeHistory: true, labels: labels);
    private static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }

    internal static void Run(Action<string, Action> test)
    {
        test("Analysis splits nested agents without adding cumulative or archived copies", () =>
        {
            var first = Request("root", "r1", A);
            var child = Request("child", "r2", B);
            var leaf = Request("grand", "r3", A);
            StatsEvent[] rows = [Meta("root"), Meta("child","root"), Meta("grand","child"),
                child, first, first, child, leaf, leaf with { Legacy=true, RequestKey=null, ThreadSnapshot=A+B }];
            var raw = Read(rows.Reverse());
            var result = raw.Analysis!;
            var today = result.Days[^1];
            Check(raw.RequestCount == 1 && raw.InputTokens == 100 && raw.History!.Days[^1].CachedInputTokens == 90, "root compatibility");
            Check(today.Main.Total == 115 && today.Agents.Total == 145 && today.Combined.Total == 260
                && today.Combined.Requests == 3 && today.MatchedTurns == 3 && today.Turns == 3, "scope or reconciliation");
            var all = result.Report(Day, Day);
            Check(all.Rank(UsageDimension.Conversation).Single().Key == "root" && all.Rank(UsageDimension.Thread).Count == 3,
                "nested parent traversal or thread detail");
            Check(all.Combined.Cached == 190 && all.Combined.Uncached == 35 && all.Combined.Output == 35
                && Math.Abs(all.Combined.CacheRate!.Value - 190d / 225) < 1e-8, "weighted cache math");
            Check(result.Report(Day, Day, UsageScope.Agents).Combined.Total == 145, "scope filter");
            var shown = raw.ForDisplay();
            Check(shown.RequestCount == 3 && shown.InputTokens == 225 && shown.CachedInputTokens == 190
                && shown.History!.Days[^1].Total == 260 && shown.AverageTps is null && shown.ActiveSeconds is null,
                "presentation scope");
            Check(shown == shown.ForDisplay(), "scope applied twice");
        });
        test("Child correction, cross-midnight prefix and late parent metadata retain original dates", () =>
        {
            var before = Request("child", "r1", B, minute: -800);
            var after = Request("child", "r2", B) with { TurnSnapshot = A + B, Ordinal = 3 };
            var revised = before with { Timestamp = Now.AddMinutes(-10), Ordinal = 2, Usage = A, TurnSnapshot = A };
            var s = Read([after, before, revised, Meta("child", "root"), Meta("root")]).Analysis!;
            Check(s.Days[^2].Agents.Total == 115 && s.Days[^1].Combined.Total == 30 && s.Days[^1].MatchedTurns == 1,
                "correction reassigned or partial turn");
            Check(s.Days[^1].Main.Total == 0 && s.Days[^3].Combined.Total is null, "known zero vs no data");
            Check(s.Report(Day.AddDays(-1), Day).Combined.Total == 145 && !s.Days[^1].HasGaps, "cross day accuracy");
        });
        test("A shared response is counted once, distinct responses on the same root turn survive", () =>
        {
            var tags = new UsageLabels();
            tags.Request("one", "same", "alpha");
            tags.Request("two", "same", "alpha");
            tags.Request("three", "unique", "alpha");
            var a = Request("root", "one", A);
            var b = Request("child", "two", A);
            var c = Request("grand", "three", A);
            var data = Read([Meta("root"), Meta("child", "root"), Meta("grand", "root"), a, b, c], tags).Analysis!;
            Check(data.Days[^1].Combined.Total == 230 && data.Days[^1].Agents.Total == 115
                && data.Days[^1].Mirrors == 1, "mirrored response counted");
            var conflict = Read([Meta("root"), Meta("child", "root"), a, b with { Usage = B, TurnSnapshot = B }], tags).Analysis!;
            Check(conflict.Days[^1].HasGaps && conflict.Days[^1].Combined.Total == 115, "disputed child silently counted");
        });
        test("A reused response in another root turn does not conceal a mirrored pair", () =>
        {
            var tags = new UsageLabels();
            foreach (var id in new[] { "one", "two", "three" }) tags.Request(id, "same", "model");
            var data = Read([Meta("a"),Meta("b"),Meta("c","b"),
                Request("a","one",A,minute:-8) with { RootTurnKey="unrelated" },
                Request("b","two",B),Request("c","three",B)], tags).Analysis!;
            var row = data.Days[^1];
            Check(row.Combined.Total == 145 && row.Main.Requests == 2 && row.Agents.Total == 0
                && row.Mirrors == 1 && !row.HasGaps, "response replay in second turn double counted");
        });
        test("Unknown ancestry counts independently, conflicts and unidentifiable requests cannot inflate totals", () =>
        {
            var bad = Request("a", "broken", A);
            var data = Read([Meta("a","b"),Meta("b","a"),Meta("c","missing"),Meta("invalid","missing"),
                Request("a","q",A),Request("b","w",B),Request("c","z",B),bad,bad with {Usage=B},
                Request("invalid","unknown",A) with {RequestKey=null},Request("no-meta","skip",A)]).Analysis!;
            var report = data.Report(Day, Day);
            Check(report.Combined.Total == 175 && report.UnlinkedRequests == 3 && report.Rank(UsageDimension.Conversation).Single().Key is null
                && report.Rank(UsageDimension.Thread).Count == 3, "cycle, orphan or conflict");
            Check(data.Days[^1].HasGaps, "silent exclusion");
        });
        test("Cache unknown, zero input, overflow and missing days are distinct", () =>
        {
            var raw = Read([Meta("root"), Request("root", "q", new(20, null, 5, null, 25))]);
            var row = raw.Analysis!.Days[^1].Combined;
            Check(row.Total == 25 && row.Cached is null && row.Uncached is null && row.CacheRate is null, "unknown cache");
            var zero = Read([Meta("root"), Request("root", "r", TokenVector.Zero)]).Analysis!.Days[^1].Combined;
            Check(zero.Total == 0 && zero.Uncached == 0 && zero.CacheRate is null, "observed zero");
            var big = Read([Meta("root"),Meta("c","root"),Request("root","one",new(long.MaxValue,0,0,0,long.MaxValue)),
                Request("c","two",B)]).Analysis!.Days[^1];
            Check(big.Combined.Total is null && big.HasGaps, "overflow wrapped or silently dropped");
        });
        test("Rankings follow turn directory, direct model and context fallback and preserve every token", () =>
        {
            var tags = new UsageLabels();
            tags.Session("root", @"D:\initial");
            tags.Context("root", "t", "shared-root-turn", @"D:\Product\src", "other");
            tags.Context("root", "t2", "shared-root-turn", @"d:\PRODUCT\test", "b");
            tags.Context("root", "t3", "shared-root-turn", @"D:\Products", "a");
            tags.Request("A", "res1", "a");
            var result = Read([Meta("root"),Request("root","A",A),Request("root","B",B,"t2"),
                Request("root","C",B,"t3")], tags);
            var r = result.Analysis!.Report(Day, Day);
            var models = r.Rank(UsageDimension.Model);
            Check(models.Count == 2 && models[0].Label == "a" && models[0].Report.Combined.Total == 145
                && r.InferredModelRequests == 2 && r.UnknownModelRequests == 0, "per request model");
            var projects = r.Rank(UsageDimension.Project, rules: [new(@"D:\Product", "App")]);
            Check(projects.Count == 2 && projects[0].Label == "App" && projects[0].Report.Combined.Total == 145,
                "directory grouping escaped path boundary");
            Check(r.Rank(UsageDimension.Project).Count == 3, "directory changed within thread");
            foreach (var d in Enum.GetValues<UsageDimension>())
                Check(r.Rank(d).Sum(x => x.Report.Combined.Total) == 175, "group conservation");
            var json = JsonSerializer.Serialize(result);
            Check(!json.Contains("Product") && !json.Contains("res1") && !json.Contains("initial"), "snapshot leaked labels");
        });
    }
}
