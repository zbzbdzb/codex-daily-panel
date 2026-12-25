using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CodexUsage.Daily;

namespace CodexUsage.DailyPanel;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (!DailyOptions.TryParse(args, out var parsed, out var error))
        {
            WriteConsole(error ?? "Invalid arguments.", isError: true);
            return 2;
        }
        var options = parsed!;
        if (options.ShowHelp) { WriteConsole(DailyOptions.HelpText); return 0; }
        if (options.ShowVersion)
        {
            WriteConsole("CodexDaily " + (typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown"));
            return 0;
        }
        var demo = options.Demo;
        var render = options.RenderPath;
        var snapshot = options.SnapshotPath;
        var home = options.Home;
        var strings = new DailyStrings(LanguagePreference.System);
        try
        {
            if (snapshot is not null)
            {
                if (demo)
                {
                    File.WriteAllText(snapshot, JsonSerializer.Serialize(DemoSnapshot(), new JsonSerializerOptions { WriteIndented = true }));
                    return 0;
                }
                using var monitor = new SessionLogMonitor(home, TimeZoneInfo.Local);
                var result = monitor.ReadLiveSnapshotAsync().GetAwaiter().GetResult();
                File.WriteAllText(snapshot, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
                return monitor.IsLoading ? 3 : 0;
            }
            if (options.StartupAction is { } action)
            {
                var startup = LoginStartup.ForCurrentUser(home, options.SettingsDirectory);
                var state = action == "status" ? startup.Read() : startup.SetEnabled(action == "on");
                var failed = state is StartupState.Unavailable or StartupState.Conflict
                    || action == "on" && state != StartupState.Enabled
                    || action == "off" && state != StartupState.Disabled;
                WriteConsole("Windows Startup shortcut: " + state, isError: failed);
                return failed ? 1 : 0;
            }
            using var instance = demo || options.Standalone ? null : SingleInstanceCoordinator.Acquire(home);
            if (instance is { IsPrimary: false })
            {
                if (options.AutoStart) return 0;
                if (instance.TryActivateFromLaunchAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult()) return 0;
                WriteConsole("The existing CodexDaily instance could not be activated. Try again after it has finished exiting.", isError: true);
                return 1;
            }
            var settingsStore = new PanelSettingsStore(options.SettingsDirectory ?? PanelSettingsStore.DefaultDirectory);
            var settingsResult = settingsStore.Load();
            strings = new DailyStrings(settingsResult.Settings.Language);
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var window = new DailyWindow(options.Standalone);
            window.Configure(settingsResult.Settings);
            application.MainWindow = window;
            if (render is not null)
            {
                window.Update(DemoSnapshot(), true);
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                window.Left = -32000;
                window.Top = -32000;
                window.Show();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                window.UpdateLayout();
                var image = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * 1.5), (int)Math.Ceiling(window.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
                image.Render(window);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using (var stream = File.Create(render)) encoder.Save(stream);
                window.Close();
                application.Shutdown();
                return 0;
            }
            using var controller = new DailyController(application, window, home, demo,
                options.Standalone ? null : settingsStore, settingsResult);
            if (instance is not null) controller.BindStartup(LoginStartup.ForCurrentUser(home, options.SettingsDirectory));
            application.DispatcherUnhandledException += (_, e) =>
            {
                if (e.Exception is OutOfMemoryException) return;
                e.Handled = true;
                controller.HandleOperationFailure(e.Exception);
            };
            controller.Start();
            instance?.StartListening(controller.RequestShow);
            if (options.ShowOnStartup) controller.RequestShow();
            return application.Run();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (snapshot is not null)
            {
                // A missing/locked/unwritable output must not throw a second exception
                // while trying to report the original operation failure.
                try { File.WriteAllText(snapshot, JsonSerializer.Serialize(new { error = exception.GetType().Name })); }
                catch (Exception writeError) when (writeError is not OutOfMemoryException) { }
                WriteConsole("Snapshot operation failed: " + exception.GetType().Name, isError: true);
            }
            else if (render is not null) WriteConsole("Render operation failed: " + exception.GetType().Name, isError: true);
            else if (options.AutoStart || options.StartupAction is not null) WriteConsole("Startup failed: " + exception.GetType().Name, isError: true);
            else MessageBox.Show(strings["StartupFailed"], strings["Title"], MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
    }

    private static void WriteConsole(string message, bool isError = false)
    {
        try
        {
            // WinExe can still serve CLI callers. Keep redirected handles intact;
            // attach to a parent console only when no console is already attached.
            if (OperatingSystem.IsWindows()) AttachConsole(unchecked((uint)-1));
            (isError ? Console.Error : Console.Out).WriteLine(message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);

    internal static DailySnapshot DemoSnapshot()
    {
        var now = DateTimeOffset.Now;
        var day = DateOnly.FromDateTime(now.DateTime);
        var days = Enumerable.Range(-Math.Max(day.Day - 1, 6), Math.Max(day.Day, 7))
            .Select(i => i == 0 ? new UsageDay(day, 120989545, 639259, 1102)
                : i % 5 == 0 ? new UsageDay(day.AddDays(i), null, null, 0)
                : new UsageDay(day.AddDays(i), 34500000 + i * i % 13 * 8300000, 412000 - i * 102, 720 - i)).ToArray();
        return new(day, now, 120989545, 117878016, 639259, 353523,
            18252, 18041, 35.02, 4, 38, 0, 4, false, "演示数据 · 不读取真实日志",
            new WeeklyAllowance(27, now.AddDays(7), now.AddMinutes(-2)))
        {
            TimedTurnCount = 36, ExcludedTimingTurnCount = 2, ExcludedWaitSeconds = 4800,
            RequestCount = 1102, ReconciledUsageTurnCount = 38, UsageTurnCount = 38, History = new(days, false)
        };
    }
}
