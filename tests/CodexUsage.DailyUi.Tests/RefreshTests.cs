using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CodexUsage.Daily;
using CodexUsage.DailyPanel;
using Forms = System.Windows.Forms;

internal static partial class Program
{
    private static void TestRefreshAndExit()
    {
        Test("tray can refresh and exit without building a popup, then show the cached reading on demand", host =>
        {
            var app = Application.Current;
            var original = app.MainWindow;
            var rendering = System.Windows.Media.RenderOptions.ProcessRenderMode;
            var anchor = new TrayPopupAnchor(new(-12020, -12050), new(-13800, -13040, 1800, 1040), 96);
            var settings = new PanelSettingsResult(new PanelSettings(Language: LanguagePreference.EnUS));
            try
            {
                foreach (bool open in new[] { false, true })
                {
                    int reads = 0, shutdowns = 0;
                    var count = app.Windows.Count;
                    using var controller = new DailyController(app, null, Path.GetTempPath(), false, null, settings,
                        readSnapshot: _ => { reads++; return Task.FromResult(CurrentTraySnapshot()); },
                        shutdown: () => shutdowns++, captureAnchor: () => anchor);
                    controller.Start();
                    WaitForRefresh(controller);
                    Require(reads == 1 && app.Windows.Count == count && GetControllerTray(controller).Text.Contains("140"),
                        "The background tray requires a popup or lost its first total.");
                    if (open)
                    {
                        controller.RequestShow();
                        PumpUntil(() => app.Windows.Count == count + 1 && app.MainWindow.IsVisible, "Missing first popup");
                        Require(System.Windows.Media.RenderOptions.ProcessRenderMode == System.Windows.Interop.RenderMode.SoftwareOnly,
                            "The tray retained hardware graphics resources for a static popup.");
                        var popup = (DailyWindow)app.MainWindow;
                        Require(popup != host && popup.CopyText.Contains("140") && reads == 1,
                            "The first popup lost its reading or reread the log.");
                        popup.Hide();
                        controller.RequestShow();
                        PumpUntil(() => popup.IsVisible, "Popup was not reused");
                        Require(app.Windows.Count == count + 1, "Repeated activation duplicated the popup.");
                    }
                    RefreshMenuItem(controller, "Exit panel").PerformClick();
                    PumpUntil(() => shutdowns == 1, "Tray exit did not finish");
                    Require(app.Windows.Count == count && !GetControllerTray(controller).Visible, "Tray exit leaked a window.");
                }
            }
            finally
            {
                app.MainWindow = original;
                System.Windows.Media.RenderOptions.ProcessRenderMode = rendering;
            }
        });
        Test("activation follows the current display even after a previous tray press", window =>
        {
            Configure(window, "Light", "EnUS");
            var oldDisplay = new TrayPopupAnchor(new(-12020, -12050), new(-13800, -13040, 1800, 1040), 144);
            var currentDisplay = new TrayPopupAnchor(new(-16020, -16050), new(-17280, -16900, 1280, 900), 96);
            using var controller = new DailyController(Application.Current, window, Path.GetTempPath(), true,
                null, null, captureAnchor: () => currentDisplay);
            var type = typeof(DailyController);
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            type.GetField("_lastTrayPressAnchor", fields)!.SetValue(controller, oldDisplay);
            var placed = type.GetField("_lastPopupAnchor", fields)!;
            window.Hide();
            RefreshMenuItem(controller, "Open daily statistics").PerformClick();
            PumpUntil(() => window.IsVisible, "The tray menu failed to open");
            Require(oldDisplay.Equals(placed.GetValue(controller)), "A menu action lost the actual press position");
            window.Hide();
            controller.RequestShow();
            PumpUntil(() => window.IsVisible, "The activation did not reach the window");
            Require(currentDisplay.Equals(placed.GetValue(controller)), "Activation reused the previous display or DPI");
        });
        foreach (var language in new[] { LanguagePreference.EnUS, LanguagePreference.ZhCN })
        {
            Test($"tray startup caption follows the current read state ({language})", window =>
            {
                window.Configure(new PanelSettings(1, ThemePreference.Light, language));
                var first = new TaskCompletionSource<DailySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
                var second = new TaskCompletionSource<DailySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
                var reads = 0;
                var app = Application.Current ?? throw new InvalidOperationException("UI test application is not running");
                var home = Path.Combine(Path.GetTempPath(), "daily-ui-tray-" + Guid.NewGuid().ToString("N"));
                using var controller = new DailyController(app, window, home, demo: false, settingsStore: null, settingsResult: null,
                    readSnapshot: _ => ++reads == 1 ? first.Task : second.Task);
                var tray = GetControllerTray(controller);
                var chinese = language == LanguagePreference.ZhCN;
                var title = chinese ? "Codex 用量" : "Codex Usage";
                var waiting = chinese ? "等待数据" : "Waiting";
                var reading = chinese ? "正在读取" : "Refreshing";
                var zeroTotal = chinese ? "今日总 token 0" : "Daily total 0 tokens";
                var finalTotal = chinese ? "今日总 token 280" : "Daily total 280 tokens";

                try
                {
                    Require(tray.Visible && tray.Text == "CodexDaily", $"Unexpected initial registration caption: {tray.Text}");

                    controller.Start();
                    Require(tray.Text == $"{title} · {waiting}", $"Unexpected waiting caption: {tray.Text}");

                    PumpUntil(() => reads == 1, "The initial tray read did not start");
                    Require(tray.Text.Contains(reading, StringComparison.Ordinal) && !tray.Text.Contains(waiting, StringComparison.Ordinal),
                        $"Unexpected reading caption: {tray.Text}");

                    first.SetResult(CurrentTraySnapshot() with { InputTokens = 0, OutputTokens = 0, AverageTps = null });
                    WaitForRefresh(controller);
                    Require(tray.Text.StartsWith($"{title} · {zeroTotal} · —", StringComparison.Ordinal) &&
                        !tray.Text.Contains(reading, StringComparison.Ordinal), $"Unexpected zero caption: {tray.Text}");

                    RefreshMenuItem(controller, chinese ? "刷新统计" : "Refresh statistics").PerformClick();
                    PumpUntil(() => reads == 2, "The explicit tray read did not start");
                    Require(tray.Text.Contains(zeroTotal, StringComparison.Ordinal) && tray.Text.Contains(reading, StringComparison.Ordinal),
                        $"The read dropped the last known zero: {tray.Text}");

                    second.SetResult(CurrentTraySnapshot() with { InputTokens = 200, OutputTokens = 80, AverageTps = 40.0 / 9.0 });
                    WaitForRefresh(controller);
                    Require(tray.Text.StartsWith($"{title} · {finalTotal} · ≈4.4 t/s", StringComparison.Ordinal) &&
                        !tray.Text.Contains(waiting, StringComparison.Ordinal) && !tray.Text.Contains(reading, StringComparison.Ordinal),
                        $"Unexpected populated caption: {tray.Text}");
                    RequireCopyLine(window.CopyText, chinese ? "总 token: 280" : "Total tokens: 280");
                }
                finally
                {
                    first.TrySetCanceled();
                    second.TrySetCanceled();
                }
            });
        }

        Test("resume and coalesced refreshes settle after a failed redraw", window =>
        {
            var firstRead = new TaskCompletionSource<DailySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0;
            var redrawFailures = 0;
            var failResumeRedraw = false;
            using var controller = CreateRefreshTestController(window,
                _ => ++reads == 1 ? firstRead.Task : Task.FromResult(Fixture() with { OutputTokens = 80 + reads }),
                state =>
                {
                    if (state.IsBusy && failResumeRedraw)
                    {
                        failResumeRedraw = false;
                        redrawFailures++;
                        throw new InvalidOperationException("Synthetic busy redraw failure");
                    }
                    window.SetState(state, Now, Zone);
                });
            try
            {
                var pause = RefreshMenuItem(controller, "Pause automatic refresh");
                pause.PerformClick();
                Require(ById<TextBlock>(window, "UiActivity").Text == "Paused", "Initial pause was not presented");

                failResumeRedraw = true;
                pause.PerformClick();
                PumpUntil(() => reads == 1, "Resume did not reach the reader after a failed redraw");
                Require(redrawFailures == 1, "The controlled resume redraw did not fail");
                Require(!firstRead.Task.IsCompleted, "The source read must still be in flight for this assertion");
                Require(!ControllerField<DailyPresentationState>(controller, "_state").RefreshFailed,
                    "The failed redraw marked the read as failed before the reader returned");

                var refresh = ById<Button>(window, "RefreshStats");
                for (var i = 0; i < 3; i++) refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                pause.PerformClick();
                pause.PerformClick();
                var scheduler = ControllerField<RefreshCoordinator>(controller, "_scheduler");
                Require(scheduler.IsBusy && scheduler.HasPendingRefresh && reads == 1, "Manual and resume requests must queue without overlapping the read");

                firstRead.SetResult(Fixture());
                WaitForRefresh(controller);
                Require(reads == 2 && !scheduler.IsBusy && !scheduler.HasPendingRefresh,
                    "Manual and resume intents must settle as exactly one follow-up");
                RequireCopyLine(window.CopyText, "Total tokens: 182");
                Require(ById<TextBlock>(window, "DataQuality").Text == "Local", "A display failure was treated as a read failure");

                RefreshMenuItem(controller, "Refresh statistics").PerformClick();
                WaitForRefresh(controller);
                Require(reads == 3 && !scheduler.IsBusy, "A later explicit refresh must be admitted and settle");
                RequireCopyLine(window.CopyText, "Total tokens: 183");
            }
            finally { firstRead.TrySetCanceled(); }
        });

        Test("only a failure from the read boundary stales the original snapshot", window =>
        {
            var reads = 0;
            using var controller = CreateRefreshTestController(window, _ => ++reads == 2
                ? Task.FromException<DailySnapshot>(new IOException("Synthetic source read failure"))
                : Task.FromResult(Fixture()),
                state => window.SetState(state, Now, Zone));
            var refresh = ById<Button>(window, "RefreshStats");
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForRefresh(controller);
            Require(ById<TextBlock>(window, "DataQuality").Text == "Local", "The first result should be current");

            controller.HandleOperationFailure(new InvalidOperationException("Synthetic unrelated operation failure"));
            Require(!ControllerField<DailyPresentationState>(controller, "_state").RefreshFailed,
                "An unrelated operation cannot mark the last read as failed");

            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForRefresh(controller);
            Require(reads == 2 && ById<TextBlock>(window, "DataQuality").Text == "Stale", "The failed read should stale the retained result");
            RequireCopyLine(window.CopyText, "Snapshot date: 2026-10-23 · Local time · UTC+08:00");
            RequireCopyLine(window.CopyText, "Updated: 2026-10-23 12:00:00 +08:00");
            RequireCopyLine(window.CopyText, "Total tokens: 140");
            RequireCopyLine(window.CopyText, "The last refresh failed; any retained snapshot keeps its original date and time.");
        });

        Test("exit cancels and joins the read even when the exit redraw fails", window =>
        {
            var read = new TaskCompletionSource<DailySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            var readToken = CancellationToken.None;
            var exitRedraws = 0;
            var closed = false;
            var shutdown = false;
            window.Closed += (_, _) => closed = true;
            using var controller = CreateRefreshTestController(window,
                token => { readToken = token; return read.Task; },
                state =>
                {
                    if (state.IsExiting)
                    {
                        exitRedraws++;
                        throw new InvalidOperationException("Synthetic exit redraw failure");
                    }
                    window.SetState(state, Now, Zone);
                },
                () => shutdown = true);
            try
            {
                controller.Start();
                PumpUntil(() => readToken.CanBeCanceled, "The initial refresh did not enter the reader");
                var scheduler = ControllerField<RefreshCoordinator>(controller, "_scheduler");
                var timer = ControllerField<DispatcherTimer>(controller, "_timer");
                var tray = GetControllerTray(controller);
                Require(timer.IsEnabled && tray.Visible, "The timer and tray must be active before exit");
                RefreshMenuItem(controller, "Refresh statistics").PerformClick();
                Require(scheduler.HasPendingRefresh, "The in-flight refresh must have pending work to discard");

                window.Dispatcher.Invoke(RefreshMenuItem(controller, "Exit panel").PerformClick, DispatcherPriority.Normal);
                Require(exitRedraws == 1, "The controlled exit redraw was not exercised");
                Require(!timer.IsEnabled && !tray.Visible && readToken.IsCancellationRequested, "Exit must stop callbacks and cancel the in-flight read");
                Require(scheduler.IsExiting && scheduler.IsBusy && !scheduler.HasPendingRefresh, "Exit must discard the pending request and retain the in-flight obligation");
                Require(!closed && !shutdown, "Exit must wait for the actual read to settle");

                read.SetCanceled(readToken);
                PumpUntil(() => shutdown, "Cleanup did not request shutdown after the read ended");
                Require(closed && !scheduler.IsBusy, "The window and scheduler must finish closing after the read");
            }
            finally { read.TrySetCanceled(); }
        });
    }

    private static DailySnapshot CurrentTraySnapshot()
    {
        var now = DateTimeOffset.Now;
        return Fixture() with { Day = DateOnly.FromDateTime(now.LocalDateTime), UpdatedAt = now };
    }

    private static DailyController CreateRefreshTestController(DailyWindow window,
        Func<CancellationToken, Task<DailySnapshot>> read, Action<DailyPresentationState> render, Action? shutdown = null)
    {
        window.Configure(new PanelSettings(1, ThemePreference.Light, LanguagePreference.EnUS));
        var app = Application.Current ?? throw new InvalidOperationException("UI test application is not running");
        var home = Path.Combine(Path.GetTempPath(), "daily-ui-refresh-" + Guid.NewGuid().ToString("N"));
        return new DailyController(app, window, home, demo: false, settingsStore: null, settingsResult: null,
            readSnapshot: read, renderState: (state, _, _) => render(state), shutdown: shutdown);
    }

    private static T ControllerField<T>(DailyController controller, string name) where T : class =>
        typeof(DailyController).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(controller) as T
            ?? throw new InvalidOperationException("Missing controller field " + name);

    private static Forms.ToolStripMenuItem RefreshMenuItem(DailyController controller, string text) =>
        GetControllerTray(controller).ContextMenuStrip!.Items.OfType<Forms.ToolStripMenuItem>().Single(item => item.Text == text);

    private static void WaitForRefresh(DailyController controller)
    {
        var refresh = ControllerField<Task>(controller, "_refresh");
        PumpUntil(() => refresh.IsCompleted, "The refresh task did not settle");
        refresh.GetAwaiter().GetResult();
    }

    private static void PumpUntil(Func<bool> condition, string failure)
    {
        if (condition()) return;
        var elapsed = Stopwatch.StartNew();
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { if (condition() || elapsed.Elapsed >= TimeSpan.FromSeconds(3)) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Require(condition(), failure);
    }
}
