using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CodexUsage.Daily;

namespace CodexUsage.DailyPanel;

// One resizable window per controller. It observes the *same* snapshot as the tray.
// No separate rollout scan, polling timer or persisted activity database.
internal sealed partial class AnalysisWindow : Window
{
    private enum Period { Today, Yesterday, Week, Month, Day }

    private readonly string? _home;
    private readonly ProjectMappings? _mappings;
    private readonly bool _demo;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DockPanel _frame = new();
    private readonly StackPanel _top = new(), _body = new();
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        CanContentScroll = false
    };
    private readonly TextBlock _status = Text("", 12, "Secondary", id: "AnalysisStatus");
    private readonly TextBlock _footnote = Text("", 12, "Secondary", id: "AnalysisNote", wrap: true);
    private readonly TextBlock _counts = Text("", 12, "Secondary");
    private readonly StackPanel _rows = new();
    private IReadOnlyDictionary<string, string> _names = new Dictionary<string, string>();
    private IReadOnlyList<ProjectRule> _rules = [];
    private PanelSettings _settings;
    private DailyStrings _strings;
    private DailyPresentationProjection? _view;
    private Period _period = Period.Month;
    private DateOnly _picked;
    private UsageScope _scope;
    private UsageDimension _dimension = UsageDimension.Conversation;
    private UsageMetric _metric;
    private UsageDimension _subDimension;
    private UsageRank? _detail;
    private bool _showDays, _private, _readingNames, _rulesError, _narrow;
    private DateTime _lastNames = DateTime.MinValue;
    private string _query = "";
    private bool _closed;
    private TextBox? _search;
    internal event Action? RefreshRequested;
    internal AnalysisWindow(string? home, PanelSettings settings, ProjectMappings? mappings, bool demo = false)
    {
        _settings = settings;
        _strings = new(settings.Language);
        _demo = demo;
        _home = demo ? null : home;
        _mappings = demo ? null : mappings;
        if (_mappings is not null)
        {
            var restored = _mappings.Read();
            _rulesError = restored is null;
            _rules = restored ?? [];
        }
        var area = SystemParameters.WorkArea;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        MinWidth = Math.Min(660, area.Width); MinHeight = Math.Min(460, area.Height);
        Width = Math.Clamp(area.Width - 56, MinWidth, 1040);
        Height = Math.Clamp(area.Height - 48, MinHeight, 824);
        _narrow = Width < 840;
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
        FontSize = 14; SnapsToDevicePixels = true; UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "Panel.Surface");
        _frame.SetResourceReference(Panel.BackgroundProperty, "Panel.Surface");
        SetResourceReference(ForegroundProperty, "Panel.Text");
        _top.Margin = new Thickness(24, 18, 24, 14);
        DockPanel.SetDock(_top, Dock.Top); _frame.Children.Add(_top);
        _footnote.Margin = new Thickness(24, 10, 24, 14);
        DockPanel.SetDock(_footnote, Dock.Bottom); _frame.Children.Add(_footnote);
        _body.Margin = new Thickness(24, 0, 24, 0);
        _scroll.Content = _body; _frame.Children.Add(_scroll);
        Identify(_scroll, "AnalysisScroll");
        Content = _frame;
        SizeChanged += (_, _) =>
        {
            if (_narrow == (ActualWidth < 840)) return;
            _narrow = ActualWidth < 840;
            if (_narrow && _metric == UsageMetric.Requests) _metric = UsageMetric.Total;
            Draw();
        };
        Loaded += (_, _) => LoadNames();
        Closed += (_, _) => { _closed = true; _lifetime.Cancel(); _lifetime.Dispose(); };
        Configure(settings);
    }

    internal void Configure(PanelSettings settings)
    {
        _settings = settings; _strings = new(settings.Language);
        Title = "CodexDaily · " + _strings["Analysis"];
        DailyTheme.Apply(this, settings.Theme);
        Draw();
    }

    private async void LoadNames()
    {
        if (_home is null || _private || _closed || _readingNames || DateTime.UtcNow - _lastNames < TimeSpan.FromSeconds(25)) return;
        _readingNames = true;
        try
        {
            var token = _lifetime.Token;
            var result = await System.Threading.Tasks.Task.Run(() => ConversationIndex.ReadAsync(_home, token), token);
            if (_closed || _private) return;
            var firstRead = _lastNames == DateTime.MinValue;
            _lastNames = DateTime.UtcNow;
            if (!firstRead && result.Count == _names.Count && result.All(x => _names.TryGetValue(x.Key, out var prior) && prior == x.Value)) return;
            _names = result; Draw();
        }
        catch (OperationCanceledException) { }
        finally { _readingNames = false; }
    }

    internal void Update(DailyPresentationState state, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (_closed) return;
        var prior = _view;
        _view = state.Project(now, zone);
        var data = _view.Snapshot;
        var when = data is null ? "" : TimeZoneInfo.ConvertTime(data.UpdatedAt, zone).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        var stateLabel = _view.IsStale ? T("保留快照", "Saved snapshot") :
            state.IsPaused ? _strings["Paused"] : state.IsBusy ? _strings["Refreshing"] : T("已更新", "Updated");
        _status.Text = (_demo ? _strings["Demo"] + "  ·  " : "") + stateLabel
            + (data is null ? "" : $"  {data.Day:yyyy-MM-dd}  {when}");
        if (!ReferenceEquals(prior?.Snapshot?.Analysis, data?.Analysis) || prior?.IsStale != _view.IsStale
            || prior?.State.RefreshFailed != state.RefreshFailed || data?.Analysis is null) Draw();
        if (IsVisible) LoadNames();
    }

    private (DateOnly First, DateOnly Last) Range(UsageAnalysis analysis)
    {
        var end = analysis.Days[^1].Day;
        return _period switch
        {
            Period.Today => (end, end),
            Period.Yesterday => (end.AddDays(-1), end.AddDays(-1)),
            Period.Week => (end.AddDays(-6), end),
            Period.Day when _picked >= analysis.Days[0].Day && _picked <= end => (_picked, _picked),
            _ => (new DateOnly(end.Year, end.Month, 1), end)
        };
    }

    private void ResetSelection()
    {
        _detail = null; _showDays = false; _query = "";
        _scroll.ScrollToTop();
    }

    private void Draw()
    {
        if (_closed) return;
        var focused = Keyboard.FocusedElement as FrameworkElement;
        var focusName = focused is not null && focused.IsDescendantOf(this) ?
            AutomationProperties.GetAutomationId(focused) : null;
        int caret = _search?.CaretIndex ?? 0;
        _search = null;
        if (_status.Parent is Panel statusParent) statusParent.Children.Remove(_status);
        if (_counts.Parent is Panel countParent) countParent.Children.Remove(_counts);
        _top.Children.Clear();
        _body.Children.Clear();
        _rows.Children.Clear();
        _footnote.Text = "";
        Header();
        if (_view?.Snapshot?.Analysis is not { Days.Count: > 0 } data)
        {
            var ready = _view is { State.IsBusy: false };
            var hint = ready ? _strings["NoLogsHint"] : T("正在读取本机用量…", "Reading local usage…");
            if (_view?.State.RefreshFailed == true) hint = _strings["RetryHint"];
            var empty = Text(hint, 16, "Secondary", wrap: true);
            empty.Margin = new Thickness(12, 40, 12, 40); empty.HorizontalAlignment = HorizontalAlignment.Center;
            _body.Children.Add(Surface(empty)); return;
        }
        if (_period == Period.Day && (_picked < data.Days[0].Day || _picked > data.Days[^1].Day))
        { _period = Period.Month; ResetSelection(); }
        var (first, last) = Range(data);
        var all = data.Report(first, last);
        var report = _scope == UsageScope.Combined ? all : data.Report(first, last, _scope);
        var days = data.Days.Where(x => x.Day >= first && x.Day <= last).ToArray();
        PeriodRow(first, last, days.Count(x => x.Combined.Requests > 0), days.Length);
        Overview(all);
        CacheSummary(report.Combined);
        if (_showDays) DailyRows(data);
        else Board(report);
        var notes = new List<string>();
        if (_view.IsStale) notes.Add(T("显示保留快照，请核对日期。", "Showing a retained snapshot. Check the date."));
        if (_rulesError) notes.Add(T("项目规则无法读取，暂按目录分组。", "Project rules unavailable. Grouped by directory."));
        if (data.HasGaps || DailyPresentationFormatting.TokenWarning(_view))
            notes.Add(T("部分记录无法核验，显示可确认小计。", "Some records are unverified. Showing verifiable subtotals."));
        if (report.UnlinkedRequests > 0)
            notes.Add(T($"{report.UnlinkedRequests:N0} 笔未关联父对话。", $"{report.UnlinkedRequests:N0} requests lack a parent."));
        var selected = _detail?.Report ?? report;
        if (!_showDays && selected.InferredModelRequests > 0 && (_dimension == UsageDimension.Model || _detail is not null && _subDimension == UsageDimension.Model))
            notes.Add(T($"{selected.InferredModelRequests:N0} 笔按回合配置推断模型。", $"Model inferred from context for {selected.InferredModelRequests:N0} requests."));
        if (!_showDays && selected.FallbackDirectoryRequests > 0 && (_dimension == UsageDimension.Project || _detail is not null && _subDimension == UsageDimension.Project))
            notes.Add(T($"{selected.FallbackDirectoryRequests:N0} 笔使用会话初始目录。", $"Initial folder used for {selected.FallbackDirectoryRequests:N0} requests."));
        if (notes.Count == 0)
            notes.Add(data.LegacyCoverageUnknown ?
                T("仅统计本机可核验请求。旧格式快照未另计，可能存在遗漏。", "Local requests only. Older snapshots may contain unverified usage.") :
                T("仅统计本机可核验请求。无记录的日期显示为“—”。", "Verifiable local requests only. A dash means no records."));
        _footnote.Text = string.Join("  ", notes);
        _footnote.SetResourceReference(TextBlock.ForegroundProperty, _view.IsStale || _rulesError || data.HasGaps ?
            "Panel.Warning" : "Panel.Secondary");
        if (!string.IsNullOrEmpty(focusName) && IsActive)
        {
            var target = FindFocus(_frame, focusName);
            if (target != null) target.Focus();
            if (target is TextBox field) field.CaretIndex = Math.Min(caret, field.Text.Length);
        }
    }

    private static UIElement? FindFocus(DependencyObject node, string id)
    {
        if (node is UIElement e && AutomationProperties.GetAutomationId(node) == id) return e;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (FindFocus(VisualTreeHelper.GetChild(node, i), id) is { } child) return child;
        return null;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.IsRepeat) return;
        if (e.Key == Key.Escape)
        {
            if (_detail is not null || _showDays) { _detail = null; _showDays = false; Draw(); }
            else Close();
            e.Handled = true;
        }
        else if (e.Key == Key.F5) { RefreshRequested?.Invoke(); e.Handled = true; }
    }
}
