using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using CodexUsage.Daily;

namespace CodexUsage.DailyPanel;

public sealed partial class DailyWindow
{
    private readonly TextBlock _weekTotal = Label("", 18, true), _monthTotal = Label("", 18, true);
    private readonly TextBlock _comparison = Label("", 12), _selectedUsage = Label("", 12, true);
    private readonly TextBlock _monthBreakdown = Label("", 13), _historyWarning = Label("", 12);
    private readonly DayColumn[] _columns = new DayColumn[7];
    private sealed record DayColumn(Button Button, Border Bar, TextBlock Value, TextBlock Date);
    private Border _trends = null!;
    private Expander _monthDetails = null!;
    private DateOnly? _selectedDay;

    private Border BuildTrends()
    {
        var panel = new StackPanel();
        FrameworkElement Summary(string key, TextBlock value, string id)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(LocalLabel(key, 13));
            SetId(value, id);
            value.Margin = new Thickness(8, 0, 0, 0);
            line.Children.Add(value);
            return FitNumber(line);
        }
        panel.Children.Add(TwoColumns(Summary("PastWeek", _weekTotal, "WeekTokens"),
            Summary("ThisMonth", _monthTotal, "MonthTokens")));
        SetId(_comparison, "DayComparison");
        _comparison.Margin = new Thickness(0, 3, 0, 6);
        panel.Children.Add(_comparison);
        var chart = new UniformGrid { Columns = 7, Rows = 1 };
        for (var i = 0; i < _columns.Length; i++)
        {
            var value = Label("", 11);
            var date = Label("", 11);
            date.HorizontalAlignment = HorizontalAlignment.Center;
            date.Margin = new Thickness(0, 3, 0, 0);
            var bar = new Border { Width = 20, CornerRadius = new CornerRadius(4, 4, 1, 1),
                VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
            var plot = new Grid { Height = 46, Margin = new Thickness(0, 3, 0, 0) };
            var baseline = new Border { Height = 1, Width = 24, VerticalAlignment = VerticalAlignment.Bottom };
            baseline.SetResourceReference(Border.BackgroundProperty, "Panel.Track");
            plot.Children.Add(baseline);
            plot.Children.Add(bar);
            var content = new StackPanel();
            var amount = FitNumber(value);
            amount.HorizontalAlignment = HorizontalAlignment.Center;
            content.Children.Add(amount);
            content.Children.Add(plot);
            var dateLabel = FitNumber(date);
            dateLabel.HorizontalAlignment = HorizontalAlignment.Center;
            content.Children.Add(dateLabel);
            var button = new Button { Content = content, Padding = new Thickness(1, 3, 1, 3), Cursor = Cursors.Hand };
            button.SetResourceReference(StyleProperty, "Panel.TextAction");
            SetId(button, "UsageDay" + i);
            button.Click += (_, _) =>
            {
                if (button.Tag is not DateOnly day) return;
                _selectedDay = _selectedDay == day ? null : day;
                RenderTrends(_state.Project(_now, _zoneInfo));
            };
            _columns[i] = new(button, bar, value, date);
            chart.Children.Add(button);
        }
        panel.Children.Add(chart);
        SetId(_selectedUsage, "SelectedUsage");
        _selectedUsage.Margin = new Thickness(0, 4, 0, 4);
        _selectedUsage.LineHeight = 18;
        panel.Children.Add(_selectedUsage);
        SetId(_historyWarning, "HistoryWarning");
        _historyWarning.SetResourceReference(TextBlock.ForegroundProperty, "Panel.Warning");
        panel.Children.Add(_historyWarning);
        var contentPanel = new StackPanel();
        _monthBreakdown.LineHeight = 22;
        SetId(_monthBreakdown, "MonthBreakdown");
        contentPanel.Children.Add(_monthBreakdown);
        contentPanel.Children.Add(LocalLabel("HistoryScope", 12));
        _monthDetails = new Expander { Content = contentPanel };
        SetId(_monthDetails, "MonthDetails");
        panel.Children.Add(_monthDetails);
        _trends = Card(panel);
        _trends.Margin = new Thickness(0, 8, 0, 0);
        _trends.Padding = new Thickness(14, 9, 14, 3);
        SetId(_trends, "UsageTrends");
        return _trends;
    }

    private void RenderTrends(DailyPresentationProjection view)
    {
        var h = DailyPresentationFormatting.CurrentHistory(view);
        _trends.Visibility = h is null ? Visibility.Collapsed : Visibility.Visible;
        if (h is null) return;
        string Exact(long? value) => DailyPresentationFormatting.Exact(value, _strings);
        string Amount(UsageDay row) => DailyPresentationFormatting.DayAmount(row, _strings);
        string Date(UsageDay row) => row.Day.ToString("MM/dd", CultureInfo.InvariantCulture);
        string Description(UsageDay day) => day.Total.HasValue
            ? _strings.Format("TrendDay", Date(day), Amount(day)) + Environment.NewLine
                + _strings.Format("DayAmounts", Exact(day.InputTokens), Exact(day.OutputTokens))
            : Date(day) + "   " + Amount(day);
        _weekTotal.Text = DailyFormatting.Tokens(h.WeekTotal);
        _weekTotal.ToolTip = Exact(h.WeekTotal);
        _monthTotal.Text = DailyFormatting.Tokens(h.MonthTotal);
        _monthTotal.ToolTip = Exact(h.MonthTotal);
        var yesterday = h.Days[^2];
        var previous = yesterday.Total.HasValue ? DailyFormatting.Tokens(yesterday.Total) : Amount(yesterday);
        _comparison.Text = _strings["Yesterday"] + "  " + previous;
        _comparison.ToolTip = Description(yesterday);
        if (DailyPresentationFormatting.Change(h) is { Length: > 0 } change)
        {
            var at = TimeZoneInfo.ConvertTime(view.Snapshot!.UpdatedAt, _zoneInfo).ToString("HH:mm", CultureInfo.InvariantCulture);
            _comparison.Text += "   ·   " + _strings.Format("TodayAt", at) + "  " + change;
        }
        _historyWarning.Visibility = h.HasGaps ? Visibility.Visible : Visibility.Collapsed;
        _historyWarning.Text = _strings["HistoryWarning"];
        var max = h.Days.TakeLast(7).Max(x => x.Total) ?? 0;
        _selectedUsage.Visibility = Visibility.Collapsed;
        for (int i = 0; i < _columns.Length; i++)
        {
            var day = h.Days[h.Days.Count - 7 + i];
            var column = _columns[i];
            bool today = day.Day == view.CurrentDay;
            bool selected = day.Day == _selectedDay;
            var text = Description(day);
            column.Button.Tag = day.Day;
            column.Button.ToolTip = text;
            column.Button.SetResourceReference(BackgroundProperty, selected ? "Panel.Total" : "Panel.Elevated");
            AutomationProperties.SetName(column.Button, text);
            column.Date.Text = today ? _strings["Today"] : Date(day);
            column.Value.Text = DailyFormatting.Tokens(day.Total);
            column.Value.SetResourceReference(TextBlock.ForegroundProperty, today ? "Panel.Accent" : "Panel.Secondary");
            column.Date.SetResourceReference(TextBlock.ForegroundProperty, today ? "Panel.Accent" : "Panel.Secondary");
            column.Bar.Height = day.Total is > 0 && max > 0 ? Math.Max(2, 46.0 * day.Total.Value / max) : 0;
            column.Bar.SetResourceReference(Border.BackgroundProperty, today ? "Panel.Accent" : "Panel.PastDay");
            if (!selected) continue;
            _selectedUsage.Text = text;
            _selectedUsage.Visibility = Visibility.Visible;
        }
        var header = _strings.Format("MonthDetail", h.MonthDaysRecorded);
        _monthDetails.Header = header;
        AutomationProperties.SetName(_monthDetails, header);
        var rows = h.Days.Reverse().Where(d => d.Day.Month == view.CurrentDay.Month && d.Day.Year == view.CurrentDay.Year
            && d.RequestCount > 0).Select(d => Date(d) + "     " + Amount(d));
        _monthBreakdown.Text = _strings["ThisMonth"] + "   " + Exact(h.MonthTotal) + Environment.NewLine
            + _strings["PastWeek"] + "   " + Exact(h.WeekTotal) + Environment.NewLine + string.Join(Environment.NewLine, rows);
    }
}
