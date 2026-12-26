using System;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using CodexUsage.Core;
using CodexUsage.Daily;
using CodexUsage.DailyPanel;

internal static partial class Program
{
    private static DailySnapshot AnalysisFixture()
    {
        var main = new TokenVector(1000, 750, 100, 10, 1100);
        var sub = new TokenVector(200, 150, 30, 5, 230);
        var tags = new UsageLabels();
        tags.Session("root", @"D:\private-project\src");
        tags.Session("sub", @"D:\private-project\tests");
        tags.Request("id-1", "r1", "fixture-one");
        tags.Context("sub", "t2", "t1", @"D:\private-project\tests", "fixture-two");
        StatsEvent[] data = [new MetadataEvent("root",Now.AddDays(-1),false,null),
            new MetadataEvent("sub",Now.AddDays(-1),true,"root"),
            new UsageEvent("root","t1","t1","id-1",Now.AddMinutes(-4),1,main,main,null),
            new UsageEvent("sub","t2","t1","id-2",Now.AddMinutes(-3),1,sub,sub,null),
            new UsageEvent("root","prev","prev","id-0",Now.AddDays(-1),1,sub,sub,null)];
        return DailyAggregator.Summarize(data, new DateOnly(2026, 10, 23), Zone, Now, includeHistory: true, labels: tags);
    }

    private static void TestAnalysisSummary()
    {
        Test("chat rows show the complete indexed title, including duplicates, after sorting and privacy changes", _ =>
        {
            var folder = Directory.CreateTempSubdirectory("chat-titles-");
            var panel = new AnalysisWindow(folder.FullName, new(1, ThemePreference.Dark, LanguagePreference.ZhCN), null)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000, Top = -20000, Width = 720, ShowActivated = false, ShowInTaskbar = false
            };
            try
            {
                const string title = "核对桌面应用中跨多个工作区的每日用量，保留原有名称并验证自动换行";
                string IndexRow(string key) => JsonSerializer.Serialize(new { id = key, thread_name = title, updated_at = Now }) + "\n";
                File.WriteAllText(Path.Combine(folder.FullName, "session_index.jsonl"), IndexRow("a") + IndexRow("b"));
                var rows = new[] { "a", "b", "c" }.SelectMany((key, i) =>
                {
                    var session = EventParser.Key("session", key);
                    var tokens = new TokenVector(500 - i * 100, 50, 10 + i, 1, 510 - i * 99);
                    return new StatsEvent[]
                    {
                        new MetadataEvent(session, Now.AddDays(-1), false, null),
                        new UsageEvent(session, "turn", "turn", key, Now.AddMinutes(-1), 1, tokens, tokens, null)
                    };
                });
                var source = DailyAggregator.Summarize(rows, new DateOnly(2026, 10, 23), Zone, Now, includeHistory: true);
                panel.Show();
                panel.Update(new() { Snapshot = source }, Now, Zone);
                panel.UpdateLayout();
                TextBlock Name(int i) => ById<TextBlock>(panel, "RankName" + i);
                void Click(string id)
                {
                    ById<Button>(panel, id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    panel.UpdateLayout();
                }
                PumpUntil(() => Name(0).Text.StartsWith(title, StringComparison.Ordinal), "title not loaded");
                Require(Name(0).Text == title && Name(1).Text == title, "rank suffix was appended to identical titles");
                Require(Name(0).TextWrapping == TextWrapping.Wrap && Name(0).TextTrimming == TextTrimming.None
                    && Name(0).ActualHeight > Name(0).FontSize * 2, "title clipped in the normal view");
                Require(Name(2).Text == "标题暂不可用", "missing title replaced by a synthetic chat number or identifier");
                Click("SortOutput");
                Require(Name(1).Text == title && Name(2).Text == title, "title changed with rank");
                Click("ToggleNames");
                Require(Name(0).Text == "标题已隐藏" && Name(1).Text == "标题已隐藏"
                    && !AutomationProperties.GetName(ById<Button>(panel, "Rank1")).Contains(title),
                    "private title visible or replaced by a misleading name");
                Click("ToggleNames");
                PumpUntil(() => Name(1).Text == title && Name(2).Text == title, "real names not restored");
                Click("Rank1");
                Require(ById<TextBlock>(panel, "DetailTotal").Text.Contains("411"), "same-name chats merged");
                Require(Name(0).Text == "主会话 · " + title, "missing indexed thread title");
            }
            finally { panel.Close(); folder.Delete(true); }
        });
        Test("analysis window selects scopes, dates, models, per-day cache and child drill-down", _ =>
        {
            var panel = new AnalysisWindow(null, new(1, ThemePreference.Dark, LanguagePreference.ZhCN), null);
            panel.ShowActivated = false; panel.ShowInTaskbar = false;
            panel.WindowStartupLocation = WindowStartupLocation.Manual; panel.Left = panel.Top = -20000;
            try
            {
                panel.Show();
                panel.Update(new() { Snapshot = AnalysisFixture() }, Now, Zone);
                panel.UpdateLayout();
                string Label(string id) => ById<TextBlock>(panel, id).Text;
                void Click(string id)
                {
                    ById<Button>(panel, id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    panel.UpdateLayout();
                }
                Require(Label("AnalysisCombined") == "1,560" && Label("AnalysisMain") == "1,330"
                    && Label("AnalysisAgents") == "230", "scope tiles");
                Click("RangeToday");
                Require(Label("AnalysisCombined") == "1,330" && Label("CachePercent") == "75.00%", "date or weighted cache");
                Click("ScopeAgents");
                Require(Label("AnalysisCached") == "150" && Label("AnalysisUncached") == "50", "scope amounts");
                Click("TabModel");
                Require(Label("RankName0") == "fixture-two", "model ranking");
                Click("TabProject");
                Require(Label("RankName0") == "tests", "project display");
                Click("ToggleNames");
                Require(!Descendants(panel).OfType<TextBlock>().Any(t => t.Text.Contains("tests")), "names visible after masking");
                Click("ScopeCombined");
                Click("TabConversation");
                Click("Rank0");
                Require(Label("DetailTotal").Contains("1,330") && Label("DetailAgents").Contains("230"), "child split in conversation");
                Require(Label("DetailCached").Contains("900") && Label("DetailUncached").Contains("300")
                    && Label("DetailOutput").Contains("130") && Label("DetailRate").Contains("75.00%"), "selected chat breakdown");
                Require(Label("RankName0").Contains("主会话") && Label("RankName1").Contains("子代理"), "masked roles need distinct names");
                Click("BackToRankings");
                Click("DailyCache");
                Click("Day20261022");
                Require(Label("AnalysisCombined") == "230" && Label("AnalysisCached") == "150", "daily detail navigation");
                panel.Configure(new(1, ThemePreference.Light, LanguagePreference.EnUS));
                panel.Update(new() { Snapshot = AnalysisFixture(), IsPaused = true }, Now.AddDays(1), Zone);
                panel.UpdateLayout();
                Require(Label("AnalysisStatus").Contains("2026-10-23"), "previous day relabeled as current");
            }
            finally { panel.Close(); }
        });
        Test("project dialog groups local folders, supports searching and keeps totals unchanged", _ =>
        {
            var folder = Directory.CreateTempSubdirectory("project-rules-");
            var config = new ProjectMappings(folder.FullName);
            var panel = new AnalysisWindow(null, new(1, ThemePreference.Dark, LanguagePreference.ZhCN), config)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                Width = 1024,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            try
            {
                panel.Show();
                var state = new DailyPresentationState { Snapshot = AnalysisFixture() };
                panel.Update(state, Now, Zone); panel.UpdateLayout();
                void Click(Window target, string id)
                {
                    ById<Button>(target, id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    target.UpdateLayout();
                }
                Click(panel, "TabProject");
                Require(ById<TextBlock>(panel, "RankName1").Text == "tests", "folders combined too soon");
                var filter = ById<TextBox>(panel, "FindRank");
                filter.Text = "TESTS";
                panel.UpdateLayout();
                Require(!Descendants(panel).OfType<TextBlock>().Any(t => t.Text == "src"), "filter ignored");
                filter.Text = "";
                Exception? failure = null;
                panel.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() =>
                {
                    var dialog = panel.OwnedWindows.OfType<Window>().Single();
                    try
                    {
                        ById<TextBox>(dialog, "RuleName0").Text = "Demo";
                        ById<TextBox>(dialog, "RuleName1").Text = "Demo";
                        Click(dialog, "SaveRules");
                    }
                    catch (Exception error) { failure = error; }
                    finally { if (dialog.IsVisible) dialog.Close(); }
                }));
                Click(panel, "MapProjects");
                if (failure is not null) throw failure;
                Require(config.Read()?.Count == 2 && ById<TextBlock>(panel, "RankName0").Text == "Demo"
                    && ById<TextBlock>(panel, "AnalysisCombined").Text == "1,560", "alias regrouping changed total");
                Click(panel, "Rank0"); Click(panel, "TabDirectory");
                Require(ById<TextBlock>(panel, "RankName1").Text == "tests", "cannot check contributing directories");
                Click(panel, "ToggleNames");
                Require(!Descendants(panel).OfType<TextBlock>().Any(t => t.Text.Contains("Demo") || t.Text.Contains("tests")),
                    "alias or path leaked in private detail");
                Click(panel, "BackToRankings");
                Click(panel, "TabConversation");
                Click(panel, "SortRequests");
                panel.Width = 660;
                panel.UpdateLayout();
                Require(ById<TextBlock>(panel, "RankName0").IsVisible, "narrow sort redraw");
            }
            finally { panel.Close(); folder.Delete(true); }
        });
        Test("labels use latest titles only and local project aliases round-trip separately from preferences", window =>
        {
            var folder = Directory.CreateTempSubdirectory("usage-labels-");
            try
            {
                var index = Path.Combine(folder.FullName, "session_index.jsonl");
                string Entry(string title, int offset) => JsonSerializer.Serialize(new
                {
                    id = "sample",
                    thread_name = title,
                    updated_at = Now.AddMinutes(offset)
                }) + "\n";
                File.WriteAllText(index, Entry("newest\nname", 1) + Entry("old", 0) + "{broken\n" + Entry("same", 3).TrimEnd());
                var names = ConversationIndex.ReadAsync(folder.FullName, default).GetAwaiter().GetResult();
                Require(names.Count == 1 && names[EventParser.Key("session", "sample")] == "newest name", "label lookup or unfinished line");
                var config = new ProjectMappings(folder.FullName);
                Require(config.Read() is { Count: 0 }, "new rules");
                Require(config.Save([new ProjectRule(@"d:\Alpha\core", "Sample"), new ProjectRule(@"D:\other", "Sample")])
                    && config.Read() is { Count: 2 }, "alias save");
                Require(!config.Save([new ProjectRule(@"D:\p", "one"), new ProjectRule(@"d:/p/", "two")])
                    && !config.Save([new ProjectRule("relative", "bad")]) && config.Read() is { Count: 2 },
                    "conflicting or unsafe rule overwrote prior config");
                Require(!File.Exists(Path.Combine(folder.FullName, "settings.json")), "alias edited preferences");
                var path = Path.Combine(folder.FullName, "projects.json");
                File.WriteAllText(path, "{bad");
                Require(config.Read() is null && !config.Save([]) && File.ReadAllText(path) == "{bad", "damaged rules overwritten");
            }
            finally { folder.Delete(true); }
        });
        Test("main card, history and copy share agent-inclusive values without exposing local labels", window =>
        {
            Configure(window, "Dark", "ZhCN");
            var reading = AnalysisFixture();
            window.SetState(new() { Snapshot = reading }, Now, Zone);
            window.UpdateLayout();
            Require(ById<TextBlock>(window, "TotalTokens").Text == "1,330", "Combined amount missing");
            var roles = ById<TextBlock>(window, "UsageByRole");
            Require(roles.IsVisible && roles.Text.Contains("主会话 1,100") && roles.Text.Contains("子代理 230"), "role split");
            var open = ById<Button>(window, "OpenAnalysis");
            Require(open.IsVisible && AutomationProperties.GetName(open).Contains("用量分析"), "entry missing");
            var text = window.CopyText;
            Require(text.Contains("去重合计: 1,330") && text.Contains("主会话: 1,100")
                && text.Contains("子代理: 230") && text.Contains("缓存输入: 900") && text.Contains("非缓存输入: 300")
                && text.Contains("本月累计: 1,560") && !text.Contains("子代理与云任务不计入")
                && !text.Contains("private-project") && !text.Contains("fixture-one"), "wrong or sensitive copy");
            Configure(window, "Light", "EnUS");
            Require(window.CopyText.Contains("Subagents: 230") && window.CopyText.Contains("Combined: 1,330")
                && !window.CopyText.Contains("Excludes subagents"), "language change lost scope");
            window.SetState(new() { Snapshot = Fixture() }, Now, Zone);
            Require(!roles.IsVisible && !window.CopyText.Contains("Subagents: 230"), "stale role amounts");
        });
    }
}
