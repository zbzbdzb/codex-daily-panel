using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using CodexUsage.DailyPanel;

internal static partial class Program
{
    private static void TestPanelActions()
    {
        Test("keyboard navigation follows header, reading, settings and footer", window =>
        {
            window.SetState(new() { Snapshot = Fixture() }, Now, Zone);
            ById<Expander>(window, "Preferences").IsExpanded = true;
            window.UpdateLayout();
            var expected = new[] { "TogglePause", "HidePanel", "MarkUsage", "StatisticsDetails", "Preferences",
                "ThemePreference", "LanguagePreference", "CopyStats", "RefreshStats", "OpenLogs", "ExitPanel" };
            var order = Descendants(window).OfType<Control>().Where(x => x.IsVisible)
                .Select(AutomationProperties.GetAutomationId).Where(expected.Contains).ToArray();
            Require(order.SequenceEqual(expected), "Unexpected navigation order: " + string.Join(", ", order));
        });
        Test("a disappearing mark action hands focus to its replacement", window =>
        {
            window.SetState(new() { Snapshot = Fixture() }, Now, Zone);
            var mark = ById<Button>(window, "MarkUsage");
            var reset = ById<Button>(window, "ResetUsageMark");
            var clear = ById<Button>(window, "ClearUsageMark");
            FocusManager.SetFocusedElement(window, mark);
            ClickUsage(window, "MarkUsage");
            Require(FocusManager.GetFocusedElement(window) == reset, "Mark lost the user's place");
            FocusManager.SetFocusedElement(window, clear);
            ClickUsage(window, "ClearUsageMark");
            Require(FocusManager.GetFocusedElement(window) == mark, "Clear lost the user's place");
            FocusManager.SetFocusedElement(window, ById<Button>(window, "CopyStats"));
            ClickUsage(window, "MarkUsage");
            Require(FocusManager.GetFocusedElement(window) == ById<Button>(window, "CopyStats"),
                "A programmatic update moved unrelated focus");
        }, new DailyWindow(() => Now, _ => { }));
        Test("unavailable readings keep keyboard focus on an enabled action", window =>
        {
            window.SetState(new() { Snapshot = Fixture() }, Now, Zone);
            ClickUsage(window, "MarkUsage");
            FocusManager.SetFocusedElement(window, ById<Button>(window, "ResetUsageMark"));
            window.SetState(new() { Snapshot = Fixture(), RefreshFailed = true }, Now, Zone);
            var clear = ById<Button>(window, "ClearUsageMark");
            Require(FocusManager.GetFocusedElement(window) == clear && clear.IsEnabled,
                "An unavailable reading left focus on disabled Reset");
            ClickUsage(window, "ClearUsageMark");
            var refresh = ById<Button>(window, "RefreshStats");
            Require(FocusManager.GetFocusedElement(window) == refresh && refresh.IsEnabled,
                "Clearing without a valid reading should lead to the refresh action");
        }, new DailyWindow(() => Now, _ => { }));
        Test("panel and tray share pause, language changes and resume", window =>
        {
            var reads = 0;
            using var controller = CreateRefreshTestController(window,
                _ => { reads++; return Task.FromResult(Fixture()); },
                state => window.SetState(state, Now, Zone));
            var button = ById<Button>(window, "TogglePause");
            var scheduler = ControllerField<RefreshCoordinator>(controller, "_scheduler");
            Require(AutomationProperties.GetName(button) == "Pause automatic refresh", "Pause is not discoverable");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(scheduler.IsPaused && reads == 0 && !scheduler.Request(RefreshReason.Automatic),
                "Pausing must suppress scheduled work");
            Require(AutomationProperties.GetName(button) == "Resume automatic refresh" &&
                RefreshMenuItem(controller, "Resume automatic refresh").Checked, "Tray and panel disagree");
            ById<Expander>(window, "Preferences").IsExpanded = true;
            window.UpdateLayout();
            ById<ComboBox>(window, "LanguagePreference").SelectedIndex = (int)LanguagePreference.ZhCN;
            Require(AutomationProperties.GetName(button) == "恢复自动刷新", "Language switch lost the pause action");
            RefreshMenuItem(controller, "恢复自动刷新").PerformClick();
            WaitForRefresh(controller);
            Require(reads == 1 && !scheduler.IsPaused && !RefreshMenuItem(controller, "暂停自动刷新").Checked &&
                AutomationProperties.GetName(button) == "暂停自动刷新", "Tray resume did not update the panel and read once");
            RefreshMenuItem(controller, "暂停自动刷新").PerformClick();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForRefresh(controller);
            Require(reads == 2 && !scheduler.IsPaused, "Panel resume did not schedule exactly one read");
        });
        Test("F5 is a manual refresh while paused and shortcuts stop on exit", window =>
        {
            var requests = 0;
            window.RefreshRequested += () => requests++;
            window.SetState(new() { Snapshot = Fixture(), IsPaused = true }, Now, Zone);
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.F5)
            { RoutedEvent = Keyboard.KeyDownEvent };
            window.RaiseEvent(key);
            Require(key.Handled && requests == 1, "F5 was not routed while paused");
            Require(AutomationProperties.GetAcceleratorKey(ById<Button>(window, "RefreshStats")) == "F5" &&
                AutomationProperties.GetAcceleratorKey(ById<Button>(window, "CopyStats")) == "Ctrl+C", "Shortcut names missing");
            window.SetState(new() { Snapshot = Fixture(), IsExiting = true }, Now, Zone);
            key.Handled = false;
            window.RaiseEvent(key);
            Require(requests == 1 && !ById<Button>(window, "TogglePause").IsEnabled, "Exit still accepts actions");
        });
        Test("weekly bar separates exhausted, expired, invalid and missing data", window =>
        {
            Configure(window, "Dark", "EnUS");
            var snapshot = Fixture() with { Weekly = new(27.5, Now.AddMinutes(1), Now) };
            window.SetState(new() { Snapshot = snapshot }, Now, Zone);
            var level = ById<ProgressBar>(window, "WeeklyRemaining");
            Require(level.IsVisible && level.Value == 72.5 && level.Maximum == 100 &&
                AutomationProperties.GetName(level).Contains("72.5% remaining", StringComparison.Ordinal), "Wrong accessible remaining percentage");
            window.SetState(new() { Snapshot = snapshot with { Weekly = new(100, Now.AddMinutes(1), Now) } }, Now, Zone);
            Require(level.IsVisible && level.Value == 0 && window.CopyText.Contains("0% remaining"), "Exhausted allowance hidden");
            window.SetState(new() { Snapshot = snapshot }, Now.AddMinutes(1), Zone);
            Require(!level.IsVisible && !window.CopyText.Contains("72.5% remaining"), "Expired allowance displayed");
            foreach (var invalid in new[] { double.NaN, -1, 101 })
            {
                window.SetState(new() { Snapshot = snapshot with { Weekly = new(invalid, null, Now) } }, Now, Zone);
                Require(!level.IsVisible && window.CopyText.Contains("No valid weekly snapshot"), "Invalid percentage displayed");
            }
            window.SetState(new() { Snapshot = Fixture() }, Now, Zone);
            Require(!level.IsVisible, "Missing allowance was interpreted as exhausted");
        });
        Test("compact quantities retain precision without duplicate lines and speed has units", window =>
        {
            Configure(window, "Light", "EnUS");
            window.SetState(new() { Snapshot = Fixture() }, Now, Zone);
            Require(Descendants(window).OfType<TextBlock>().Count(t => t.IsVisible && t.Text == "140") == 1,
                "Small total is repeated");
            Require(ById<TextBlock>(window, "AverageTps").Text == "4.44" && Texts(window).Contains("tok/s"),
                "Missing speed unit");
            var big = Fixture() with { InputTokens = 12345678, OutputTokens = 7000, AverageTps = null };
            window.SetState(new() { Snapshot = big }, Now, Zone);
            Require(ById<TextBlock>(window, "TotalTokens").Text == "12.35M" &&
                Descendants(window).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == "12,352,678"),
                "Abbreviating a large total hid its exact value");
            Require(!Descendants(window).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == "tok/s"),
                "Unknown speed looks numeric");
        });
        Test("empty logs give a next step without inventing usage", window =>
        {
            foreach (var language in new[] { "EnUS", "ZhCN" })
            {
                Configure(window, "Light", language);
                var empty = Fixture() with { InputTokens = null, OutputTokens = null, SourceCount = 0 };
                window.SetState(new() { Snapshot = empty }, Now, Zone);
                var help = ById<TextBlock>(window, "UsageHint");
                Require(help.IsVisible && help.Text.Contains(language == "EnUS" ? "log folder" : "日志目录") &&
                    ById<TextBlock>(window, "TotalTokens").Text == "—", "Missing setup guidance or placeholder");
                window.SetState(new() { Snapshot = empty with { InputTokens = 0, OutputTokens = 0 } }, Now, Zone);
                Require(!help.IsVisible, "Known zero reads like a missing source");
            }
        });
        Test("a nonzero weekly balance must not round to exhausted or full", window =>
        {
            Configure(window, "Light", "EnUS");
            foreach (var (used, expected) in new[] { (99.99, "<0.1% remaining"), (0.01, ">99.9% remaining"),
                (100d, "0% remaining"), (0d, "100% remaining") })
            {
                window.SetState(new() { Snapshot = Fixture() with { Weekly = new(used, null, Now) } }, Now, Zone);
                Require(ById<TextBlock>(window, "WeeklyReading").Text == expected &&
                    window.CopyText.Contains("Weekly log snapshot: " + expected), "Balance display and copy must say " + expected);
            }
        });
        Test("large signed-64 bit counts fit a narrow card and copy exactly", window =>
        {
            Configure(window, "Dark", "EnUS");
            window.Width = 360;
            window.Height = 480;
            window.SetState(new() { Snapshot = Fixture() with { InputTokens = long.MaxValue - 400, OutputTokens = 400 } }, Now, Zone);
            window.UpdateLayout();
            foreach (var id in new[] { "TotalTokens", "TotalInput" })
            {
                var number = ById<TextBlock>(window, id);
                Require(number.ActualHeight < 1.8 * number.FontSize, id + " wraps inside the card");
            }
            Require(window.CopyText.Contains("Total tokens: 9,223,372,036,854,775,807"), "Maximum total lost precision");
        });
        Test("creating a mark reveals the change on a small work area", window =>
        {
            window.Width = 360;
            window.Height = 360;
            window.SetState(new() { Snapshot = Fixture() }, Now, Zone);
            window.UpdateLayout();
            var mark = ById<Button>(window, "MarkUsage");
            mark.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            window.UpdateLayout();
            var scroll = ById<ScrollViewer>(window, "StatisticsScroll");
            var amount = ById<TextBlock>(window, "UsageChangeTotal");
            var y = amount.TranslatePoint(new Point(), scroll).Y;
            Require(amount.Text == "0" && y >= 0 && y + amount.ActualHeight <= scroll.ActualHeight,
                "After marking, the result is outside the viewport");
        }, new DailyWindow(() => Now, _ => { }));
        Test("tray icon is recognizable at Windows notification size", window =>
        {
            using var controller = CreateCopyTestController(window, LanguagePreference.EnUS);
            var icon = GetControllerTray(controller).Icon ?? throw new InvalidOperationException("Missing tray icon");
            using var tile = icon.ToBitmap();
            var center = tile.GetPixel(tile.Width / 2, tile.Height / 2);
            var inset = tile.GetPixel(tile.Width / 8, tile.Height / 2);
            Require(center.A > 240 && center.R > 240 && center.G > 240 && center.B > 240 &&
                inset.A > 240 && inset.B > inset.R && tile.GetPixel(0, 0).A < 40,
                "Expected white bars on the same rounded blue tile used by the panel");
        });
        foreach (var lang in new[] { LanguagePreference.EnUS, LanguagePreference.ZhCN })
        {
            Test($"successful log reread distinguishes missing and expired weekly snapshots ({lang})", window =>
            {
                window.Configure(new PanelSettings(1, ThemePreference.Light, lang));
                var expired = lang == LanguagePreference.EnUS ? "Snapshot expired" : "快照已过期";
                var missing = lang == LanguagePreference.EnUS ? "No valid weekly snapshot" : "暂无有效周额度快照";
                foreach (var hasReset in new[] { true, false })
                {
                    var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "daily-weekly-" + Guid.NewGuid().ToString("N"));
                    var sessions = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "sessions"));
                    using var monitor = new SessionLogMonitor(root, Zone);
                    void Refresh(DateTimeOffset at)
                    {
                        var snapshot = Task.Run(() => monitor.RefreshAsync(at)).GetAwaiter().GetResult();
                        window.SetState(new() { Snapshot = snapshot }, at, Zone);
                    }
                    var status = ById<TextBlock>(window, "WeeklyReading");
                    Refresh(Now);
                    Require(status.Text == missing && !window.CopyText.Contains(expired), "Missing data was treated as expired");
                    var reset = hasReset ? (long?)Now.AddMinutes(1).ToUnixTimeSeconds() : null;
                    var row = new
                    {
                        type = "event_msg", timestamp = Now,
                        payload = new
                        {
                            type = "token_count",
                            rate_limits = new { limit_id = "codex", secondary = new { used_percent = 40, window_minutes = 10080, resets_at = reset } }
                        }
                    };
                    System.IO.File.WriteAllText(System.IO.Path.Combine(sessions.FullName, "weekly.jsonl"),
                        System.Text.Json.JsonSerializer.Serialize(row) + "\n");
                    Refresh(hasReset ? Now.AddSeconds(30) : Now.AddMinutes(15));
                    Require(status.Text.Contains("60%"), "No initial weekly balance to expire");
                    Refresh(hasReset ? Now.AddMinutes(1) : Now.AddMinutes(15).AddSeconds(1));
                    Require(status.Text == expired && window.CopyText.Contains(expired) && !window.CopyText.Contains("60%") &&
                        !ById<ProgressBar>(window, "WeeklyRemaining").IsVisible, "Lost the expiry reason after reading the file again");
                }
            });
        }
    }
}
