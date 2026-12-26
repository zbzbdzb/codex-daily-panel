using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using CodexUsage.Daily;

namespace CodexUsage.DailyPanel;

internal sealed partial class AnalysisWindow
{
    private string DimensionName(UsageDimension dim) => dim switch
    {
        UsageDimension.Project => T("项目", "Projects"),
        UsageDimension.Model => T("模型", "Models"),
        UsageDimension.Thread => T("主会话与子代理", "Main and agents"),
        UsageDimension.Directory => T("工作目录", "Folders"),
        _ => T("对话", "Chats")
    };

    private string Display(UsageRank rank, UsageDimension dim, int index, bool full = false)
    {
        if (rank.Key is null) return dim switch
        {
            UsageDimension.Model => T("未知模型", "Unknown model"),
            UsageDimension.Project or UsageDimension.Directory => T("未知目录", "Unknown folder"),
            _ => T("未关联父对话", "Unlinked agents")
        };
        if (dim == UsageDimension.Model) return rank.Label!;
        if (dim is UsageDimension.Conversation or UsageDimension.Thread)
        {
            var role = rank.Report.Main.Requests == 0 ? _strings["AgentUsage"] : _strings["MainUsage"];
            if (_private) return dim == UsageDimension.Thread ? role : T("标题已隐藏", "Title hidden");
            if (!_names.TryGetValue(rank.Key, out var title))
            {
                if (_demo) title = rank.Key;
                else if (_home is not null && _lastNames == DateTime.MinValue)
                    title = T("正在读取标题…", "Loading title…");
                else title = T("标题暂不可用", "Title unavailable");
            }
            return dim == UsageDimension.Thread ? role + " · " + title : title;
        }
        if (_private) return DimensionName(dim) + " " + (index + 1).ToString("00");
        var label = rank.Label!;
        if (full || rank.Key.StartsWith("group/", StringComparison.Ordinal)) return label;
        int pos = Math.Max(label.LastIndexOf('/'), label.LastIndexOf('\\'));
        return pos < 0 || pos + 1 >= label.Length ? label : label[(pos + 1)..];
    }

    private void Board(UsageReport report)
    {
        var parent = report.Rank(_dimension, _metric, _rules);
        int selected = -1;
        if (_detail is not null)
        {
            var key = _detail.Key;
            selected = parent.ToList().FindIndex(x => x.Key == key);
            _detail = selected < 0 ? null : parent[selected];
        }
        var dim = _detail is null ? _dimension : _subDimension;
        var data = _detail?.Report ?? report;
        if (_detail is not null) DetailHeading(_detail, selected);
        UsageDimension[] tabs = _detail is null
            ? [UsageDimension.Conversation, UsageDimension.Project, UsageDimension.Model]
            : _dimension switch
            {
                UsageDimension.Conversation => [UsageDimension.Thread, UsageDimension.Project, UsageDimension.Model],
                UsageDimension.Project => [UsageDimension.Conversation, UsageDimension.Directory, UsageDimension.Model],
                _ => [UsageDimension.Conversation, UsageDimension.Project]
            };
        var choices = Row();
        foreach (var tab in tabs)
        {
            var choice = Choice("Tab" + tab, DimensionName(tab), tab == dim, () =>
            {
                if (_detail is null) _dimension = tab;
                else _subDimension = tab;
                _query = ""; Draw();
            });
            if (_narrow) choice.Padding = new Thickness(8, 3, 8, 3);
            choices.Children.Add(choice);
        }
        var toolbar = Row();
        if (_detail is null) toolbar.Children.Add(Text(T("用量排行", "Rankings") + "   ", 16, strong: true));
        toolbar.Children.Add(Surface(choices, padding: 3));
        _counts.Margin = new Thickness(12, 0, 0, 0);
        if (!_narrow) toolbar.Children.Add(_counts);
        var right = Row();
        if (dim == UsageDimension.Project && !_private && _mappings is not null)
        {
            var group = Btn("MapProjects", T("项目归类", "Group folders"), EditProjects);
            group.Margin = new Thickness(0, 0, 8, 0); right.Children.Add(group);
        }
        IReadOnlyList<UsageRank> results = _detail is null ? parent : data.Rank(dim, _metric, _rules);
        if (!_private && (!_narrow || _detail is null && dim != UsageDimension.Project))
        {
            var input = Input("FindRank", T("筛选名称", "Filter names"), _query);
            _search = input; input.Width = _narrow ? 125 : 180;
            var hint = Text(T("筛选名称…", "Filter names…"), 12, "Secondary");
            hint.Margin = new Thickness(12, 0, 0, 0); hint.IsHitTestVisible = false;
            hint.Visibility = _query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            right.Children.Add(new Grid { Children = { input, hint } });
            input.TextChanged += (_, _) =>
            {
                _query = input.Text;
                hint.Visibility = _query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                DrawRows(results, data, dim);
            };
        }
        else if (_narrow && !_private) _query = "";
        var bar = Ends(toolbar, right);
        bar.Margin = new Thickness(0, 0, 0, 10);
        _body.Children.Add(bar);
        if (dim == UsageDimension.Project || dim == UsageDimension.Model)
        {
            string note = dim == UsageDimension.Project
                ? T("按回合工作目录归类，同名分组可合并多个目录。", "Grouped by working folder. Use the same project name to combine folders.")
                : T("优先采用请求记录的模型，缺失时从同一回合推断。", "Request model first. Missing models use the matching turn when available.");
            var label = Text(note, 12, "Secondary", wrap: true);
            label.Margin = new Thickness(0, 0, 0, 9); _body.Children.Add(label);
        }
        _body.Children.Add(ColumnTitles(dim));
        _body.Children.Add(_rows);
        DrawRows(results, data, dim);
    }

    private void DetailHeading(UsageRank rank, int position)
    {
        var box = new StackPanel();
        var title = Text(Display(rank, _dimension, position, true), 15, strong: true, wrap: true);
        var back = Btn("BackToRankings", T("‹  返回排行", "‹  All rankings"), () =>
        {
            _detail = null; _query = ""; Draw();
        });
        back.Margin = new Thickness(12, 0, 0, 0);
        box.Children.Add(Ends(title, back));
        var summary = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var item = rank.Report;
        void Add(string label, long? amount, string color, string id)
        {
            var block = Text(label + "  " + Exact(amount), 13, color, true, id);
            block.Margin = new Thickness(0, 0, 20, 4);
            summary.Children.Add(block);
        }
        Add(_strings["Combined"], item.Combined.Total, "Text", "DetailTotal");
        Add(_strings["MainUsage"], item.Main.Total, "Accent", "DetailMain");
        Add(_strings["AgentUsage"], item.Agents.Total, "Agent", "DetailAgents");
        summary.Children.Add(Text(T($"涉及 {item.AgentCount} 个子代理", $"{item.AgentCount} subagents"), 12, "Secondary"));
        box.Children.Add(summary);
        summary = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        Add(_strings["CachedInput"], item.Combined.Cached, "Cache", "DetailCached");
        Add(_strings["Uncached"], item.Combined.Uncached, "Uncached", "DetailUncached");
        Add(_strings["Output"], item.Combined.Output, "Text", "DetailOutput");
        summary.Children.Add(Text(T("缓存占比 ", "Cached share ") + Rate(item.Combined.CacheRate), 12, "Secondary", id: "DetailRate"));
        box.Children.Add(summary);
        var surface = Surface(box, "Total", 10, 13);
        surface.Margin = new Thickness(0, 0, 0, 12); _body.Children.Add(surface);
    }

    private Grid RankGrid() => _narrow ? Columns(31, -2, -1.3, -1.05, -.95, 0, 64, 16)
        : Columns(39, -3, -1.5, -1.38, -1.05, -.86, 74, 20);

    private Border ColumnTitles(UsageDimension dim)
    {
        var grid = RankGrid();
        Put(grid, 0, Text("#", 12, "Secondary"));
        Put(grid, 1, Text(DimensionName(dim), 12, "Secondary"));
        void Sort(int column, UsageMetric key, string value)
        {
            var active = _metric == key;
            var name = value + (active ? " ↓" : "");
            var button = Btn("Sort" + key, Fit(Text(name, 12, active ? "Accent" : "Secondary", active)),
                () => { _metric = key; Draw(); }, T("按" + value + "从高到低排序", "Sort by " + value + " descending"), true);
            button.HorizontalContentAlignment = HorizontalAlignment.Right;
            button.Padding = new Thickness(2, 3, 0, 3); button.MinHeight = 26;
            Put(grid, column, button);
        }
        Sort(2, UsageMetric.Total, T("总 Token", "Total tokens"));
        Sort(3, UsageMetric.Uncached, T("非缓存输入", "Uncached"));
        Sort(4, UsageMetric.Output, T("输出", "Output"));
        if (!_narrow) Sort(5, UsageMetric.Requests, T("请求", "Requests"));
        var share = Text(T("占比", "Share"), 12, "Secondary");
        share.HorizontalAlignment = HorizontalAlignment.Right;
        share.ToolTip = T("当前排序指标在所选范围中的占比", "Share of the sorted measure in the selected scope");
        Put(grid, 6, share);
        var result = Surface(grid, radius: 8);
        result.Padding = new Thickness(11, 4, 10, 4);
        return result;
    }

    private void DrawRows(IReadOnlyList<UsageRank> ranked, UsageReport report, UsageDimension dim)
    {
        _rows.Children.Clear();
        var visible = ranked.Select((item, i) => (item, i, Title: Display(item, dim, i)))
            .Where(r => string.IsNullOrWhiteSpace(_query) || Display(r.item, dim, r.i, true)
                .Contains(_query.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        _counts.Text = _query.Length > 0 ? $"{visible.Length} / {ranked.Count}" : T($"共 {ranked.Count} 项", $"{ranked.Count} entries");
        if (visible.Length == 0)
        {
            var reason = _query.Length > 0 ? T("没有匹配的名称", "No matching names") :
                _scope == UsageScope.Agents && report.Combined.Total == 0 ?
                    T("所选日期没有子代理请求", "No subagent requests in this range") :
                _scope == UsageScope.Main && report.Combined.Total == 0 ?
                    T("所选日期没有主会话请求", "No main chat requests in this range") :
                    T("这个时段没有可核验的请求", "No verifiable requests in this range");
            var empty = Text(reason, 14, "Secondary");
            empty.HorizontalAlignment = HorizontalAlignment.Center; empty.Margin = new Thickness(0, 32, 0, 32);
            _rows.Children.Add(empty); return;
        }
        // A chat's title belongs to its thread. Sorting, filtering or a duplicate
        // title must never rewrite it. Only folders need path disambiguation.
        bool chat = dim is UsageDimension.Conversation or UsageDimension.Thread;
        var repeated = chat ? null : visible.GroupBy(x => x.Title).Where(x => x.Count() > 1).Select(x => x.Key).ToHashSet();
        foreach (var (item, i, title) in visible)
        {
            var values = item.Report.Combined;
            var row = RankGrid();
            Put(row, 0, Text((i + 1).ToString("00"), 12, i < 3 ? "Accent" : "Secondary", true));
            string full = Display(item, dim, i, true);
            var shown = repeated?.Contains(title) == true ? full : title;
            var mark = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 12, 2) };
            var name = Text(shown, 13, "Text", true, "RankName" + i, wrap: chat);
            mark.Children.Add(name);
            var denominator = report.Combined.Value(_metric);
            double? part = denominator is > 0 && values.Value(_metric) is long v ? (double)v / denominator.Value : null;
            var line = Bar(part, _scope == UsageScope.Agents ? "Agent" : _metric == UsageMetric.Uncached ? "Uncached" : "Cache", height: 4);
            line.Margin = new Thickness(0, 6, 0, 0); mark.Children.Add(line);
            Put(row, 1, mark);
            void Number(int column, string value, bool primary = false)
            {
                var cell = Text(value, 13, primary ? "Text" : "Secondary", primary);
                var box = Fit(cell); box.HorizontalAlignment = HorizontalAlignment.Right;
                box.Margin = new Thickness(4, 0, 0, 0);
                Put(row, column, box);
            }
            Number(2, Exact(values.Total), _metric == UsageMetric.Total);
            Number(3, Exact(values.Uncached), _metric == UsageMetric.Uncached);
            Number(4, Exact(values.Output), _metric == UsageMetric.Output);
            if (!_narrow) Number(5, Exact(values.Requests), _metric == UsageMetric.Requests);
            Number(6, Rate(part));
            var tip = full + "\n" + T($"总量 {Exact(values.Total)}    请求 {values.Requests:N0}",
                $"Total {Exact(values.Total)}    Requests {values.Requests:N0}") +
                "\n" + _strings["CachedInput"] + " " + Exact(values.Cached) + "    " + _strings["Uncached"] + " " + Exact(values.Uncached) +
                "\n" + _strings["Output"] + " " + Exact(values.Output) + "    " + _strings["Cache"] + " " + Rate(values.CacheRate);
            if (item.Report.InferredModelRequests > 0 && dim == UsageDimension.Model)
                tip += "\n" + T($"其中 {item.Report.InferredModelRequests:N0} 笔按回合推断",
                    $"{item.Report.InferredModelRequests:N0} inferred from context");
            if (_detail is null)
            {
                var arrow = Text("›", 19, "Secondary"); arrow.HorizontalAlignment = HorizontalAlignment.Right; Put(row, 7, arrow);
                var button = Btn("Rank" + i, row, () =>
                {
                    _detail = item; _query = "";
                    _subDimension = dim == UsageDimension.Conversation ? UsageDimension.Thread : UsageDimension.Conversation;
                    _scroll.ScrollToTop();
                    Draw();
                }, flat: true);
                button.ToolTip = tip;
                AutomationProperties.SetName(button, tip);
                button.Padding = new Thickness(11, 7, 10, 7); button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                _rows.Children.Add(button);
            }
            else
            {
                var detail = new Border { Child = row, Padding = new Thickness(11, 7, 10, 7), ToolTip = tip, Background = Brushes.Transparent };
                Identify(detail, "DetailRow" + i, tip);
                _rows.Children.Add(detail);
            }
            var separator = new Border { Height = 1, Margin = new Thickness(10, 0, 10, 0) };
            separator.SetResourceReference(Border.BackgroundProperty, "Panel.Elevated");
            _rows.Children.Add(separator);
        }
    }
}
