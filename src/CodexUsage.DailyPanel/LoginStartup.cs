using System;
using System.IO;
using System.Runtime.InteropServices;

namespace CodexUsage.DailyPanel;

internal enum StartupState { Disabled, Enabled, OtherInstallation, Conflict, Unavailable }

// The per-user shortcut is the setting. Never register anything during normal startup.
internal sealed class LoginStartup(string directory, string executable, string home, string? settingsDirectory)
{
    private const string Description = "CodexDaily - Start in the system tray at Windows sign-in";
    private const string FileName = "CodexDaily.lnk";
    private string Shortcut => Path.Combine(directory, FileName);
    private string Arguments => "--autostart --codex-home " + Quote(home)
        + (settingsDirectory is null ? "" : " --settings-dir " + Quote(settingsDirectory));

    public static LoginStartup ForCurrentUser(string home, string? settingsDirectory) =>
        new(Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.DoNotVerify),
            Environment.ProcessPath ?? "", home, settingsDirectory);

    // Paths are normalized by DailyOptions. Escape the final slash of a drive root.
    private static string Quote(string path) => "\"" + path + (path.EndsWith('\\') ? "\\" : "") + "\"";

    public StartupState Read()
    {
        try
        {
            if (!Path.IsPathFullyQualified(directory) || !Path.IsPathFullyQualified(executable)
                || !string.Equals(Path.GetFileName(executable), "CodexDaily.exe", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(executable)) return StartupState.Unavailable;
            FileAttributes attributes;
            try { attributes = File.GetAttributes(Shortcut); }
            catch (FileNotFoundException) { return StartupState.Disabled; }
            catch (DirectoryNotFoundException) { return StartupState.Disabled; }
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return StartupState.Conflict;
            return Inspect(Shortcut);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return StartupState.Unavailable; }
    }

    public StartupState SetEnabled(bool enabled)
    {
        var before = Read();
        if (before is StartupState.Unavailable or StartupState.Conflict ||
            before == (enabled ? StartupState.Enabled : StartupState.Disabled)) return before;
        try
        {
            if (!enabled) File.Delete(Shortcut);
            else
            {
                Directory.CreateDirectory(directory);
                var temp = Directory.CreateTempSubdirectory("CodexDaily-");
                var pending = Path.Combine(temp.FullName, FileName);
                try
                {
                    WithLink(pending, link =>
                    {
                        link.TargetPath = executable;
                        link.Arguments = Arguments;
                        link.WorkingDirectory = Path.GetDirectoryName(executable);
                        link.Description = Description;
                        link.Save();
                    });
                    if (Inspect(pending) != StartupState.Enabled || Read() != before) return Read();
                    File.Move(pending, Shortcut, overwrite: before == StartupState.OtherInstallation);
                }
                finally
                {
                    File.Delete(pending);
                    temp.Delete();
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { /* Report the actual state after a failed write. */ }
        return Read();
    }

    private StartupState Inspect(string path)
    {
        var result = StartupState.Conflict;
        WithLink(path, link =>
        {
            string target = link.TargetPath;
            string args = link.Arguments;
            if ((string)link.Description != Description ||
                !string.Equals(Path.GetFileName(target), "CodexDaily.exe", StringComparison.OrdinalIgnoreCase) ||
                !args.StartsWith("--autostart --codex-home ", StringComparison.Ordinal)) return;
            result = string.Equals(target, executable, StringComparison.OrdinalIgnoreCase)
                && string.Equals((string)link.WorkingDirectory, Path.GetDirectoryName(executable), StringComparison.OrdinalIgnoreCase)
                && string.Equals(args, Arguments, StringComparison.OrdinalIgnoreCase)
                ? StartupState.Enabled : StartupState.OtherInstallation;
        });
        return result;
    }

    private static void WithLink(string path, Action<dynamic> action)
    {
        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        try
        {
            object link = ((dynamic)shell).CreateShortcut(path);
            try { action(link); }
            finally { Marshal.FinalReleaseComObject(link); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }
}
