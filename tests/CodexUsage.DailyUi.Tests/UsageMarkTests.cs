using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using CodexUsage.Daily;
using CodexUsage.DailyPanel;

internal static partial class Program
{
    private static void TestUsageMarks()
    {
        var first = Fixture() with { InputTokens = 300, OutputTokens = 120 };
        var second = first with { UpdatedAt = Now.AddMinutes(1), InputTokens = 400, OutputTokens = 160 };
        foreach (var language in new[] { LanguagePreference.EnUS, LanguagePreference.ZhCN })
        {
            var zh = language == LanguagePreference.ZhCN;
            var title = zh ? "自标记以来的变化" : "Change since mark";
            var partial = zh ? "仅显示可核验小计的变化" : "Change in verifiable subtotals only";
            var scope = zh ? "所选日志目录中符合条件的根会话" : "eligible root sessions in the selected log folder";
            var clock = Now;
            var copies = new List<string>();
            DailyWindow NewWindow()
            {
                clock = Now.AddMinutes(2);
                copies.Clear();
                return new(() => clock, copies.Add);
            }
            void Show(DailyWindow window, DailySnapshot? snapshot, bool failed = false)
            {
                window.SetState(new() { Snapshot = snapshot, RefreshFailed = failed }, clock, Zone);
                window.UpdateLayout();
            }
            void AssertUnavailable(DailyWindow window)
            {
                Require(ChangeText(window, "Total") == (zh ? "不可用" : "Unavailable"), "Invented a change");
                Require(!ById<Button>(window, "ResetUsageMark").IsEnabled, "Invalid endpoint can replace the mark");
                ClickUsage(window, "CopyStats");
                Require(copies.Last().Contains(title) && !copies.Last().Contains("+140"), "Copied a stale change");
            }

            Test($"mark, signed change, re-mark and clear ({language})", window =>
            {
                clock = Now.AddSeconds(25);
                window.Configure(new(1, ThemePreference.Light, language));
                Show(window, first);
                var mark = ById<Button>(window, "MarkUsage");
                Require(mark.IsVisible && mark.IsEnabled && AutomationProperties.GetName(mark) ==
                    (zh ? "记下当前值" : "Mark usage"), "Missing localized mark action");
                Require(!window.CopyText.Contains(title), "Ordinary copy contains a comparison");
                Require(window.CopyText.Contains(zh ? "所选日志目录" : "selected log folder"),
                    "Ordinary copy needs the selected log scope without an absolute path");
                ClickUsage(window, "MarkUsage");
                var visibleScope = ById<TextBlock>(window, "UsageScope");
                Require(visibleScope.IsVisible && visibleScope.Text.Contains(scope) &&
                    visibleScope.Text.Contains(zh ? "其他窗口" : "Other windows") &&
                    visibleScope.Text.Contains(zh ? "延迟" : "late"),
                    "The delta must explain source eligibility and cross-window effects");
                Require(ChangeText(window, "Total") == "0", "An unchanged reading must show zero");
                clock = Now.AddMinutes(2);
                Show(window, second);
                Require(ChangeText(window, "Total") == "+140" && ChangeText(window, "Input") ==
                    (zh ? "输入 +100" : "Input +100") && ChangeText(window, "Output") ==
                    (zh ? "输出 +40" : "Output +40"), "Token changes differ from the two readings");
                var range = ChangeText(window, "Range");
                Require(range.Contains("12:00:00") && range.Contains("12:01:00") && !range.Contains("12:00:25"),
                    "The range should use reading times");
                ClickUsage(window, "CopyStats");
                var copy = copies.Single();
                Require(copy == window.CopyText && copy.Contains(title + ": +140") && copy.Contains(visibleScope.Text),
                    "Copied comparison, scope or total missing");
                foreach (var id in new[] { "Range", "Input", "Output" })
                    Require(copy.Contains(ChangeText(window, id)), "Copy disagrees on " + id);
                RequireCopyLine(copy, zh ? "总 token: 560" : "Total tokens: 560");
                window.Hide();
                window.Configure(new(1, ThemePreference.Dark, zh ? LanguagePreference.EnUS : LanguagePreference.ZhCN));
                window.Show();
                Require(ChangeText(window, "Total") == "+140" && window.CopyText.Contains(
                    zh ? "Change since mark: +140" : "自标记以来的变化: +140"), "Language, theme or hiding lost the mark");
                ClickUsage(window, "ResetUsageMark");
                Require(ChangeText(window, "Total") == "0" && !ChangeText(window, "Range").Contains("12:00:00"),
                    "Reset did not move the start");
                ClickUsage(window, "ClearUsageMark");
                Require(mark.IsVisible && !window.CopyText.Contains("Change since mark") &&
                    !window.CopyText.Contains("自标记以来的变化"), "Clear left a comparison in the copy");
            }, NewWindow());

            Test($"partial endpoint, revisions and exact signed counts ({language})", window =>
            {
                window.Configure(new(1, ThemePreference.Dark, language));
                Show(window, first with { IsPartial = true });
                ClickUsage(window, "MarkUsage");
                Show(window, second);
                Require(ChangeText(window, "Note").Contains(partial) && window.CopyText.Contains(partial),
                    "Partial start lost its qualification");
                ClickUsage(window, "ResetUsageMark");
                Show(window, second with { UpdatedAt = clock, InputTokens = 300, OutputTokens = 260, IsPartial = true });
                var note = ChangeText(window, "Note");
                Require(ChangeText(window, "Total") == "0" && ChangeText(window, "Input").EndsWith("-100") &&
                    ChangeText(window, "Output").EndsWith("+100"), "Opposite signed components cancelled incorrectly");
                Require(note.Contains(partial) && note.Contains(zh ? "修订" : "revised") &&
                    window.CopyText.Contains(note), "Partial end or a decreased component was not explained");
                Show(window, second with { UpdatedAt = clock, InputTokens = 0, OutputTokens = 0 });
                Require(ChangeText(window, "Total") == "-560" && !window.CopyText.Contains(partial),
                    "Known zero or negative change lost");
                ClickUsage(window, "ResetUsageMark");
                Show(window, second with { UpdatedAt = clock, InputTokens = long.MaxValue, OutputTokens = 0 });
                Require(ChangeText(window, "Total") == "+9,223,372,036,854,775,807", "Large difference rounded");
            }, NewWindow());

            Test($"unknown, overflow, failed read and reversed observation recover ({language})", window =>
            {
                window.Configure(new(1, ThemePreference.Light, language));
                foreach (var invalid in new DailySnapshot?[] { null, first with { InputTokens = null },
                    first with { OutputTokens = -1 }, first with { InputTokens = long.MaxValue },
                    first with { UpdatedAt = clock.AddSeconds(1) }, first with { Day = first.Day.AddDays(-1) } })
                {
                    Show(window, invalid);
                    Require(!ById<Button>(window, "MarkUsage").IsEnabled, "Invalid mark allowed");
                }
                Show(window, first);
                ClickUsage(window, "MarkUsage");
                Show(window, second);
                Require(ChangeText(window, "Total") == "+140", "Valid read unavailable");
                foreach (var invalid in new DailySnapshot?[] { null, second with { OutputTokens = null },
                    second with { InputTokens = long.MaxValue },
                    second with { UpdatedAt = clock.AddSeconds(1) } })
                {
                    Show(window, invalid);
                    AssertUnavailable(window);
                }
                Show(window, second, failed: true);
                AssertUnavailable(window);
                Show(window, second with { UpdatedAt = Now.AddSeconds(-1) });
                AssertUnavailable(window);
                Require(ChangeText(window, "Range") == "12:00:00 → 11:59:59" &&
                    copies.Last().Contains(zh ? "早于标记" : "predates the mark"), "Missing reversed reading times or explanation");
                Show(window, second);
                Require(ChangeText(window, "Total") == "+140", "A transient failure discarded the valid start");
            }, NewWindow());

            Test($"paused manual read and hidden tray copy across local midnight ({language})", window =>
            {
                window.Configure(new(1, ThemePreference.Light, language));
                var reads = 0;
                using var controller = new DailyController(Application.Current, window,
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N")), false, null, null,
                    readSnapshot: _ => Task.FromResult(++reads == 1 ? first : second),
                    renderState: (state, _, _) => window.SetState(state, clock, Zone));
                controller.Start();
                PumpUntil(() => reads == 1, "Initial read did not start");
                WaitForRefresh(controller);
                window.Show();
                ClickUsage(window, "MarkUsage");
                RefreshMenuItem(controller, zh ? "暂停自动刷新" : "Pause automatic refresh").PerformClick();
                ClickUsage(window, "RefreshStats");
                WaitForRefresh(controller);
                Require(reads == 2 && ChangeText(window, "Total") == "+140" &&
                    ById<TextBlock>(window, "UiActivity").Text.Contains(zh ? "已暂停" : "Paused"), "Manual update while paused lost the mark");
                window.Hide();
                var trayCopy = GetTrayCopyItem(GetControllerTray(controller), language);
                trayCopy.PerformClick();
                Require(copies.Last().Contains(title + ": +140"), "Hidden tray copy lost the comparison");
                clock = Now.AddHours(12).ToUniversalTime();
                trayCopy.PerformClick();
                Require(!copies.Last().Contains(title) && copies.Last().Contains(zh ? "数据已过期" : "Stale"),
                    "Tray copy did not clear yesterday's mark at local midnight");
                clock = Now.AddMinutes(2);
                Show(window, second);
                Require(!window.CopyText.Contains(title), "A date rollback revived yesterday's mark");
                ClickUsage(window, "MarkUsage");
                clock = Now.AddHours(12);
                Show(window, second with { Day = first.Day.AddDays(1), UpdatedAt = clock });
                Require(!window.CopyText.Contains(title), "A new day's first read retained yesterday's mark");
            }, NewWindow());

            Test($"mark and panel copy recheck their own click time ({language})", window =>
            {
                window.Configure(new(1, ThemePreference.Light, language));
                Show(window, first);
                clock = Now.AddHours(12);
                ClickUsage(window, "MarkUsage");
                Require(!window.CopyText.Contains(title) && !ById<Button>(window, "MarkUsage").IsEnabled,
                    "A click following midnight marked yesterday's reading");
                clock = Now.AddMinutes(2);
                Show(window, first);
                ClickUsage(window, "MarkUsage");
                Show(window, second);
                clock = Now.AddSeconds(10);
                ClickUsage(window, "CopyStats");
                Require(!copies.Single().Contains("+140") && copies.Single().Contains(zh ? "数据已过期" : "Stale"),
                    "Copy reused the last render after a clock change");
                clock = Now.AddHours(12);
                ClickUsage(window, "CopyStats");
                Require(!copies.Last().Contains(title) && !window.CopyText.Contains(title),
                    "Panel copy did not clear the mark at local midnight");
            }, NewWindow());
        }
    }

    private static string ChangeText(DailyWindow window, string part) =>
        ById<TextBlock>(window, "UsageChange" + part).Text;

    private static void ClickUsage(DailyWindow window, string id)
    {
        var button = ById<Button>(window, id);
        Require(button.IsEnabled, "Disabled action " + id);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
    }
}
