using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace CodexUsage.DailyPanel;

internal static class DailyTheme
{
    internal static bool IsDark(ThemePreference preference)
    {
        if (preference != ThemePreference.System) return preference == ThemePreference.Dark;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { return false; }
    }

    internal static void Apply(FrameworkElement target, ThemePreference preference)
    {
        var dark = IsDark(preference);
        var colors = new (string Key, string Hex)[]
        {
            ("Panel.Surface", dark ? "#181818" : "#FFFFFF"), ("Panel.Elevated", dark ? "#24262A" : "#F5F7FA"),
            ("Panel.Text", dark ? "#F1F4FA" : "#16233A"), ("Panel.Secondary", dark ? "#B1BCCC" : "#53637A"),
            ("Panel.Border", dark ? "#404550" : "#D8E0EB"), ("Panel.Accent", dark ? "#90BBFF" : "#225BC4"),
            ("Panel.OnAccent", dark ? "#0C254B" : "#FFFFFF"), ("Panel.Focus", dark ? "#F5DA8B" : "#112D63"),
            ("Panel.Warning", dark ? "#F6CC87" : "#854712"), ("Panel.Good", dark ? "#8CE1BF" : "#12644F"),
            ("Panel.Total", dark ? "#1B2B44" : "#EEF4FE"), ("Panel.TotalLine", dark ? "#33496A" : "#D1DFF5"),
            ("Panel.Success", dark ? "#18382F" : "#E6F6EF"), ("Panel.Caution", dark ? "#3B2C17" : "#FFF1D9"),
            ("Panel.Track", dark ? "#3D4551" : "#D8E1EE"), ("Panel.ScrollThumb", dark ? "#616E81" : "#A9B7CA"),
            ("Panel.PastDay", dark ? "#6687B2" : "#789ACC"),
            ("Panel.Cache", dark ? "#7DAFFF" : "#326FD6"),
            ("Panel.Uncached", dark ? "#F0B66C" : "#B86215"),
            ("Panel.Agent", dark ? "#65D7BD" : "#137965"),
            ("Panel.AccentFill", dark ? "#204C7C" : "#DDEBFF"),
            ("Panel.Hover", dark ? "#18D7E6FF" : "#10153E7E"), ("Panel.Pressed", dark ? "#30D7E6FF" : "#20153E7E")
        };
        foreach (var (key, hex) in colors)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); brush.Freeze(); target.Resources[key] = brush;
        }
        target.Resources[SystemColors.WindowBrushKey] = target.Resources["Panel.Surface"];
        target.Resources[SystemColors.WindowTextBrushKey] = target.Resources["Panel.Text"];
        target.Resources[SystemColors.ControlBrushKey] = target.Resources["Panel.Elevated"];
        target.Resources[SystemColors.ControlTextBrushKey] = target.Resources["Panel.Text"];
        target.Resources[SystemColors.HighlightBrushKey] = target.Resources["Panel.Accent"];
        // Every template references dynamic colors. Reuse it when switching theme or language.
        if (!target.Resources.Contains("Panel.PrimaryAction"))
            target.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/CodexDaily;component/PanelControls.xaml", UriKind.Relative)
            });
    }
}
