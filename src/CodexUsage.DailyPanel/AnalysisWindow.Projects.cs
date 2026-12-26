using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CodexUsage.Daily;

namespace CodexUsage.DailyPanel;

internal sealed partial class AnalysisWindow
{
    private void EditProjects()
    {
        if (_mappings is null || _private || _view?.Snapshot?.Analysis is not { Days.Count: > 0 } data) return;
        var form = new Window
        {
            Owner = this,
            Title = T("项目归类", "Group folders"),
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = FontFamily,
            Width = Math.Min(780, ActualWidth - 20),
            Height = Math.Min(570, ActualHeight - 20),
            MinWidth = Math.Min(510, ActualWidth - 20),
            MinHeight = Math.Min(370, ActualHeight - 20)
        };
        Identify(form, "ProjectDialog");
        DailyTheme.Apply(form, _settings.Theme);
        form.SetResourceReference(BackgroundProperty, "Panel.Surface");
        form.SetResourceReference(ForegroundProperty, "Panel.Text");
        var frame = new DockPanel { Margin = new Thickness(20) };
        form.Content = frame;
        var header = new StackPanel();
        header.Children.Add(Text(T("按目录合并项目", "Group folders into projects"), 19, strong: true));
        var hint = Text(T("给多个目录填写相同的项目名即可合并。规则包含子目录，优先匹配更具体的路径。留空项目名可移除规则。仅在本机保存。",
            "Use the same name to combine folders. The most specific folder wins, including subfolders. Clear a name to remove a rule. Stored locally."),
            13, "Secondary", wrap: true);
        hint.Margin = new Thickness(0, 8, 0, 16);
        header.Children.Add(hint);
        string directory = T("目录路径", "Folder path"), alias = T("项目名", "Project name");
        var headings = Columns(-2, 12, -1);
        headings.Margin = new Thickness(0, 0, 16, 6);
        Put(headings, 0, Text(directory, strong: true));
        Put(headings, 2, Text(alias, strong: true));
        header.Children.Add(headings);
        DockPanel.SetDock(header, Dock.Top);
        frame.Children.Add(header);

        var stack = new StackPanel();
        var fields = new List<(TextBox Folder, TextBox Alias)>();
        var scroll = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        void Add(string folder, string name)
        {
            var row = Columns(-2, 12, -1);
            row.Margin = new Thickness(0, 3, 4, 3);
            var path = Input("RulePath" + fields.Count, directory, folder);
            path.ToolTip = folder;
            var group = Input("RuleName" + fields.Count, alias, name);
            group.MaxLength = 64;
            fields.Add((path, group));
            Put(row, 0, path);
            Put(row, 2, group);
            stack.Children.Add(row);
        }
        var directories = data.Report(data.Days[0].Day, data.Days[^1].Day).Rank(UsageDimension.Directory);
        var configured = _rules.Select(r => ProjectRule.Key(r.Directory)).ToHashSet(StringComparer.Ordinal);
        foreach (var rule in _rules) Add(rule.Directory, rule.Name);
        foreach (var entry in directories.Take(512))
            if (entry.Label is { } label && !configured.Contains(ProjectRule.Key(label))) Add(label, "");
        if (fields.Count == 0) Add("", "");

        var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var error = Text("", 12, "Warning", id: "RuleError", wrap: true);
        error.Margin = new Thickness(0, 0, 0, 8);
        if (_rulesError) error.Text = T("本机 projects.json 无法读取，已禁止覆盖。", "Cannot read projects.json. Saving is disabled.");
        footer.Children.Add(error);
        var add = Btn("AddRule", T("+ 添加目录", "+ Add folder"), () =>
        {
            Add("", "");
            scroll.ScrollToEnd();
            fields[^1].Folder.Focus();
        });
        var cancel = Btn("CancelRules", T("取消", "Cancel"), () => form.DialogResult = false);
        cancel.IsCancel = true;
        var save = Btn("SaveRules", T("保存", "Save"), () =>
        {
            var rows = ProjectMappings.Validate(fields.Where(pair => !string.IsNullOrWhiteSpace(pair.Alias.Text))
                .Select(pair => new ProjectRule(pair.Folder.Text, pair.Alias.Text.Trim())));
            if (rows is null)
            {
                error.Text = T("请使用不重复的绝对路径，最多保存 512 条有效规则。", "Use unique absolute paths and up to 512 valid rules.");
                return;
            }
            if (!_mappings.Save(rows))
            {
                error.Text = T("保存失败，已保留原有分组。请检查配置目录和文件大小。", "Save failed. Check the settings folder and file size. Existing rules are unchanged.");
                return;
            }
            _rules = rows;
            form.DialogResult = true;
        });
        save.IsEnabled = !_rulesError;
        save.Margin = new Thickness(10, 0, 0, 0);
        save.SetResourceReference(BackgroundProperty, "Panel.AccentFill");
        save.SetResourceReference(ForegroundProperty, "Panel.Accent");
        footer.Children.Add(Ends(Row(add), Row(cancel, save)));
        DockPanel.SetDock(footer, Dock.Bottom);
        frame.Children.Add(footer);
        frame.Children.Add(scroll);
        if (form.ShowDialog() == true)
        {
            _query = "";
            Draw();
        }
    }
}
