using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CodexUsage.Daily;
using Microsoft.Win32;

namespace CodexUsage.DailyPanel;

public sealed partial class DailyWindow : Window
{
    private readonly List<Action<DailyStrings>> _localized = new();
    private readonly TextBlock _logDetails = Label("", 12);
    private Expander _diagnostics = null!;
    private readonly TextBlock _quality = Label("", 12), _activity = Label("", 12), _day = Label("", 14), _zone = Label("", 12);
    private readonly TextBlock _total = Label("—", 32, true), _input = Label("—", 22, true), _output = Label("—", 22, true);
    private readonly TextBlock _totalExact = Label("", 12), _inputExact = Label("", 12), _outputExact = Label("", 12);
    private readonly TextBlock _requestCoverage = Label("", 12);
    private readonly TextBlock _roleSplit = Label("", 13, true), _totalLabel = Label("", 12);
    private readonly TextBlock _scopeText = Label("", 12), _changeScope = Label("", 12);
    internal event Action? AnalysisRequested;
    private readonly TextBlock _tps = Label("—", 22, true), _workTime = Label("—", 22, true);
    private readonly TextBlock _workTimeLabel = Label("", 12);
    private readonly TextBlock _weekly = Label("", 16, true), _weeklyObserved = Label("", 12), _weeklyReset = Label("", 12);
    private readonly TextBlock _cache = Label("", 14), _reasoning = Label("", 14), _uncached = Label("", 14), _processing = Label("", 14);
    private readonly TextBlock _counts = Label("", 12), _timing = Label("", 12), _note = Label("", 12), _updated = Label("", 11);
    private readonly TextBlock _copyLabel = Label("", 14, true);
    private readonly Button _copyButton, _refreshButton;
    private readonly Button _markButton, _resetMarkButton, _clearMarkButton;
    private readonly StackPanel _changePanel = new();
    private readonly TextBlock _changeRange = Label("", 12), _changeTotal = Label("", 19, true);
    private readonly TextBlock _changeInput = Label("", 13), _changeOutput = Label("", 13), _changeNote = Label("", 12);
    private UsageMark? _mark;
    private UsageChange? _change;
    private readonly ComboBox _themeChoice = new(), _languageChoice = new();
    private readonly DispatcherTimer _copyFeedbackTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Button _pauseButton;
    private readonly FrameworkElement _pauseIcon = PanelIcons.Glyph(PanelIcons.Pause, 16);
    private readonly FrameworkElement _resumeIcon = PanelIcons.Glyph(PanelIcons.Resume, 16);
    private readonly TextBlock _pauseLabel = Label("", 13, true), _hint = Label("", 12);
    private readonly TextBlock _tpsUnit = Label("tok/s", 13);
    private readonly ProgressBar _weeklyRemaining = new() { Maximum = 100 };
    private readonly Func<DateTimeOffset> _getCurrentTime;
    private readonly Action<string> _writeClipboard;
    private DailyPresentationState _state = new();
    private PanelSettings _settings = new();
    private DailyStrings _strings = new(LanguagePreference.System);
    private DateTimeOffset _now = DateTimeOffset.Now;
    private TimeZoneInfo _zoneInfo = TimeZoneInfo.Local;
    private bool _demo, _updatingPreferences, _closed;

    public event Action? RefreshRequested;
    public event Action? PauseToggleRequested;
    public event Action? FolderRequested;
    public event Action? ExitRequested;
    public event Action<PanelSettings>? SettingsChanged;
    public string CopyText => FormatCopy(_state.Project(_now, _zoneInfo));
    public PanelSettings Settings => _settings;

    internal bool Standalone { get; }
    public DailyWindow() : this(false) { }
    internal DailyWindow(bool standalone) : this(() => DateTimeOffset.Now, Clipboard.SetText, standalone) { }

    internal DailyWindow(Func<DateTimeOffset> getCurrentTime, Action<string> writeClipboard, bool standalone = false)
    {
        Standalone = standalone;
        _getCurrentTime = getCurrentTime;
        _writeClipboard = writeClipboard;
        Width = 460; Height = 640; MinWidth = 300; MinHeight = 280;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
        Background = Brushes.Transparent; FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"); FontSize = 14;
        UseLayoutRounding = true; SnapsToDevicePixels = true; ShowInTaskbar = false; Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (standalone)
        {
            ShowInTaskbar = true;
            Topmost = false;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var work = SystemParameters.WorkArea;
            Width = Math.Clamp(work.Width - 16, MinWidth, 460);
            Height = Math.Clamp(work.Height - 16, MinHeight, 900);
        }
        SetResourceReference(ForegroundProperty, "Panel.Text");
        DailyTheme.Apply(this, _settings.Theme);
        var pauseIcons = new Grid();
        pauseIcons.Children.Add(_pauseIcon);
        pauseIcons.Children.Add(_resumeIcon);
        _pauseButton = ActionButton(WithIcon(pauseIcons, _pauseLabel), "Pause", "TogglePause");
        _pauseButton.Click += (_, _) => { if (!_state.IsExiting) PauseToggleRequested?.Invoke(); };
        _copyButton = ActionButton(WithIcon(PanelIcons.Glyph(PanelIcons.Copy), _copyLabel), "CopyAccessible", "CopyStats");
        _copyButton.Click += (_, _) => CopyStats();
        AutomationProperties.SetAcceleratorKey(_copyButton, "Ctrl+C");
        _refreshButton = ActionButton(PanelIcons.Glyph(PanelIcons.Refresh), "Refresh", "RefreshStats");
        _refreshButton.Click += (_, _) => { if (!_state.IsExiting) RefreshRequested?.Invoke(); };
        AutomationProperties.SetAcceleratorKey(_refreshButton, "F5");
        _markButton = MarkButton("MarkUsage");
        _resetMarkButton = MarkButton("ResetUsageMark");
        _clearMarkButton = MarkButton("ClearUsageMark", clear: true);
        Content = BuildLayout();
        _themeChoice.SelectionChanged += PreferencesSelected; _languageChoice.SelectionChanged += PreferencesSelected;
        _copyFeedbackTimer.Tick += (_, _) => { _copyFeedbackTimer.Stop(); _copyLabel.Text = _strings["Copy"]; };
        SystemEvents.UserPreferenceChanged += SystemPreferenceChanged;
        Closed += (_, _) => { _closed = true; _copyFeedbackTimer.Stop(); SystemEvents.UserPreferenceChanged -= SystemPreferenceChanged; };
        Configure(_settings);
    }

    public void Configure(PanelSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings; _strings = new(settings.Language);
        DailyTheme.Apply(this, settings.Theme); Title = _strings["Title"];
        foreach (var localize in _localized) localize(_strings);
        _updatingPreferences = true;
        try
        {
            foreach (ComboBoxItem item in _themeChoice.Items) item.Content = _strings[((ThemePreference)item.Tag).ToString()];
            foreach (ComboBoxItem item in _languageChoice.Items) item.Content = _strings[(LanguagePreference)item.Tag switch { LanguagePreference.ZhCN => "Chinese", LanguagePreference.EnUS => "English", _ => "System" }];
            _themeChoice.SelectedIndex = (int)settings.Theme; _languageChoice.SelectedIndex = (int)settings.Language;
        }
        finally { _updatingPreferences = false; }
        _copyLabel.Text = _strings["Copy"]; RenderState();
    }
    public void Update(DailySnapshot snapshot, bool demo = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot); _demo = demo;
        SetState(_state with { Snapshot = snapshot, RefreshFailed = false }, DateTimeOffset.Now, TimeZoneInfo.Local);
    }
    public void SetState(DailyPresentationState state, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(state); ArgumentNullException.ThrowIfNull(zone);
        _state = state; _now = now; _zoneInfo = zone; RenderState();
    }
    public void SetBusy(bool busy) => SetState(_state with { IsBusy = busy }, DateTimeOffset.Now, _zoneInfo);
    public void SetDemo(bool demo) { _demo = demo; RenderState(); }

    private DailyPresentationProjection RenderState()
    {
        var view = _state.Project(_now, _zoneInfo); var value = view.Snapshot;
        var day = value?.Day ?? view.CurrentDay;
        _day.Text = (day == view.CurrentDay ? _strings["Today"] + " · " : "") + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _zone.Text = DailyPresentationFormatting.Zone(day, _zoneInfo, _strings);
        _quality.Text = DailyPresentationFormatting.Quality(view, _strings);
        _activity.Text = DailyPresentationFormatting.Activity(view, _strings, _demo);
        ((UIElement)_activity.Parent).Visibility = _activity.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RenderActions(view);
        bool combined = value?.IsCombined == true;
        _totalLabel.Text = _strings[combined ? "Combined" : "Total"];
        _scopeText.Text = _strings[combined ? "CombinedScope" : "Scope"];
        _changeScope.Text = _strings[combined ? "MarkedCombinedScope" : "UsageScope"];
        var role = value?.Analysis?.Days[^1];
        _roleSplit.Visibility = role is null ? Visibility.Collapsed : Visibility.Visible;
        _roleSplit.Text = role is null ? "" : _strings.Format("Split", DailyFormatting.Tokens(role.Main.Total),
            DailyFormatting.Tokens(role.Agents.Total));
        _roleSplit.ToolTip = role is null ? null : _strings.Format("Split",
            DailyPresentationFormatting.Exact(role.Main.Total, _strings), DailyPresentationFormatting.Exact(role.Agents.Total, _strings));
        Tokens(_total, _totalExact, DailyFormatting.TotalTokens(value?.InputTokens, value?.OutputTokens));
        _requestCoverage.Text = DailyPresentationFormatting.RequestCoverage(value, _strings);
        _requestCoverage.Visibility = _requestCoverage.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RenderUsageChange(view);
        RenderTrends(view);
        Tokens(_input, _inputExact, value?.InputTokens); Tokens(_output, _outputExact, value?.OutputTokens);
        _tps.Text = DailyFormatting.Tps(value?.AverageTps);
        _tpsUnit.Visibility = _tps.Text == "—" ? Visibility.Collapsed : Visibility.Visible;
        _workTimeLabel.Text = _strings[DailyPresentationFormatting.WorkTimeKey(view)];
        _workTime.Text = DailyFormatting.Duration(value?.ActiveSeconds);
        _workTime.ToolTip = DailyPresentationFormatting.Seconds(value?.ActiveSeconds, _strings)
            + Environment.NewLine + _strings["WorkTimeHint"];
        AutomationProperties.SetName(_workTime, _workTimeLabel.Text + " · " + _workTime.Text);
        AutomationProperties.SetHelpText(_workTime, _strings["WorkTimeHint"]);
        _processing.Text = DailyFormatting.Duration(value?.ProcessingSeconds);
        _processing.ToolTip = DailyPresentationFormatting.Seconds(value?.ProcessingSeconds, _strings);
        _cache.Text = DailyFormatting.CacheRate(value?.InputTokens, value?.CachedInputTokens);
        _reasoning.Text = DailyPresentationFormatting.Exact(value?.ReasoningTokens, _strings);
        _uncached.Text = DailyPresentationFormatting.Exact(DailyFormatting.Uncached(value?.InputTokens, value?.CachedInputTokens), _strings);
        var chats = DailyPresentationFormatting.Exact(value?.ChatCount, _strings);
        var turns = DailyPresentationFormatting.Exact(value?.TurnCount, _strings);
        var activeTurns = DailyPresentationFormatting.Exact(view.DisplayActiveTurns, _strings);
        _counts.Text = $"{_strings["Chats"]}: {chats} · {_strings["Turns"]}: {turns} · {_strings["ActiveTurns"]}: {activeTurns}";
        _timing.Text = value is null
            ? _strings.Format("CoverageUnavailable", _strings["Unavailable"])
            : _strings.Format("Coverage", value.TimedTurnCount, value.ExcludedTimingTurnCount);
        RenderWeekly(view);
        _note.Text = DailyPresentationFormatting.Reasons(view, _strings, details: false);
        _note.Visibility = _note.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _note.SetResourceReference(TextBlock.ForegroundProperty, "Panel.Warning");
        _logDetails.Text = DailyPresentationFormatting.Reasons(view, _strings, details: true);
        _diagnostics.Visibility = _logDetails.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var label = _strings[view.Issues.Any(i => i.Code == DailyIssueCodes.LegacyCoverageUnknown)
            && !DailyPresentationFormatting.TokenWarning(view) ? "LogLegacy" : "LogDetails"];
        _diagnostics.Header = label;
        AutomationProperties.SetName(_diagnostics, label);
        _updated.Text = value is null ? _strings["NotUpdated"] : _strings.Format("Updated", DailyPresentationFormatting.Stamp(value.UpdatedAt, _zoneInfo));
        return view;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _themeChoice.IsDropDownOpen || _languageChoice.IsDropDownOpen || _state.IsExiting) return;
        var modifiers = Keyboard.Modifiers;
        if (e.Key == Key.Escape && modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (!e.IsRepeat) Close();
        }
        else if (e.Key == Key.F5 && modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (!e.IsRepeat) RefreshRequested?.Invoke();
        }
        else if (e.Key == Key.C && modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (!e.IsRepeat) CopyStats();
        }
    }

    private void RenderActions(DailyPresentationProjection view)
    {
        var paused = _state.IsPaused;
        _pauseIcon.Visibility = paused ? Visibility.Collapsed : Visibility.Visible;
        _resumeIcon.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
        _pauseLabel.Text = _strings[paused ? "ResumeShort" : "PauseShort"];
        var action = _strings[paused ? "Resume" : "Pause"];
        _pauseButton.ToolTip = action;
        AutomationProperties.SetName(_pauseButton, action);
        // Keep manual refresh available during a read. The controller coalesces repeated requests.
        _refreshButton.ToolTip = _strings[_state.IsBusy ? "RefreshPending" : "Refresh"] + " (F5)";
        _copyButton.ToolTip = _strings["CopyAccessible"] + " (Ctrl+C)";
        _pauseButton.IsEnabled = _refreshButton.IsEnabled = _copyButton.IsEnabled = !_state.IsExiting;

        var warning = view.IsStale || _state.RefreshFailed || DailyPresentationFormatting.TokenWarning(view);
        var known = view.Snapshot?.InputTokens is not null || view.Snapshot?.OutputTokens is not null;
        _quality.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Panel.Warning" : known ? "Panel.Good" : "Panel.Secondary");
        ((Border)_quality.Parent).SetResourceReference(Border.BackgroundProperty,
            warning ? "Panel.Caution" : known ? "Panel.Success" : "Panel.Elevated");
        _hint.Text = (_state.RefreshFailed || view.IsStale) ? _strings["RetryHint"]
            : !known && _state.IsBusy ? _strings["LoadingHint"]
            : !known ? _strings["NoLogsHint"]
            : warning ? _strings["PartialHint"]
            : paused ? _strings["PauseHint"] : "";
        _hint.Visibility = _hint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _hint.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Panel.Warning" : "Panel.Secondary");
    }

    private void RenderWeekly(DailyPresentationProjection view)
    {
        var valid = view.DisplayWeekly is { UsedPercent: >= 0 and <= 100 };
        _weeklyRemaining.Visibility = _weeklyObserved.Visibility = _weeklyReset.Visibility =
            valid ? Visibility.Visible : Visibility.Collapsed;
        if (valid && view.DisplayWeekly is { } weekly)
        {
            var remaining = 100 - weekly.UsedPercent;
            _weekly.Text = _strings.Format("Remaining", DailyFormatting.RemainingPercent(weekly.UsedPercent));
            _weekly.FontSize = 15;
            _weeklyRemaining.Value = remaining;
            var color = remaining < 15 ? "Panel.Warning" : "Panel.Accent";
            _weeklyRemaining.SetResourceReference(ForegroundProperty, color);
            _weekly.SetResourceReference(TextBlock.ForegroundProperty, color);
            _weeklyObserved.Text = _strings.Format("Observed", DailyPresentationFormatting.Stamp(weekly.ObservedAt, _zoneInfo));
            _weeklyReset.Text = _strings.Format("Reset", weekly.ResetsAt is { } at
                ? DailyPresentationFormatting.Stamp(at, _zoneInfo) : _strings["Unavailable"]);
        }
        else
        {
            _weekly.Text = DailyPresentationFormatting.WeeklyUnavailable(view, _strings);
            _weekly.FontSize = 12;
            _weekly.SetResourceReference(TextBlock.ForegroundProperty, "Panel.Secondary");
            _weeklyObserved.Text = _weeklyReset.Text = "";
            _weeklyRemaining.Value = 0;
        }
        AutomationProperties.SetName(_weeklyRemaining, _strings["Weekly"] + " · " + _weekly.Text);
    }

    private Button MarkButton(string key, bool clear = false)
    {
        var label = LocalLabel(key, 13, true);
        label.ClearValue(TextBlock.ForegroundProperty);
        var button = ActionButton(clear ? label : WithIcon(PanelIcons.Glyph(PanelIcons.Mark, 16), label), key, key);
        button.MinHeight = 30;
        if (clear) button.SetResourceReference(StyleProperty, "Panel.TextAction");
        else button.SetResourceReference(ForegroundProperty, "Panel.Accent");
        ToolTipService.SetShowOnDisabled(button, true);
        button.Click += (_, _) =>
        {
            if (_state.IsExiting) return;
            _now = _getCurrentTime();
            if (clear) _mark = null;
            else if (UsageMark.From(_state.Project(_now, _zoneInfo), _zoneInfo) is { } reading && reading.CanFollow(_mark))
                _mark = reading;
            RenderState();
            if (clear || _mark is null) return;
            // The result can start below the fold on a small monitor.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!_closed && _changeTotal.IsVisible) _changeTotal.BringIntoView();
            }));
        };
        return button;
    }

    private void BuildChangePanel()
    {
        SetId(_changePanel, "UsageChange");
        SetId(_changeRange, "UsageChangeRange"); SetId(_changeTotal, "UsageChangeTotal");
        SetId(_changeInput, "UsageChangeInput"); SetId(_changeOutput, "UsageChangeOutput");
        SetId(_changeNote, "UsageChangeNote");
        _changePanel.Children.Add(SeparatorLine());
        var heading = new WrapPanel();
        var title = LocalLabel("UsageChange", 13, true);
        title.Margin = new Thickness(0, 0, 12, 0);
        heading.Children.Add(title);
        heading.Children.Add(_changeRange);
        _changePanel.Children.Add(heading);
        _changeTotal.SetResourceReference(TextBlock.ForegroundProperty, "Panel.Accent");
        var parts = new WrapPanel { Margin = new Thickness(0, 3, 0, 3) };
        _changeTotal.Margin = new Thickness(0, 0, 14, 0);
        _changeInput.Margin = new Thickness(0, 0, 12, 0);
        parts.Children.Add(_changeTotal);
        parts.Children.Add(_changeInput);
        parts.Children.Add(_changeOutput);
        _changePanel.Children.Add(parts);
        _changeNote.SetResourceReference(TextBlock.ForegroundProperty, "Panel.Warning");
        _changePanel.Children.Add(_changeNote);
        SetId(_changeScope, "UsageScope");
        _changePanel.Children.Add(_changeScope);
    }

    private void RenderUsageChange(DailyPresentationProjection view)
    {
        var focused = FocusManager.GetFocusedElement(this) as Button;
        var hadKeyboardFocus = focused?.IsKeyboardFocusWithin == true;
        if (_mark?.Day != view.CurrentDay) _mark = null;
        var reading = UsageMark.From(view, _zoneInfo);
        _change = _mark?.Compare(reading, _zoneInfo, _strings);
        _markButton.Visibility = _mark is null ? Visibility.Visible : Visibility.Collapsed;
        _markButton.IsEnabled = reading is not null;
        _markButton.ToolTip = _strings[reading is null ? "MarkNeedsData" : "MarkHint"];
        _resetMarkButton.Visibility = _clearMarkButton.Visibility = _changePanel.Visibility =
            _mark is null ? Visibility.Collapsed : Visibility.Visible;
        _resetMarkButton.IsEnabled = reading?.CanFollow(_mark) == true;
        _clearMarkButton.IsEnabled = !_state.IsExiting;
        _changeRange.Text = _change?.Range ?? "";
        _changeTotal.Text = _change?.Total ?? "";
        _changeInput.Text = _change?.Input ?? "";
        _changeOutput.Text = _change?.Output ?? "";
        _changeNote.Text = _change?.Note ?? "";
        _changeNote.Visibility = _changeNote.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        // The mark and reset actions replace one another. Only relocate focus if
        // this update actually removed the user's current action from navigation.
        if (_state.IsExiting || focused is null || (focused.Visibility == Visibility.Visible && focused.IsEnabled)) return;
        if (focused != _markButton && focused != _resetMarkButton && focused != _clearMarkButton) return;
        var replacement = _mark is null ? _markButton : _resetMarkButton;
        if (!replacement.IsEnabled) replacement = _mark is null ? _refreshButton : _clearMarkButton;
        FocusManager.SetFocusedElement(this, replacement);
        if (hadKeyboardFocus && IsActive && !replacement.IsKeyboardFocusWithin) replacement.Focus();
    }

    private string FormatCopy(DailyPresentationProjection view)
    {
        var text = DailyPresentationFormatting.Copy(view, _strings, _zoneInfo, _demo);
        return _change is null ? text : text + Environment.NewLine + _change.CopyText(_strings, view.Snapshot?.IsCombined == true);
    }

    private void PreferencesSelected(object sender, SelectionChangedEventArgs args)
    {
        if (_updatingPreferences || _themeChoice.SelectedItem is not ComboBoxItem theme || _languageChoice.SelectedItem is not ComboBoxItem language) return;
        var settings = new PanelSettings(1, (ThemePreference)theme.Tag, (LanguagePreference)language.Tag);
        Configure(settings); SettingsChanged?.Invoke(settings);
    }
    private void SystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs args)
    {
        if (!_closed && !Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(() => { if (!_closed && _settings.Theme == ThemePreference.System) DailyTheme.Apply(this, _settings.Theme); }));
    }
    public void CopyStats() => CopyStatsAndGetView();

    internal DailyPresentationProjection? CopyStatsAndGetView()
    {
        if (_state.IsExiting) return null;
        // The copy action may occur between timer ticks or after midnight while paused.
        _now = _getCurrentTime();
        var view = RenderState();
        try
        {
            _writeClipboard(FormatCopy(view));
            _copyLabel.Text = _strings["Copied"];
        }
        catch (ExternalException) { _copyLabel.Text = _strings["CopyFailed"]; }
        _copyFeedbackTimer.Stop(); _copyFeedbackTimer.Start();
        return view;
    }
    private void Tokens(TextBlock compact, TextBlock exact, long? value)
    {
        compact.Text = DailyFormatting.Tokens(value); exact.Text = DailyPresentationFormatting.Exact(value, _strings);
        compact.ToolTip = exact.Text;
        exact.Visibility = compact.Text == "—" || compact.Text == exact.Text ? Visibility.Collapsed : Visibility.Visible;
    }
}
