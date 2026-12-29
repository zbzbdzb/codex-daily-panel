using System.Text;
using System.Text.Json;
using CodexUsage.Core;

namespace CodexUsage.Daily;

// Optional classifiers. They have no authority to create, alter or timestamp usage.
// Values are kept in memory, never attached to a serialized snapshot.
public sealed class UsageLabels
{
    private readonly Dictionary<string, RequestHint> _requests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, string, string), TurnHint> _contexts = [];
    private string? _owner;
    private string? _inheritedParent;
    internal readonly record struct RequestHint(string? Response, string? Model);
    private readonly record struct TurnHint(string? Directory, string? Model);
    internal readonly record struct Match(string? Response, string? Directory, string? Model,
        bool Inferred, bool FallbackDirectory);

    public void Session(string key, string? directory)
    {
        var clean = ProjectRule.Normalize(directory);
        if (clean is null) return;
        if (_sessions.TryGetValue(key, out var existing)) clean = Agree(existing, clean, true);
        _sessions[key] = clean;
    }

    public void Context(string session, string turn, string rootTurn, string? directory, string? model)
    {
        var key = (session, turn, rootTurn);
        var clean = new TurnHint(ProjectRule.Normalize(directory), DisplayText(model, 96));
        AddContext(key, clean);
    }

    public void Request(string request, string? responseKey, string? model) =>
        AddRequest(request, new(responseKey, DisplayText(model, 96)));

    private static string? Agree(string? a, string? b, bool path = false) =>
        a is null ? b : b is null ? a : (path ? ProjectRule.Same(a, b) : a == b) ? a : "";

    private void AddContext((string, string, string) id, TurnHint value)
    {
        if (_contexts.TryGetValue(id, out var old))
            value = new(Agree(old.Directory, value.Directory, true), Agree(old.Model, value.Model));
        _contexts[id] = value;
    }

    internal void AddRequest(string id, RequestHint value)
    {
        if (_requests.TryGetValue(id, out var old))
            value = new(Agree(old.Response, value.Response), Agree(old.Model, value.Model));
        _requests[id] = value;
    }

    internal static UsageLabels Merge(IEnumerable<UsageLabels> inputs, int requestCapacity = 0)
    {
        var all = new UsageLabels();
        all._requests.EnsureCapacity(requestCapacity);
        foreach (var item in inputs)
        {
            foreach (var (key, value) in item._sessions)
                all._sessions[key] = Agree(all._sessions.GetValueOrDefault(key), value, true);
            foreach (var (key, value) in item._contexts) all.AddContext(key, value);
            foreach (var (key, value) in item._requests) all.AddRequest(key, value);
        }
        return all;
    }

    internal Match Resolve(UsageEvent row)
    {
        var request = _requests.GetValueOrDefault(row.RequestKey!);
        var turn = _contexts.GetValueOrDefault((row.SessionKey, row.TurnKey!, row.RootTurnKey!));
        var dir = turn.Directory ?? _sessions.GetValueOrDefault(row.SessionKey);
        var model = request.Model ?? turn.Model;
        return new(NonEmpty(request.Response), NonEmpty(dir), NonEmpty(model),
            request.Model is null && NonEmpty(model) is not null, turn.Directory is null && NonEmpty(dir) is not null);
    }

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    internal static string? DisplayText(string? value, int limit)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = new StringBuilder(Math.Min(limit, value.Length));
        foreach (var rune in value.EnumerateRunes())
        {
            if (text.Length + rune.Utf16SequenceLength > limit) break;
            if (Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.Format) continue;
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune))
            {
                if (text.Length > 0 && text[^1] != ' ') text.Append(' ');
            }
            else text.Append(rune.ToString());
        }
        return NonEmpty(text.ToString().Trim());
    }

    // The frozen parser deliberately projects only counters. Read those few
    // envelopes with labels here without materializing prompt or tool content.
    internal RequestHint Read(string line, ParseResult parsed)
    {
        if (parsed.Malformed || parsed.Unsupported) return default;
        var meta = parsed.Events.Count > 0 ? parsed.Events[0] as MetadataEvent : null;
        var usage = parsed.Events.Count > 0 ? parsed.Events[0] as UsageEvent : null;
        if (meta is not null)
        {
            // A fork can replay its parent's metadata after its own header. The
            // replay must not steal the child's subsequent turn contexts.
            if (_owner is null && meta.IsChild) _inheritedParent = meta.ParentKey;
            if (meta.SessionKey != _inheritedParent) _owner = meta.SessionKey;
        }
        if (meta is null && usage is not { RequestKey: not null, Legacy: false }
            && (_owner is null || !line.Contains("\"turn_context\"", StringComparison.Ordinal))) return default;
        try
        {
            using var doc = JsonDocument.Parse(line.TrimStart('\uFEFF'));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("payload", out var data)
                || data.ValueKind != JsonValueKind.Object) return default;
            if (meta is not null) Session(meta.SessionKey, Field(data, "cwd"));
            else if (usage?.RequestKey is not null)
            {
                var response = Field(data, "response_id");
                return new(response is null ? null : EventParser.Key("response", response), DisplayText(Field(data, "model"), 96));
            }
            else if (Field(root, "type") == "turn_context") ReadContext(data);
        }
        catch (JsonException) { /* A missing label must not alter accepted requests. */ }
        catch (InvalidOperationException) { /* Malformed UTF-16 in an optional label. */ }
        return default;
    }

    internal void ReadContext(JsonElement data)
    {
        if (_owner is not null && Field(data, "turn_id") is { } turn && Field(data, "root_turn_id") is { } rt)
            Context(_owner, EventParser.Key("turn", turn), EventParser.Key("turn", rt),
                Field(data, "cwd"), Field(data, "model"));
    }

    internal static string? Field(JsonElement data, string name) =>
        data.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
            && field.GetString() is { Length: > 0 } value ? value : null;
}

public sealed record ProjectRule(string Directory, string Name)
{
    // Pure path operations. Never probe a directory supplied by a log.
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 4096 || raw.Any(char.IsControl)) return null;
        string value = raw.Trim();
        if (value.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) value = @"\\" + value[8..];
        else if (value.StartsWith(@"\\?\", StringComparison.Ordinal)) value = value[4..];
        var unix = value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal);
        var separator = unix ? '/' : '\\';
        var path = unix ? value : value.Replace('/', '\\');
        var network = !unix && path.StartsWith(@"\\", StringComparison.Ordinal);
        var drive = !unix && path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';
        if (!unix && !network && !drive) return null;
        var prefix = unix ? "/" : network ? @"\\" : char.ToUpperInvariant(path[0]) + @":\";
        var parts = new List<string>();
        foreach (var part in path[prefix.Length..].Split(separator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count <= (network ? 2 : 0)) return null;
                parts.RemoveAt(parts.Count - 1);
            }
            else if (!unix && part.IndexOfAny(['<', '>', ':', '"', '|', '?', '*']) >= 0) return null;
            else parts.Add(part);
        }
        if (network && parts.Count < 2) return null;
        return prefix + string.Join(separator, parts);
    }

    internal static string Key(string dir) => dir.StartsWith('/') ? dir : dir.ToUpperInvariant();
    internal static bool Same(string a, string b) => Key(a) == Key(b);

    internal bool Covers(string directory)
    {
        var comparison = directory.StartsWith('/') ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return directory.Equals(Directory, comparison)
            || (directory.StartsWith(Directory, comparison) && directory.Length > Directory.Length
                && (Directory[^1] is '\\' or '/' || directory[Directory.Length] is '\\' or '/'));
    }
}
