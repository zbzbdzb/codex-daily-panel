using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CodexUsage.DailyPanel;
using Forms = System.Windows.Forms;

internal static partial class Program
{
    private static void TestLoginStartup()
    {
        Test("Windows sign-in never activates an existing tray, manual launch still does", _ =>
        {
            var home = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            using var primary = SingleInstanceCoordinator.Acquire(home);
            var requests = 0;
            primary.StartListening(() => Interlocked.Increment(ref requests));
            Require(CodexUsage.DailyPanel.Program.Main(["--autostart", "--codex-home", home]) == 0
                && Volatile.Read(ref requests) == 0, "Second sign-in opened the panel");
            Require(CodexUsage.DailyPanel.Program.Main(["--show", "--codex-home", home]) == 0
                && Volatile.Read(ref requests) == 1, "Manual launch did not open the panel");
        });
        Test("Windows Startup uses one opt-in shortcut and keeps tray and preferences synchronized", window =>
        {
            var folder = Directory.CreateTempSubdirectory("daily startup ");
            try
            {
                var root = folder.FullName;
                var app = Path.Combine(root, "CodexDaily.exe");
                File.WriteAllBytes(app, []);
                var startup = new LoginStartup(root, app, root, Path.Combine(root, "my settings"));
                using var controller = new DailyController(Application.Current, window, root, false);
                controller.BindStartup(startup);
                var item = GetControllerTray(controller).ContextMenuStrip!.Items.OfType<Forms.ToolStripMenuItem>()
                    .Single(x => x.Name == "LoginStartup");
                var preferences = ById<Expander>(window, "Preferences");
                preferences.IsExpanded = true;
                window.UpdateLayout();
                var toggle = ById<CheckBox>(window, "LoginStartup");
                Require(toggle.IsVisible && toggle.IsChecked == false && !item.Checked &&
                    startup.Read() == StartupState.Disabled, "Unexpected auto-enrollment");
                toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Require(startup.Read() == StartupState.Enabled && item.Checked && toggle.IsChecked == true,
                    "Settings did not enable tray startup");
                ById<ComboBox>(window, "LanguagePreference").SelectedIndex = (int)LanguagePreference.EnUS;
                Require((string)preferences.Header == "Settings · Appearance, language and startup" &&
                    AutomationProperties.GetName(toggle) == item.Text && item.Checked, "Localized startup state lost");
                Require(startup.SetEnabled(true) == StartupState.Enabled && folder.GetFiles("*.lnk").Length == 1,
                    "Duplicate registration");
                controller.Start();
                Require(!window.IsVisible && GetControllerTray(controller).Visible && item.Checked,
                    "Enabled sign-in did not start with just a tray icon");
                item.PerformClick();
                Require(!item.Checked && toggle.IsChecked == false && startup.Read() == StartupState.Disabled,
                    "Tray failed to disable startup");
                var other = new LoginStartup(root, app, @"D:\", null);
                Require(other.SetEnabled(true) == StartupState.Enabled && startup.Read() == StartupState.OtherInstallation,
                    "Another data directory was incorrectly shown as enabled");
                Require(startup.SetEnabled(true) == StartupState.Enabled && other.Read() == StartupState.OtherInstallation,
                    "Explicitly selecting the new installation did not update the shortcut");
                Require(startup.SetEnabled(false) == StartupState.Disabled, "Could not remove managed shortcut");
                var unrelated = Path.Combine(root, "CodexDaily.lnk");
                File.WriteAllText(unrelated, "keep");
                foreach (var enabled in new[] { true, false })
                    Require(startup.SetEnabled(enabled) is StartupState.Conflict or StartupState.Unavailable
                        && File.ReadAllText(unrelated) == "keep", "Replaced an unrelated file");
            }
            finally { folder.Delete(recursive: true); }
        });
    }
}
