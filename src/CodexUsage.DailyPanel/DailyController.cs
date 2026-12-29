using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using CodexUsage.Daily;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace CodexUsage.DailyPanel;

internal sealed class DailyController : IDisposable
{
    private readonly Application _app;
    private DailyWindow? _window;
    private bool Standalone => _window?.Standalone == true;
    private AnalysisWindow? _analysis;
    private readonly SessionLogMonitor? _monitor;
    private readonly Func<CancellationToken, Task<DailySnapshot>> _readSnapshot;
    private readonly Action<DailyPresentationState, DateTimeOffset, TimeZoneInfo>? _renderState;
    private readonly Action _shutdown;
    private readonly Func<TrayPopupAnchor> _captureAnchor;
    private readonly string _home;
    private readonly bool _demo;
    private readonly Forms.NotifyIcon _tray;
    private readonly Icon _icon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly DispatcherTimer _timer;
    private readonly CancellationTokenSource _lifetime = new();
    private Task _refresh = Task.CompletedTask;
    private readonly RefreshCoordinator _scheduler = new();
    private readonly PanelSettingsStore? _settingsStore;
    private readonly Forms.ToolStripMenuItem _pauseItem;
    private LoginStartup? _startup;
    private Forms.ToolStripMenuItem? _startupItem;
    private DailyPresentationState _state = new();
    private DailyStrings _strings;
    private PanelSettings _settings;
    private bool _disposed;
    private bool _exiting;
    private bool _reportingOperationFailure;
    private bool _openingPopup;
    private readonly TrayPopupInteraction _popupInteraction = new();
    private TrayPopupAnchor? _lastPopupAnchor;
    private TrayPopupAnchor? _lastTrayPressAnchor;

    public DailyController(Application app, DailyWindow window, string home, bool demo)
        : this(app, window, home, demo, null, null) { }

    public DailyController(Application app, DailyWindow? window, string home, bool demo,
        PanelSettingsStore? settingsStore, PanelSettingsResult? settingsResult,
        Func<CancellationToken, Task<DailySnapshot>>? readSnapshot = null,
        Action<DailyPresentationState, DateTimeOffset, TimeZoneInfo>? renderState = null,
        Action? shutdown = null, Func<TrayPopupAnchor>? captureAnchor = null)
    {
        _app = app;
        _renderState = renderState;
        _shutdown = shutdown ?? app.Shutdown;
        _captureAnchor = captureAnchor ?? TrayPopupPlacement.CaptureAnchor;
        _home = Path.GetFullPath(home);
        _demo = demo;
        _settingsStore = settingsStore;
        _settings = settingsResult?.Settings ?? window?.Settings ?? new PanelSettings();
        _strings = new(_settings.Language);
        if (settingsResult?.Issue is { } issue) _state = _state with { Issues = [new DailyIssue(issue.Code)] };
        if (window is not null) AttachWindow(window);
        _monitor = demo || readSnapshot is not null ? null : new SessionLogMonitor(_home, TimeZoneInfo.Local);
        _readSnapshot = readSnapshot ?? ReadFromMonitorAsync;
        _icon = CreateIcon();
        _menu = new Forms.ContextMenuStrip();
        _menu.Items.Add(_strings["Open"], null, (_, _) => _app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ShowFromTray)));
        _menu.Items.Add(_strings["Copy"], null, (_, _) => Copy());
        _menu.Items.Add(_strings["Refresh"], null, (_, _) => BeginRefresh());
        _pauseItem = new Forms.ToolStripMenuItem(_strings["Pause"]) { CheckOnClick = true };
        _pauseItem.CheckedChanged += (_, _) =>
        {
            if (_exiting) return;
            var resume = _scheduler.SetPaused(_pauseItem.Checked);
            _pauseItem.Text = _strings[_scheduler.IsPaused ? "Resume" : "Pause"];
            if (resume) StartAdmittedRefresh();
            else TryRefreshView();
        };
        _menu.Items.Add(_pauseItem);
        _menu.Items.Add(_strings["Folder"], null, (_, _) => OpenFolder());
        _menu.Items.Add(_strings["Analysis"], null, (_, _) => RequestAnalysis());
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(_strings["Exit"], null, async (_, _) => await ExitAsync());
        // Explorer can retain the initial tooltip as part of the accessible name.
        _tray = new Forms.NotifyIcon { Icon = _icon, Text = "CodexDaily", ContextMenuStrip = _menu, Visible = !Standalone };
        _tray.MouseDown += (_, e) =>
        {
            if (e.Button is Forms.MouseButtons.Left or Forms.MouseButtons.Right)
                _lastTrayPressAnchor = _captureAnchor();
        };
        _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) TogglePopup(); };
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
        _timer.Tick += (_, _) =>
        {
            if (!_exiting && !RequestRefresh(RefreshReason.Automatic)) TryRefreshView();
        };
        SystemEvents.UserPreferenceChanged += SystemPreferenceChanged;
        StyleMenu();
    }

    private DailyWindow EnsureWindow()
    {
        if (_window is not null) return _window;
        PrepareTrayRendering();
        var window = new DailyWindow();
        AttachWindow(window);
        _app.MainWindow = window;
        window.SetState(_state, DateTimeOffset.Now, TimeZoneInfo.Local);
        return window;
    }

    private void PrepareTrayRendering()
    {
        // The small static surfaces otherwise keep a graphics device resident
        // long after the popup has been hidden. This affects only this process.
        // Leave standalone windows alone and defer WPF until the first open.
        if (_window is null && _analysis is null)
            System.Windows.Media.RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
    }

    private void AttachWindow(DailyWindow window)
    {
        _window = window;
        _window.Configure(_settings);
        _window.SetDemo(_demo);
        _window.RefreshRequested += BeginRefresh;
        _window.AnalysisRequested += RequestAnalysis;
        _window.PauseToggleRequested += TogglePause;
        _window.FolderRequested += OpenFolder;
        _window.ExitRequested += async () => await ExitAsync();
        _window.Closing += HideOnClose;
        if (!window.Standalone) _window.Deactivated += (_, _) => HideWhenDeactivated();
        _window.SettingsChanged += ChangeSettings;
        if (_startup is not null) _window.StartupToggleRequested += ToggleStartup;
    }

    public void Start()
    {
        if (_window is { Standalone: true }) _window.Show();
        else _window?.Hide();
        _tray.Text = _strings["Title"] + " · " + _strings["Waiting"];
        RequestRefresh(RefreshReason.Initial);
        _timer.Start();
    }

    internal void BindStartup(LoginStartup startup)
    {
        if (_demo || Standalone || _startup is not null) return;
        _startup = startup;
        _startupItem = new Forms.ToolStripMenuItem { Name = "LoginStartup" };
        _startupItem.Click += (_, _) => ToggleStartup();
        _menu.Items.Insert(_menu.Items.Count - 2, _startupItem);
        _menu.Opening += (_, _) => RefreshStartup();
        if (_window is not null) _window.StartupToggleRequested += ToggleStartup;
        RefreshStartup();
        StyleMenu();
    }

    private void ToggleStartup()
    {
        if (_exiting || _startupItem is not { Enabled: true } || _startup is null) return;
        var enabled = !_startupItem.Checked;
        var result = _startup.SetEnabled(enabled);
        var failed = result != (enabled ? StartupState.Enabled : StartupState.Disabled);
        RefreshStartup(result, failed);
        if (failed && _window?.IsVisible != true)
            _tray.ShowBalloonTip(4000, _strings["Title"], _startupItem.ToolTipText ?? _strings["StartupFailedWrite"], Forms.ToolTipIcon.Warning);
    }

    private void RefreshStartup(StartupState? result = null, bool failed = false)
    {
        if (_startup is null || _startupItem is null) return;
        var state = result ?? _startup.Read();
        var hint = state switch
        {
            StartupState.Conflict => "StartupConflict",
            StartupState.Unavailable => "StartupUnavailable",
            _ when failed => "StartupFailedWrite",
            StartupState.OtherInstallation => "StartupOther",
            _ => "StartupHint"
        };
        _startupItem.Text = _strings["LoginStartup"];
        _startupItem.ToolTipText = _strings[hint];
        _startupItem.Checked = state == StartupState.Enabled;
        _startupItem.Enabled = state is not (StartupState.Conflict or StartupState.Unavailable);
        _window?.SetStartupState(state, hint);
    }

    private void TogglePause()
    {
        if (!_exiting) _pauseItem.Checked = !_scheduler.IsPaused;
    }

    private void BeginRefresh()
    {
        RequestRefresh(RefreshReason.Manual);
    }

    private bool RequestRefresh(RefreshReason reason)
    {
        if (!_scheduler.Request(reason)) return false;
        StartAdmittedRefresh();
        return true;
    }

    private void StartAdmittedRefresh() => _refresh = RefreshAsync();

    private async Task RefreshAsync()
    {
        // Publish the task before invoking any presentation callback that can reenter the UI.
        await Dispatcher.Yield(DispatcherPriority.Background);
        bool followUp;
        do
        {
            var settledNormally = false;
            try
            {
                if (!_exiting) await RefreshOnceAsync();
                settledNormally = true;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                HandleOperationFailure(exception);
                settledNormally = true;
            }
            finally
            {
                // If the loop is leaving on a fatal failure, do not admit work it cannot run.
                if (!settledNormally) _scheduler.Exit();
                followUp = _scheduler.Complete();
            }
        }
        while (followUp);
        if (!_exiting) TryRefreshView();
    }

    private async Task RefreshOnceAsync()
    {
        _state = _state with { LastAttemptAt = DateTimeOffset.Now };
        TryRefreshView();
        if (_exiting) return;

        var snapshot = _demo ? Program.DemoSnapshot() : await TryReadSnapshotAsync();
        if (snapshot is null || _exiting) return;
        _state = _state with { Snapshot = snapshot, RefreshFailed = false };
        _timer.Interval = TimeSpan.FromSeconds(_monitor?.IsLoading == true ? 1 : 10);
    }

    private Task<DailySnapshot> ReadFromMonitorAsync(CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            long before = GC.GetTotalAllocatedBytes();
            var reading = await _monitor!.ReadLiveSnapshotAsync(cancellationToken).ConfigureAwait(false);
            // An unusually large projection leaves hundreds of MiB committed even
            // after the monitor releases its expanded pages. Return that space
            // before sleeping in the tray. Never collect on ordinary idle polls.
            const long largeRead = 64L * 1024 * 1024;
            if (!cancellationToken.IsCancellationRequested && GC.GetTotalAllocatedBytes() - before >= largeRead
                && GC.GetGCMemoryInfo().TotalCommittedBytes >= largeRead)
            {
                await Task.Yield(); // leave the I/O completion and projection stack
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }
            return reading;
        }, cancellationToken);

    private async Task<DailySnapshot?> TryReadSnapshotAsync()
    {
        var cancellationToken = _lifetime.Token;
        try { return await _readSnapshot(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (!_exiting) _state = _state with { RefreshFailed = true };
        }
        return null;
    }

    private void TryRefreshView()
    {
        if (_disposed) return;
        _state = _state with { IsPaused = _scheduler.IsPaused, IsBusy = _scheduler.IsBusy, IsExiting = _exiting };
        try
        {
            var now = DateTimeOffset.Now;
            if (_renderState is not null) _renderState(_state, now, TimeZoneInfo.Local);
            else _window?.SetState(_state, now, TimeZoneInfo.Local);
            UpdateTrayText(_state.Project(now, TimeZoneInfo.Local));
            _analysis?.Update(_state, now, TimeZoneInfo.Local);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            HandleOperationFailure(exception);
        }
    }

    private void UpdateTrayText(DailyPresentationProjection view)
    {
        var total = DailyFormatting.Tokens(DailyFormatting.TotalTokens(view.Snapshot?.InputTokens, view.Snapshot?.OutputTokens));
        var label = view.IsStale && view.Snapshot is { } old
            ? _strings.Format("TraySnapshot", old.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), total)
            : _strings.Format("TrayTotal", total);
        var speed = view.Snapshot?.AverageTps is { } tps && double.IsFinite(tps) ? FormattableString.Invariant($"≈{tps:0.0} t/s") : "—";
        var activity = DailyPresentationFormatting.Activity(view, _strings, _demo);
        var quality = DailyPresentationFormatting.Quality(view, _strings);
        var text = $"{_strings["Title"]} · {label} · {speed} · {activity} {quality}";
        _tray.Text = text.Length <= 127 ? text : text[..126] + "…";
    }

    public void RequestShow()
    {
        if (_exiting || _app.Dispatcher.HasShutdownStarted) return;
        // A second launch can follow a monitor or DPI change since the last tray click.
        _app.Dispatcher.BeginInvoke(new Action(() => ShowPopup(null)));
    }

    public void RequestAnalysis()
    {
        if (_exiting || _app.Dispatcher.HasShutdownStarted) return;
        _app.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_exiting) return;
            if (_analysis is null)
            {
                PrepareTrayRendering();
                var rules = _settingsStore is null || _demo || Standalone
                    ? null : new ProjectMappings(_settingsStore.DirectoryPath);
                var panel = new AnalysisWindow(_home, _settings, rules, _demo);
                panel.RefreshRequested += BeginRefresh;
                panel.Closed += (_, _) =>
                {
                    panel.RefreshRequested -= BeginRefresh;
                    _analysis = null;
                };
                _analysis = panel;
            }
            var current = _analysis;
            current.Update(_state, DateTimeOffset.Now, TimeZoneInfo.Local);
            if (current.WindowState == WindowState.Minimized) current.WindowState = WindowState.Normal;
            if (!current.IsVisible) current.Show();
            current.Activate();
        }));
    }

    public void HandleOperationFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (_exiting || _disposed || _reportingOperationFailure) return;
        _reportingOperationFailure = true;
        try
        {
            _tray.ShowBalloonTip(2000, _strings["Title"], _strings["OperationFailed"], Forms.ToolTipIcon.Info);
        }
        catch (Exception reportError) when (reportError is not OutOfMemoryException)
        {
            // A failed notification must not cause another notification or redraw.
        }
        finally { _reportingOperationFailure = false; }
    }

    private void ChangeSettings(PanelSettings settings)
    {
        var result = _settingsStore?.Save(settings) ?? new PanelSettingsResult(settings);
        _settings = result.Settings; _strings = new(_settings.Language);
        _state = _state with { Issues = result.Issue is { } issue ? [new DailyIssue(issue.Code)] : [] };
        _window?.Configure(_settings);
        _analysis?.Configure(_settings);
        var keys = new[] { "Open", "Copy", "Refresh", _scheduler.IsPaused ? "Resume" : "Pause", "Folder", "Analysis" };
        for (var i = 0; i < keys.Length; i++) _menu.Items[i].Text = _strings[keys[i]];
        _menu.Items[^1].Text = _strings["Exit"];
        RefreshStartup();
        StyleMenu(); TryRefreshView();
    }

    private void StyleMenu()
    {
        var dark = DailyTheme.IsDark(_settings.Theme);
        var background = dark ? Color.FromArgb(40,40,40) : Color.White;
        var foreground = dark ? Color.FromArgb(223,223,223) : Color.FromArgb(26,28,31);
        _menu.BackColor=background; _menu.ForeColor=foreground;
        _menu.Renderer = new Forms.ToolStripProfessionalRenderer(new MenuColors(dark));
        foreach (Forms.ToolStripItem item in _menu.Items) { item.BackColor=background; item.ForeColor=foreground; }
    }

    private void SystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs args)
    {
        if (!_disposed && !_app.Dispatcher.HasShutdownStarted)
            _app.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed) return;
                StyleMenu();
                _analysis?.Configure(_settings);
            }));
    }

    private sealed class MenuColors(bool dark) : Forms.ProfessionalColorTable
    {
        private Color Surface => dark ? Color.FromArgb(40,40,40) : Color.White;
        private Color Border => dark ? Color.FromArgb(65,65,65) : Color.FromArgb(223,223,223);
        public override Color ToolStripDropDownBackground => Surface;
        public override Color ImageMarginGradientBegin => Surface;
        public override Color ImageMarginGradientMiddle => Surface;
        public override Color ImageMarginGradientEnd => Surface;
        public override Color MenuItemSelected => dark ? Color.FromArgb(65,65,65) : Color.FromArgb(237,237,237);
        public override Color MenuItemBorder => Border;
        public override Color MenuBorder => Border;
        public override Color SeparatorDark => Border;
    }

    private static long TimestampMs => (long)(Stopwatch.GetTimestamp() * (1000d / Stopwatch.Frequency));

    private void TogglePopup()
    {
        if (_exiting) return;
        if (_popupInteraction.ShouldOpen(_window?.IsVisible == true, TimestampMs)) ShowFromTray();
        else _window?.Hide();
    }

    private void ShowFromTray() => ShowPopup(_lastTrayPressAnchor);

    private void ShowPopup(TrayPopupAnchor? trayPress)
    {
        if (_exiting) return;
        var window = EnsureWindow();
        RefreshStartup();
        TryRefreshView();
        _openingPopup = true;
        try
        {
            // A context-menu action runs after the cursor has left the icon. Keep
            // the actual tray press location for placement and toggle suppression.
            var anchor = trayPress ?? _captureAnchor();
            _lastPopupAnchor = anchor;
            var scale = anchor.Dpi / 96d;
            var maximumWidth = Math.Max(1, anchor.WorkingArea.Width / scale - 16);
            var maximumHeight = Math.Max(1, anchor.WorkingArea.Height / scale - 16);
            window.MinWidth = Math.Min(360, maximumWidth);
            window.MinHeight = Math.Min(360, maximumHeight);
            window.MaxHeight = maximumHeight;
            window.Width = Math.Min(460, maximumWidth);
            window.Height = Math.Min(640, maximumHeight);
            window.WindowState = WindowState.Normal;
            window.Opacity = 0;
            window.Show();
            window.UpdateLayout();
            var bounds = TrayPopupGeometry.Place(anchor.Cursor, anchor.WorkingArea,
                TrayPopupGeometry.ScaleFromDip(window.Width, window.Height, anchor.Dpi));
            TrayPopupPlacement.MoveWindow(new WindowInteropHelper(window).Handle, bounds);
            window.UpdateLayout();
            window.Opacity = 1;
            window.Activate();
        }
        finally
        {
            window.Opacity = 1;
            // The tray/context-menu mouse message must finish returning focus before
            // normal outside-click dismissal resumes.
            _app.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => _openingPopup = false));
        }
    }

    private void HideWhenDeactivated()
    {
        if (_exiting || _openingPopup || _window?.IsVisible != true) return;
        var cursor = Forms.Cursor.Position;
        var nearTray = _lastPopupAnchor is { } anchor
            && Math.Abs(cursor.X - anchor.Cursor.X) <= 24 * anchor.Dpi / 96d
            && Math.Abs(cursor.Y - anchor.Cursor.Y) <= 24 * anchor.Dpi / 96d;
        _popupInteraction.Dismissed(nearTray && (Forms.Control.MouseButtons & Forms.MouseButtons.Left) != 0, TimestampMs);
        _window.Hide();
    }

    private void Copy()
    {
        if (_exiting) return;
        if (EnsureWindow().CopyStatsAndGetView() is { } view)
            UpdateTrayText(view);
    }

    private void OpenFolder()
    {
        if (_demo) { _tray.ShowBalloonTip(1500, _strings["Title"], _strings["DemoFolder"], Forms.ToolTipIcon.Info); return; }
        var target = Path.Combine(_home, "sessions");
        if (!Directory.Exists(target)) target = _home;
        if (!Directory.Exists(target)) { _tray.ShowBalloonTip(1500, _strings["Title"], _strings["FolderMissing"], Forms.ToolTipIcon.Info); return; }
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception exception) when (exception is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        { _tray.ShowBalloonTip(1500, _strings["Title"], _strings["FolderFailed"], Forms.ToolTipIcon.Info); }
    }

    private void HideOnClose(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        e.Cancel = true;
        if (!Standalone) _window?.Hide();
        // Return from Closing before requesting Close again, even when idle.
        else _app.Dispatcher.BeginInvoke(new Action(async () => await ExitAsync()));
    }

    private async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        _scheduler.Exit();
        _timer.Stop();
        try { _lifetime.Cancel(); }
        catch (AggregateException) { /* Cancellation still reaches the token if a callback fails. */ }
        try { _tray.Visible = false; }
        catch (Exception exception) when (exception is not OutOfMemoryException) { HandleOperationFailure(exception); }
        try { TryRefreshView(); }
        finally
        {
            try { await _refresh; }
            catch (Exception exception) when (exception is not OutOfMemoryException) { HandleOperationFailure(exception); }
            finally
            {
                try { _analysis?.Close(); _window?.Close(); }
                finally { _shutdown(); }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _exiting = true;
        _scheduler.Exit();
        SystemEvents.UserPreferenceChanged -= SystemPreferenceChanged;
        if (_window is not null)
        {
            _window.SettingsChanged -= ChangeSettings;
            _window.StartupToggleRequested -= ToggleStartup;
            _window.PauseToggleRequested -= TogglePause;
            _window.RefreshRequested -= BeginRefresh;
            _window.AnalysisRequested -= RequestAnalysis;
            _window.FolderRequested -= OpenFolder;
            _window.Closing -= HideOnClose;
        }
        _analysis?.Close();
        _timer.Stop();
        _lifetime.Cancel();
        _tray.Visible = false;
        _tray.Dispose();
        _menu.Dispose();
        _icon.Dispose();
        _monitor?.Dispose();
        _lifetime.Dispose();
    }

    private static Icon CreateIcon()
    {
        using var stream = typeof(DailyController).Assembly.GetManifestResourceStream("CodexDaily.ico")
            ?? throw new InvalidOperationException("Missing CodexDaily icon.");
        using var icon = new Icon(stream, Forms.SystemInformation.SmallIconSize);
        return (Icon)icon.Clone();
    }
}
