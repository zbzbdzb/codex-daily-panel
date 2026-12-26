using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CodexUsage.Core;
using CodexUsage.Daily;

namespace CodexUsage.DailyPanel;

// Optional display names are read only when the analysis view is open. Never use
// prompt text as a title and never write names back to Codex or to usage exports.
internal static class ConversationIndex
{
    internal static async Task<IReadOnlyDictionary<string, string>> ReadAsync(string home, CancellationToken token)
    {
        var names = new Dictionary<string, (DateTimeOffset Time, string Name)>(StringComparer.Ordinal);
        try
        {
            var path = Path.Combine(home, "session_index.jsonl");
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                return new Dictionary<string, string>();
            using var reader = new DailyLogReader(path);
            void Parse(string line)
            {
                try
                {
                    using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 8 });
                    var data = doc.RootElement;
                    if (data.ValueKind != JsonValueKind.Object || UsageLabels.Field(data, "id") is not { } id
                        || UsageLabels.DisplayText(UsageLabels.Field(data, "thread_name"), 160) is not { } title
                        || !DateTimeOffset.TryParse(UsageLabels.Field(data, "updated_at"), CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal, out var time)) return;
                    var key = EventParser.Key("session", id);
                    if (!names.TryGetValue(key, out var last) || time >= last.Time) names[key] = (time, title);
                }
                catch (Exception error) when (error is JsonException or InvalidOperationException) { }
            }
            var stop = info.Length;
            while (reader.Offset < stop)
            {
                var batch = await reader.ReadAvailableAsync(Parse, token).ConfigureAwait(false);
                if (!batch.HasMore || batch.BytesRead == 0 || batch.ResetDetected) break;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or System.Security.SecurityException)
        { }
        return names.ToDictionary(x => x.Key, x => x.Value.Name, StringComparer.Ordinal);
    }
}

// User-entered aliases live beside preferences, independently of titles and logs.
// A missing file is normal. A damaged one must not be overwritten automatically.
internal sealed class ProjectMappings(string directory)
{
    private const int Limit = 256 * 1024;
    private readonly string _path = Path.Combine(directory, "projects.json");
    private sealed record Data(int Version, ProjectRule[] Rules);

    internal static ProjectRule[]? Validate(IEnumerable<ProjectRule> input)
    {
        var rows = new List<ProjectRule>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in input)
        {
            if (rows.Count >= 512 || rule is null || ProjectRule.Normalize(rule.Directory) is not { } clean
                || !seen.Add(ProjectRule.Key(clean)) || string.IsNullOrWhiteSpace(rule.Name)
                || rule.Name.Length > 64 || UsageLabels.DisplayText(rule.Name, 64) is not { } name)
                return null;
            rows.Add(new(clean, name));
        }
        return rows.ToArray();
    }

    internal IReadOnlyList<ProjectRule>? Read()
    {
        try
        {
            var info = new FileInfo(_path);
            if (info.Exists && ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > Limit)) return null;
            using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length > Limit) return null;
            var data = JsonSerializer.Deserialize<Data>(file);
            return data is { Version: 1, Rules: not null } ? Validate(data.Rules) : null;
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException
            or System.Security.SecurityException or InvalidOperationException)
        { return null; }
    }

    internal bool Save(IEnumerable<ProjectRule> rows)
    {
        var values = Validate(rows);
        if (values is null || Read() is null) return false;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Data(1, values));
        if (bytes.Length > Limit) return false;
        var folder = Path.GetDirectoryName(_path)!;
        var temp = Path.Combine(folder, ".projects-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            Directory.CreateDirectory(folder);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temp, _path, true);
            created = false;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return false; }
        finally
        {
            if (created) try { File.Delete(temp); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
    }
}
