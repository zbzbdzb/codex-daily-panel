using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace CodexUsage.DailyPanel;

public sealed partial class DailyWindow
{
    private Border BuildLayout()
    {
        // Keep the visual tree in reading order so keyboard traversal also visits
        // the scrollable content before the fixed footer.
        var layout = new Grid();
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.Children.Add(BuildHeader());

        var body = new StackPanel();
        SetId(_hint, "UsageHint");
        _hint.Margin = new Thickness(2, 0, 2, 10);
        body.Children.Add(_hint);
        body.Children.Add(BuildUsageCard());
        body.Children.Add(BuildTrends());

        SetId(_tps, "AverageTps");
        SetId(_workTime, "WorkTime");
        var speed = new WrapPanel();
        speed.Children.Add(_tps);
        _tpsUnit.Margin = new Thickness(5, 4, 0, 0);
        speed.Children.Add(_tpsUnit);
        var timing = TwoColumns(Metric("SpeedLabel", speed, PanelIcons.Speed),
            Metric(_workTimeLabel, FitNumber(_workTime), PanelIcons.Time));
        timing.Margin = new Thickness(12, 12, 12, 12);
        body.Children.Add(timing);
        body.Children.Add(BuildWeeklyCard());
        _note.Margin = new Thickness(8, 0, 8, 8);
        SetId(_note, "DataIssues");
        body.Children.Add(_note);
        SetId(_logDetails, "LogDetailText");
        _logDetails.LineHeight = 20;
        _diagnostics = Section("LogDetails", "LogDiagnostics", _logDetails);
        body.Children.Add(_diagnostics);
        body.Children.Add(BuildDetails());
        body.Children.Add(BuildPreferences());

        var scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly,
            Focusable = false
        };
        SetId(scroll, "StatisticsScroll");
        Grid.SetRow(scroll, 1);
        layout.Children.Add(scroll);
        var footer = BuildFooter();
        Grid.SetRow(footer, 2);
        layout.Children.Add(footer);
        var shell = new Border
        {
            Child = layout,
            Padding = new Thickness(16, 14, 16, 12),
            Margin = new Thickness(8),
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1)
        };
        shell.SetResourceReference(Border.BackgroundProperty, "Panel.Surface");
        shell.SetResourceReference(Border.BorderBrushProperty, "Panel.Border");
        return shell;
    }

    private FrameworkElement BuildHeader()
    {
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        var top = new DockPanel();
        if (Standalone)
            header.MouseLeftButtonDown += (_, e) =>
            {
                if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed) DragMove();
            };
        var close = ActionButton(PanelIcons.Glyph(PanelIcons.Close, 20), Standalone ? "CloseWindow" : "Hide", "HidePanel");
        close.SetResourceReference(StyleProperty, "Panel.TextAction");
        close.SetResourceReference(ForegroundProperty, "Panel.Secondary");
        close.Padding = new Thickness(0);
        close.Width = close.MinHeight = 32;
        close.Margin = new Thickness(6, 0, 0, 0);
        close.Click += (_, _) => Close();
        _pauseButton.MinHeight = 32;
        var commands = new StackPanel { Orientation = Orientation.Horizontal };
        var analyticsLabel = LocalLabel("Analysis", 13, true);
        analyticsLabel.SetResourceReference(TextBlock.ForegroundProperty, "Panel.Accent");
        var analytics = ActionButton(WithIcon(PanelIcons.Glyph(PanelIcons.Chart, 16, "Panel.Accent"), analyticsLabel),
            "Analysis", "OpenAnalysis");
        analytics.MinHeight = 32;
        analytics.Margin = new Thickness(0, 0, 6, 0);
        analytics.Padding = new Thickness(8, 2, 8, 2);
        analytics.Click += (_, _) => { if (!_state.IsExiting) AnalysisRequested?.Invoke(); };
        SizeChanged += (_, _) =>
        {
            analyticsLabel.Visibility = ActualWidth < 405 ? Visibility.Collapsed : Visibility.Visible;
        };
        commands.Children.Add(analytics);
        commands.Children.Add(_pauseButton);
        commands.Children.Add(close);
        DockPanel.SetDock(commands, Dock.Right);
        top.Children.Add(commands);
        top.Children.Add(PanelIcons.Brand());
        top.Children.Add(FitNumber(LocalLabel("Title", 18, true)));
        header.Children.Add(top);

        var status = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        _day.Margin = new Thickness(0, 0, 10, 0);
        status.Children.Add(_day);
        SetId(_quality, "DataQuality");
        SetId(_activity, "UiActivity");
        status.Children.Add(Badge(_quality));
        status.Children.Add(Badge(_activity));
        header.Children.Add(status);
        return header;
    }

    private FrameworkElement BuildFooter()
    {
        var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var actions = new Grid();
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 3; i++) actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var folder = ActionButton(PanelIcons.Glyph(PanelIcons.Folder), "Folder", "OpenLogs");
        folder.Click += (_, _) => FolderRequested?.Invoke();
        var exit = ActionButton(PanelIcons.Glyph(PanelIcons.Exit), "Exit", "ExitPanel");
        exit.Click += (_, _) => ExitRequested?.Invoke();
        _copyButton.SetResourceReference(StyleProperty, "Panel.PrimaryAction");
        _copyLabel.ClearValue(TextBlock.ForegroundProperty);
        actions.Children.Add(_copyButton);
        foreach (var button in new[] { _refreshButton, folder, exit })
        {
            button.Width = 38;
            button.Padding = new Thickness(0);
            button.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(button, actions.Children.Count);
            actions.Children.Add(button);
        }
        footer.Children.Add(actions);
        _updated.Margin = new Thickness(0, 6, 0, 0);
        _updated.HorizontalAlignment = HorizontalAlignment.Center;
        SetId(_updated, "LastUpdated");
        footer.Children.Add(_updated);
        return footer;
    }

    private FrameworkElement BuildUsageCard()
    {
        var card = new StackPanel();
        var total = new DockPanel();
        var markActions = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        markActions.Children.Add(_markButton);
        markActions.Children.Add(_resetMarkButton);
        markActions.Children.Add(_clearMarkButton);
        DockPanel.SetDock(markActions, Dock.Right);
        total.Children.Add(markActions);
        total.Children.Add(Metric(_totalLabel, _total, null, _totalExact));
        SetId(_total, "TotalTokens");
        card.Children.Add(total);
        SetId(_roleSplit, "UsageByRole");
        _roleSplit.Margin = new Thickness(0, 5, 0, 0);
        _roleSplit.SetResourceReference(TextBlock.ForegroundProperty, "Panel.Accent");
        card.Children.Add(_roleSplit);
        SetId(_requestCoverage, "RequestCoverage");
        _requestCoverage.Margin = new Thickness(0, 3, 0, 0);
        card.Children.Add(_requestCoverage);
        card.Children.Add(SeparatorLine());
        var amounts = TwoColumns(Metric("Input", _input, PanelIcons.Input, _inputExact),
            Metric("Output", _output, PanelIcons.Output, _outputExact));
        SetId(_input, "TotalInput");
        SetId(_output, "TotalOutput");
        card.Children.Add(amounts);
        BuildChangePanel();
        card.Children.Add(_changePanel);
        var surface = Card(card);
        surface.SetResourceReference(Border.BackgroundProperty, "Panel.Total");
        return surface;
    }

    private FrameworkElement BuildWeeklyCard()
    {
        var body = new StackPanel();
        var header = new DockPanel();
        var title = WithIcon(PanelIcons.Glyph(PanelIcons.Calendar, 16, "Panel.Secondary"), LocalLabel("Weekly", 13, true));
        DockPanel.SetDock(title, Dock.Left);
        header.Children.Add(title);
        _weekly.TextAlignment = TextAlignment.Right;
        SetId(_weekly, "WeeklyReading");
        header.Children.Add(_weekly);
        body.Children.Add(header);

        SetId(_weeklyRemaining, "WeeklyRemaining");
        _weeklyRemaining.Margin = new Thickness(0, 8, 0, 8);
        body.Children.Add(_weeklyRemaining);
        body.Children.Add(_weeklyObserved);
        body.Children.Add(_weeklyReset);
        var note = LocalLabel("NotLive", 11);
        note.Margin = new Thickness(0, 3, 0, 0);
        body.Children.Add(note);
        var card = Card(body);
        card.Margin = new Thickness(0, 0, 0, 8);
        return card;
    }

    private FrameworkElement BuildDetails()
    {
        var detail = new StackPanel();
        detail.Children.Add(DetailRow("Cache", _cache));
        detail.Children.Add(DetailRow("Reasoning", _reasoning));
        detail.Children.Add(DetailRow("Uncached", _uncached));
        SetId(_processing, "ProcessingTime");
        detail.Children.Add(DetailRow("NetTime", _processing));
        detail.Children.Add(_counts);
        detail.Children.Add(_timing);
        detail.Children.Add(_zone);
        _scopeText.Margin = new Thickness(0, 8, 0, 0);
        detail.Children.Add(_scopeText);
        foreach (var key in new[] { "Subsets", "WorkTimeHint", "TpsExplanation", "TpsLimit" })
        {
            var line = LocalLabel(key, 12);
            line.Margin = new Thickness(0, 8, 0, 0);
            detail.Children.Add(line);
        }
        return Section("Details", "StatisticsDetails", detail);
    }

    private readonly CheckBox _loginStartup = new() { VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _startupHint = Label("", 12);
    private readonly StackPanel _startupRow = new() { Visibility = Visibility.Collapsed };
    private Expander _preferences = null!;
    internal event Action? StartupToggleRequested;

    internal void SetStartupState(StartupState state, string hint)
    {
        _startupRow.Visibility = Visibility.Visible;
        _preferences.Header = _strings["TraySettings"];
        AutomationProperties.SetName(_preferences, _strings["TraySettings"]);
        _loginStartup.IsChecked = state == StartupState.Enabled;
        _loginStartup.IsEnabled = state is not (StartupState.Conflict or StartupState.Unavailable);
        _startupHint.Text = _strings[hint];
        _startupHint.SetResourceReference(TextBlock.ForegroundProperty, hint == "StartupHint" ? "Panel.Secondary" : "Panel.Warning");
        AutomationProperties.SetHelpText(_loginStartup, _startupHint.Text);
    }

    private FrameworkElement BuildPreferences()
    {
        var preferences = new StackPanel();
        preferences.Children.Add(PreferenceRow("Theme", _themeChoice));
        preferences.Children.Add(PreferenceRow("Language", _languageChoice));
        SetId(_loginStartup, "LoginStartup");
        _loginStartup.Content = LocalLabel("LoginStartup", 13, true);
        _loginStartup.Click += (_, _) => StartupToggleRequested?.Invoke();
        _localized.Add(s => AutomationProperties.SetName(_loginStartup, s["LoginStartup"]));
        _startupHint.Margin = new Thickness(20, 3, 0, 0);
        _startupRow.Children.Add(SeparatorLine());
        _startupRow.Children.Add(_loginStartup);
        _startupRow.Children.Add(_startupHint);
        preferences.Children.Add(_startupRow);
        if (Standalone) preferences.Children.Add(LocalLabel("TemporarySettings", 12));
        foreach (var value in Enum.GetValues<ThemePreference>()) _themeChoice.Items.Add(new ComboBoxItem { Tag = value });
        foreach (var value in Enum.GetValues<LanguagePreference>()) _languageChoice.Items.Add(new ComboBoxItem { Tag = value });
        SetId(_themeChoice, "ThemePreference");
        SetId(_languageChoice, "LanguagePreference");
        return _preferences = Section("Settings", "Preferences", preferences);
    }

    private Expander Section(string key, string id, UIElement content)
    {
        var section = new Expander { Content = content };
        SetId(section, id);
        _localized.Add(s => { section.Header = s[key]; AutomationProperties.SetName(section, s[key]); });
        return section;
    }

    private static Border SeparatorLine()
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, 9, 0, 8) };
        line.SetResourceReference(Border.BackgroundProperty, "Panel.TotalLine");
        return line;
    }

    private static FrameworkElement WithIcon(FrameworkElement icon, TextBlock label)
    {
        var row = new DockPanel();
        icon.Margin = new Thickness(0, 0, 6, 0);
        row.Children.Add(icon);
        row.Children.Add(label);
        return row;
    }

    private FrameworkElement Metric(string key, FrameworkElement value, string? glyph, TextBlock? exact = null)
        => Metric(LocalLabel(key, 12), value, glyph, exact);

    private static FrameworkElement Metric(TextBlock label, FrameworkElement value, string? glyph, TextBlock? exact = null)
    {
        var panel = new StackPanel();
        panel.Children.Add(glyph is null ? label : WithIcon(PanelIcons.Glyph(glyph, 15, "Panel.Accent"), label));
        if (exact is null)
        {
            panel.Children.Add(value);
        }
        else
        {
            panel.Children.Add(FitNumber(value));
            panel.Children.Add(FitNumber(exact));
        }
        return panel;
    }

    private static Viewbox FitNumber(FrameworkElement value) => new()
    {
        Child = value,
        HorizontalAlignment = HorizontalAlignment.Left,
        StretchDirection = StretchDirection.DownOnly,
        Stretch = Stretch.Uniform
    };

    private FrameworkElement PreferenceRow(string key, ComboBox choice)
    {
        choice.Margin = new Thickness(8, 4, 0, 4); choice.MinWidth = 94;
        _localized.Add(s => AutomationProperties.SetName(choice, s[key]));
        return TwoColumns(LocalLabel(key, 12), choice);
    }
    private FrameworkElement DetailRow(string key, TextBlock value)
    {
        value.HorizontalAlignment = HorizontalAlignment.Right; var row = TwoColumns(LocalLabel(key, 12), value); row.Margin = new Thickness(0, 4, 0, 4); return row;
    }
    private TextBlock LocalLabel(string key, double size, bool primary = false)
    {
        var label = Label("", size, primary); _localized.Add(s => label.Text = s[key]); return label;
    }
    private Button ActionButton(object content, string key, string id)
    {
        var button = new Button { Content = content, MinHeight = 38, FontSize = 14 }; SetId(button, id);
        _localized.Add(s => { button.ToolTip = s[key]; AutomationProperties.SetName(button, s[key]); }); return button;
    }
    private static TextBlock Label(string text, double size, bool primary = false)
    {
        var value = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal };
        value.SetResourceReference(TextBlock.ForegroundProperty, primary ? "Panel.Text" : "Panel.Secondary"); return value;
    }
    private static Border Badge(TextBlock label)
    {
        var border = new Border { Child = label, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0), CornerRadius = new CornerRadius(11) };
        border.SetResourceReference(Border.BackgroundProperty, "Panel.Elevated"); return border;
    }
    private static Border Card(UIElement child)
    {
        var border = new Border { Child = child, Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(12) };
        border.SetResourceReference(Border.BackgroundProperty, "Panel.Elevated"); return border;
    }
    private static Grid TwoColumns(UIElement first, UIElement second)
    {
        var grid = new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) }); grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(first); Grid.SetColumn(second, 2); grid.Children.Add(second); return grid;
    }
    private static void SetId(DependencyObject target, string id) => AutomationProperties.SetAutomationId(target, id);
}
