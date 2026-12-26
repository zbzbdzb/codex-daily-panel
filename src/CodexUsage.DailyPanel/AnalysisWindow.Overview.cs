using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using CodexUsage.Daily;

namespace CodexUsage.DailyPanel;

internal sealed partial class AnalysisWindow
{
    private string ScopeName(UsageScope scope) =>
        _strings[scope == UsageScope.Main ? "MainUsage" : scope == UsageScope.Agents ? "AgentUsage" : "Combined"];

    private void Header()
    {
        var title = Row(PanelIcons.Brand(), Text(_strings["Analysis"], 21, strong: true));
        _status.Margin = new Thickness(16, 0, 0, 0);
        var privacy = Btn("ToggleNames", _private ? T("显示名称", "Show names") : T("隐藏名称", "Hide names"), () =>
        {
            _private = !_private;
            _query = "";
            if (_private) { _names = new System.Collections.Generic.Dictionary<string, string>(); _lastNames = DateTime.MinValue; }
            else LoadNames();
            Draw();
        });
        var refresh = Btn("RefreshAnalysis", PanelIcons.Glyph(PanelIcons.Refresh, 17), () => RefreshRequested?.Invoke(),
            _strings["Refresh"] + " (F5)");
        refresh.Margin = new Thickness(8, 0, 0, 0);
        var row = Ends(Ends(_status, title), Row(privacy, refresh));
        // Keep the title at the leading edge while the status can truncate.
        DockPanel.SetDock(title, Dock.Left);
        _top.Children.Add(row);
    }

    private void PeriodRow(DateOnly first, DateOnly last, int withRecords, int count)
    {
        var dates = new StackPanel { Orientation = Orientation.Horizontal };
        string day = first == last ? first.ToString("yyyy-MM-dd") : first.ToString("yyyy-MM-dd") + " – " + last.ToString("MM-dd");
        string[] labels = _view?.IsStale == true
            ? [T("当日", "That day"), T("前一日", "Prior day"), T("此前 7 天", "7 days"), T("当月", "That month")]
            : [_strings["Today"], T("昨天", "Yesterday"), _strings["PastWeek"], T("本月", "Month")];
        foreach (var period in new[] { Period.Today, Period.Yesterday, Period.Week, Period.Month })
        {
            var choice = Choice("Range" + period, labels[(int)period], _period == period, () =>
            {
                _period = period; ResetSelection(); Draw();
            });
            if (_narrow) choice.Padding = new Thickness(7, 3, 7, 3);
            dates.Children.Add(choice);
        }
        var interval = Text(day + (count <= 1 || _narrow ? "" : T($"    ·    {withRecords}/{count} 天有记录",
            $"    ·    {withRecords}/{count} days recorded")), 13, "Secondary", id: "AnalysisPeriod");
        var range = Surface(dates, padding: 3);
        var row = Ends(interval, range);
        DockPanel.SetDock(range, Dock.Left);
        interval.Margin = new Thickness(14, 0, 0, 0);
        row.Margin = new Thickness(0, 14, 0, 0);
        _top.Children.Add(row);
    }

    private void Overview(UsageReport report)
    {
        var cards = Columns(-1, -1, -1);
        foreach (var scope in Enum.GetValues<UsageScope>())
        {
            bool chosen = scope == _scope;
            var color = scope switch { UsageScope.Agents => "Agent", UsageScope.Main => "Cache", _ => "Accent" };
            var values = scope switch { UsageScope.Main => report.Main, UsageScope.Agents => report.Agents, _ => report.Combined };
            var body = new StackPanel();
            string requests = values.Requests == 0 && values.Total is null ? _strings["NoRecord"]
                : T($"{values.Requests:N0} 笔", $"{values.Requests:N0} req");
            var name = ScopeName(scope);
            var header = Ends(Text(name, 14, chosen ? "Accent" : "Text", true), Text(requests, 12, "Secondary"));
            var big = Text(Compact(values.Total), _narrow ? 24 : 29, "Text", true, "Analysis" + scope);
            big.Margin = new Thickness(0, 6, 0, 1);
            big.ToolTip = Exact(values.Total) + " Token";
            body.Children.Add(header); body.Children.Add(Fit(big));
            body.Children.Add(Fit(Text(Exact(values.Total) + " Token", 12, "Secondary", id: "Exact" + scope)));
            var button = Btn("Scope" + scope, body, () =>
            {
                _scope = scope; _detail = null; _query = ""; Draw();
            }, T($"查看{name}的缓存和排名", $"Show cache and rankings for {name}"));
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = _narrow ? new Thickness(11) : new Thickness(16, 13, 16, 13);
            button.Margin = scope switch
            {
                UsageScope.Combined => new Thickness(0, 0, 7, 0),
                UsageScope.Main => new Thickness(4, 0, 4, 0),
                _ => new Thickness(7, 0, 0, 0)
            };
            button.SetResourceReference(BackgroundProperty, chosen ? scope == UsageScope.Agents ? "Panel.Success" : "Panel.Total" : "Panel.Elevated");
            button.SetResourceReference(BorderBrushProperty, chosen ? "Panel." + color : "Panel.Elevated");
            AutomationProperties.SetName(button, $"{name} {Exact(values.Total)} Token, {requests}");
            Put(cards, (int)scope, button);
        }
        _body.Children.Add(cards);
    }

    private void CacheSummary(UsageValues usage)
    {
        var box = new StackPanel();
        var ratio = Rate(usage.CacheRate);
        var heading = Text(T("缓存输入占比", "Cached share of input"), 15, strong: true);
        var value = Text(ratio, 19, "Accent", true, "CachePercent");
        value.Margin = new Thickness(10, 0, 0, 0);
        var toggle = Btn("DailyCache", _showDays ? T("返回排行", "Rankings") : T("逐日明细", "Daily details"),
            () => { _showDays = !_showDays; _detail = null; _query = ""; Draw(); });
        toggle.FontSize = 12; toggle.MinHeight = 27; toggle.Padding = new Thickness(10, 3, 10, 3);
        var caption = Text(ScopeName(_scope), 12, "Secondary");
        caption.Margin = new Thickness(14, 0, 0, 0);
        box.Children.Add(Ends(Row(heading, value, caption), toggle));
        var progress = Bar(usage.CacheRate, "Cache", "Uncached", 10);
        progress.Margin = new Thickness(0, 12, 0, 10);
        progress.ToolTip = T("缓存输入 ÷ 全部输入。输出不计入分母。", "Cached input divided by all input, excluding output.");
        box.Children.Add(progress);
        var totals = Columns(-1, -1, -.9);
        void Num(int index, string color, string title, long? amount, string id)
        {
            var number = Text(Exact(amount), 13, "Text", true, id);
            var label = Text(title, 13, "Secondary");
            label.Margin = new Thickness(0, 0, 8, 0);
            FrameworkElement item = _narrow ? new StackPanel { Children = { Row(Dot(color), label), number } }
                : Row(Dot(color), label, number);
            Put(totals, index, Fit(item));
        }
        Num(0, "Cache", _strings["CachedInput"], usage.Cached, "AnalysisCached");
        Num(1, "Uncached", _strings["Uncached"], usage.Uncached, "AnalysisUncached");
        Num(2, "Secondary", T("全部输入", "All input"), usage.Input, "AnalysisInput");
        box.Children.Add(totals);
        var surface = Surface(box, padding: 15);
        surface.Margin = new Thickness(0, 12, 0, 16);
        _body.Children.Add(surface);
    }

    private void DailyRows(UsageAnalysis data)
    {
        var heading = Text(T("每日输入明细", "Daily input breakdown") + $"   {data.Days[0].Day:MM-dd} – {data.Days[^1].Day:MM-dd}", 16, strong: true);
        var note = Text(T("选中日期查看当日排名", "Choose a day to see its rankings"), 12, "Secondary");
        _body.Children.Add(Ends(heading, note));
        var labels = Columns(104, -1.1, -1.1, -1, 86);
        labels.Margin = new Thickness(12, 12, 12, 7);
        string[] names = [T("日期", "Date"), _strings["CachedInput"], _strings["Uncached"], T("缓存分布", "Cache mix"), T("占比", "Share")];
        for (int i = 0; i < names.Length; i++) Put(labels, i, Text(names[i], 12, "Secondary"));
        _body.Children.Add(labels);
        foreach (var d in data.Days.Reverse())
        {
            var values = d.For(_scope);
            var grid = Columns(104, -1.1, -1.1, -1, 86);
            Put(grid, 0, Text(d.Day.ToString("MM-dd"), 13, strong: true));
            Put(grid, 1, Text(Exact(values.Cached), 13, "Accent"));
            Put(grid, 2, Text(Exact(values.Uncached), 13));
            var bar = Bar(values.CacheRate, "Cache", "Uncached", 8);
            bar.Margin = new Thickness(0, 0, 20, 0); Put(grid, 3, bar);
            Put(grid, 4, Text(Rate(values.CacheRate), 13, "Secondary"));
            var button = Btn("Day" + d.Day.ToString("yyyyMMdd"), grid, () =>
            {
                _picked = d.Day; _period = Period.Day; ResetSelection(); Draw();
            }, flat: true);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch; button.MinHeight = 36;
            button.Padding = new Thickness(12, 5, 12, 5);
            button.ToolTip = d.Combined.Requests == 0 ? _strings["NoRecord"] :
                $"{_strings["Input"]} {Exact(values.Input)}   ·   {_strings["Output"]} {Exact(values.Output)}";
            AutomationProperties.SetName(button, $"{d.Day:yyyy-MM-dd}, {_strings["CachedInput"]} {Exact(values.Cached)}, {_strings["Uncached"]} {Exact(values.Uncached)}, {Rate(values.CacheRate)}");
            _body.Children.Add(button);
        }
    }
}
