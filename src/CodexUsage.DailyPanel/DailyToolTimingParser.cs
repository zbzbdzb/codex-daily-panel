using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexUsage.Core;
using CodexUsage.Daily;

namespace CodexUsage.DailyPanel;

internal readonly record struct DailySourceEvidence(StatsEvent Event, string? TimingText = null,
    UsageLabels.RequestHint Hint = default, ReadOnlyMemory<byte> TimingBytes = default)
{
    // A packed digest refers to the immutable page, never to the reader's buffer.
    // Ordinary totals and tool pairing need the call ID, not the raw-line proof.
    internal bool HasTimingDigest => TimingText is not null || !TimingBytes.IsEmpty;
    internal string? RawTimingDigest => TimingText ?? (TimingBytes.IsEmpty ? null : Convert.ToHexString(TimingBytes.Span));

    public bool Equals(DailySourceEvidence other) =>
        Event == other.Event && Hint == other.Hint && RawTimingDigest == other.RawTimingDigest;
    public override int GetHashCode() => HashCode.Combine(Event, Hint, RawTimingDigest);
}

/// <summary>Projects timing and abort facts with hashed identities. Active-turn tracking is
/// independent of token parser context, which late usage corrections can move to an older turn.</summary>
internal sealed class DailyToolTimingParser(string sourceKey)
{
    private const int MaximumTrackedTurns = 128;
    // Turns at the latest start timestamp, including any observed ends.
    private readonly Dictionary<string, DateTimeOffset?> _turnEnds = new(StringComparer.Ordinal);
    private string _session = sourceKey;
    private DateTimeOffset? _latestStart;
    private bool _lifecycleUncertain;
    private bool _cohortOverflow;
    internal string SessionKey => _session;

    // This source-local fact is normalized before aggregation and coverage hashing.
    internal sealed record InferredTool(string SessionKey, string? TurnKey, string CallKey, DailyToolPhase Phase,
        DateTimeOffset Timestamp, DateTimeOffset Start, bool Overflow, string? DeclaredTurn = null)
        : StatsEvent(SessionKey, Timestamp);

    internal enum AbortProblem { None, MissingTurn, Malformed }

    // Only bypass the frozen counter parser for unambiguous, non-statistical
    // envelopes. A substring is a cheap prefilter, never proof of a row's type.
    // The JsonDocument borrows the reader buffer until this method returns.
    internal static bool TryProjectBody(ReadOnlyMemory<byte> bytes, UsageLabels labels,
        DailyToolTimingParser? timing, out IReadOnlyList<StatsEvent> events)
    {
        events = [];
        var prefix = bytes.Span[..Math.Min(256, bytes.Length)];
        if (bytes.Length < 4096 && (prefix.IndexOf("\"token_usage_record\""u8) >= 0
            || prefix.IndexOf("\"token_count\""u8) >= 0)) return false;
        byte[]? scratch = null;
        try
        {
            var envelope = bytes;
            if (bytes.Length > 8192)
            {
                scratch = ArrayPool<byte>.Shared.Rent(4096);
                var written = ReadEnvelope(bytes.Span, scratch);
                if (written > 0) envelope = scratch.AsMemory(0, written);
            }
            using var document = JsonDocument.Parse(envelope);
            var root = document.RootElement;
            if (!Unique(root) || Text(root, "type") is not { } outer) return false;
            var payload = Field(root, "payload");
            var inner = Text(payload, "type");
            switch (outer)
            {
                case "response_item":
                    if (timing is not null) events = timing.ParseElement(root, [], "", out _);
                    return true;
                case "turn_context":
                    if (payload.ValueKind == JsonValueKind.Object && bytes.Span.IndexOf("\"turn_context\""u8) >= 0)
                        labels.ReadContext(payload);
                    return true;
                case "event_msg":
                    // Decode every key just as EventParser does. A prefix-only
                    // mismatch can hide an invalid escape later in the name.
                    if (payload.ValueKind != JsonValueKind.Object ||
                        payload.EnumerateObject().Count(p => p.Name == "type") != 1) return false;
                    if (inner is null or "task_aborted" or "turn_aborted") return false;
                    break;
            }
            // Keep the frozen EventParser and the lifecycle parser authoritative
            // for every kind they consume, in either supported envelope.
            var kind = outer == "event_msg" ? inner : outer;
            return kind is not ("session_meta" or "token_usage_record" or "token_count" or "task_started" or "task_complete");
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            // Preserve the ordinary parser's malformed row and coverage semantics.
        }
        finally
        {
            if (scratch is not null) ArrayPool<byte>.Shared.Return(scratch, clearArray: true);
        }
        return false;
    }

    // Utf8JsonReader.Skip validates nested values without building a JSON index
    // proportional to the size of the conversation. Preserve every envelope key
    // (including duplicates) and every field used for timing or turn labels.
    // Counter and lifecycle rows still go to the original, unmodified parser.
    private static int ReadEnvelope(ReadOnlySpan<byte> input, Span<byte> target)
    {
        var reader = new Utf8JsonReader(input);
        int copied = 0, written = 0;
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth is not (1 or 2)) continue;
            if (reader.CurrentDepth == 1 && reader.ValueTextEquals("payload"u8)) continue;
            bool needed = reader.ValueTextEquals("type"u8) || reader.ValueTextEquals("timestamp"u8)
                || reader.ValueTextEquals("turn_id"u8) || reader.ValueTextEquals("schema_version"u8)
                || reader.ValueTextEquals("call_id"u8) || reader.ValueTextEquals("root_turn_id"u8)
                || reader.ValueTextEquals("cwd"u8) || reader.ValueTextEquals("model"u8);
            if (!reader.Read()) return 0;
            int start = (int)reader.TokenStartIndex;
            reader.Skip();
            if (needed || reader.BytesConsumed - start <= 32) continue;
            var part = input[copied..start];
            if (part.Length >= target.Length - written) return 0;
            part.CopyTo(target[written..]);
            written += part.Length;
            target[written++] = (byte)'0';
            copied = (int)reader.BytesConsumed;
        }
        if (!input[copied..].TryCopyTo(target[written..])) return 0;
        return written + input.Length - copied;
    }

    // Matches EventParser.Key("daily-raw-timing", session, line), including its
    // UTF-16 length prefix. The full tool output never needs a second encoding.
    internal static string TimingDigest(string session, ReadOnlySpan<byte> bytes, int chars)
    {
        const string kind = "daily-raw-timing";
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"{kind.Length}:{kind}{session.Length}:{session}{chars}:"));
        hash.AppendData(bytes);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public IReadOnlyList<StatsEvent> Parse(string line, IReadOnlyList<StatsEvent> statistics,
        string abortSessionKey, out AbortProblem problem)
    {
        problem = AbortProblem.None;
        try
        {
            using var document = JsonDocument.Parse(line.TrimStart('\uFEFF'), new JsonDocumentOptions { MaxDepth = 64 });
            return ParseElement(document.RootElement, statistics, abortSessionKey, out problem);
        }
        catch (JsonException) { return SessionUnavailable(DateTimeOffset.MinValue); }
        catch (InvalidOperationException) { return SessionUnavailable(DateTimeOffset.MinValue); }
    }

    private IReadOnlyList<StatsEvent> ParseElement(JsonElement root, IReadOnlyList<StatsEvent> statistics,
        string abortSessionKey, out AbortProblem problem)
    {
        problem = AbortProblem.None;
        string? outer = Text(root, "type");
        var payload = Field(root, "payload");
        string? kind = Text(payload, "type");
        if (outer == "session_meta")
        {
            var metadata = statistics.OfType<MetadataEvent>().SingleOrDefault();
            // Invalid metadata can change session identity, so it has no reliable turn scope.
            if (metadata is null) return SessionUnavailable(DateTimeOffset.MinValue);
            if (_session != metadata.SessionKey)
            {
                _turnEnds.Clear();
                _latestStart = null;
                _lifecycleUncertain = false;
                _cohortOverflow = false;
            }
            _session = metadata.SessionKey;
            return [];
        }
        bool abort = (outer is null or "event_msg") && kind is ("task_aborted" or "turn_aborted");
        if (!abort && outer is not ("response_item" or "event_msg")) return [];
        if (outer == "event_msg" && !abort && kind is not ("task_started" or "task_complete")) return [];
        if ((abort && outer is null) || !Unique(root) || !Unique(payload)
            || !HasSupportedVersion(root) || !HasSupportedVersion(payload))
        {
            if (abort) problem = AbortProblem.Malformed;
            _lifecycleUncertain |= abort || outer == "event_msg";
            // Ambiguous envelope/schema can conceal ownership outside the current active turn.
            return SessionUnavailable(Time(root));
        }
        var time = abort ? AbortTime(root) : Time(root);
        if (outer == "event_msg")
        {
            string? turn = Hash(payload, "turn_id", "turn");
            if (turn is null || time == DateTimeOffset.MinValue)
            {
                if (abort) problem = time == DateTimeOffset.MinValue ? AbortProblem.Malformed : AbortProblem.MissingTurn;
                _lifecycleUncertain = true;
                // A lifecycle row without identity/time may refer to any turn in this session.
                return SessionUnavailable(time);
            }
            if (kind == "task_started")
            {
                if (_latestStart is { } latest && time < latest)
                {
                    // A late historical start cannot move the current lifecycle backwards.
                    return SessionUnavailable(time);
                }
                if (_latestStart is null || time > _latestStart)
                {
                    // Root-turn starts are successors: an older turn may have no completion
                    // after compaction/interruption. Same-time distinct starts remain ambiguous.
                    _turnEnds.Clear();
                    _latestStart = time;
                    _cohortOverflow = false;
                }
                if (_turnEnds.Count >= MaximumTrackedTurns && !_turnEnds.ContainsKey(turn))
                {
                    _cohortOverflow = true;
                    return [];
                }
                _turnEnds.TryAdd(turn, null);
            }
            else
            {
                // Retain the latest eligible end for this turn so delayed
                // tools are checked at their own timestamps. Preserve raw
                // terminal facts for aggregation, including conflicts.
                if (_latestStart is { } started && time >= started
                    && _turnEnds.TryGetValue(turn, out var priorEnd) && (priorEnd is null || time > priorEnd.Value))
                    _turnEnds[turn] = time;
                if (abort) return [new DailyTurnAbortedEvent(abortSessionKey, turn, time)];
            }
            return [];
        }
        if (kind is "message" or "agent_message" or "additional_tools" or "reasoning" or "compaction" or "compaction_summary") return [];
        bool call = kind is "function_call" or "custom_tool_call";
        bool result = kind is "function_call_output" or "custom_tool_call_output";
        // Future/unknown item kinds may introduce tool ownership rules we cannot interpret.
        if (!call && !result) return SessionUnavailable(time);
        // A delayed historical tool row cannot inherit the current turn's identity, even
        // when it is the only active turn. Its original owner is no longer established.
        if (_latestStart is { } latestStart && time < latestStart) return SessionUnavailable(time);
        string family = kind!.StartsWith("custom_", StringComparison.Ordinal) ? "custom" : "function";
        string? callKey = Text(payload, "call_id") is { } callId ? EventParser.Key("tool-call", family, callId) : null;
        string? payloadTurn = Hash(payload, "turn_id", "turn");
        string? rootTurn = Hash(root, "turn_id", "turn");
        string? explicitTurn = payloadTurn ?? rootTurn;
        bool malformedTurn = Field(payload, "turn_id").ValueKind != JsonValueKind.Undefined && payloadTurn is null
            || Field(root, "turn_id").ValueKind != JsonValueKind.Undefined && rootTurn is null
            || rootTurn is not null && payloadTurn is not null && rootTurn != payloadTurn;
        var phase = call ? DailyToolPhase.Call : DailyToolPhase.Result;
        if (!_lifecycleUncertain && !malformedTurn && explicitTurn is null
            && callKey is not null && time != DateTimeOffset.MinValue && _latestStart is { } inferredStart)
        {
            var inferredOwner = _cohortOverflow ? null : UniqueOwnerAt(time);
            return [new InferredTool(_session, inferredOwner, callKey, phase, time, inferredStart, _cohortOverflow)];
        }
        string? turnKey = explicitTurn ?? UniqueOwnerAt(time);
        bool knownTurn = !_lifecycleUncertain && !malformedTurn && turnKey is not null
            && _turnEnds.TryGetValue(turnKey, out var end) && (end is null || time <= end.Value);
        if (!knownTurn || callKey is null || time == DateTimeOffset.MinValue)
        {
            // Only bad call/time data with otherwise proven ownership can be limited to one turn.
            if (_cohortOverflow && !_lifecycleUncertain && !malformedTurn && explicitTurn is not null
                && _latestStart is { } groupStart && callKey is not null && time != DateTimeOffset.MinValue)
                return [new InferredTool(_session, null, callKey, phase, time, groupStart, true, explicitTurn)];
            return knownTurn ? TurnUnavailable(time, turnKey!) : SessionUnavailable(time);
        }
        return [new DailyToolEvent(_session, turnKey, callKey, phase, time)];
    }

    private string? UniqueOwnerAt(DateTimeOffset time)
    {
        string? owner = null;
        foreach (var (turn, end) in _turnEnds)
        {
            // Equal timestamps do not establish which event happened first.
            if (end is { } ended && ended < time) continue;
            if (owner is not null) return null;
            owner = turn;
        }
        return owner;
    }

    internal static IEnumerable<DailySourceEvidence> ProjectOwnership(IReadOnlyList<DailySourceEvidence> retained,
        DateTimeOffset now, out DateTimeOffset? nextChange)
    {
        nextChange = null;
        if (!retained.Any(row => row.Event is InferredTool)) return retained;

        // The input is one physical source's retained events. Never join
        // ambiguous tool ownership across files or resurrect discarded history.
        var lifecycle = retained.Select(row => row.Event)
            .Where(row => row is StartEvent or CompletionEvent or DailyTurnAbortedEvent);
        nextChange = lifecycle.Where(row => row.Timestamp > now).Select(row => (DateTimeOffset?)row.Timestamp).Min();
        var observed = lifecycle.Where(row => row.Timestamp <= now).ToArray();
        var starts = observed.OfType<StartEvent>().GroupBy(row => (row.SessionKey, row.Timestamp))
            .ToDictionary(group => group.Key, group => group.Select(row => row.TurnKey).Distinct().ToArray());
        var startTimes = starts.Keys.GroupBy(key => key.SessionKey, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(key => key.Timestamp).Order().ToArray(), StringComparer.Ordinal);
        var ends = observed.OfType<CompletionEvent>().Select(row => (row.SessionKey, row.TurnKey, row.Timestamp))
            .Concat(observed.OfType<DailyTurnAbortedEvent>().Select(row => (row.SessionKey, row.TurnKey, row.Timestamp)))
            .GroupBy(row => (row.SessionKey, row.TurnKey)).ToDictionary(group => group.Key, group => group.Max(row => row.Timestamp));
        // Ownership is determined by the small lifecycle index above. Do not
        // pin two dictionaries keyed by every historical call and result.
        return ProjectedRows();

        string? Owner(InferredTool tool, out DateTimeOffset? groupStart)
        {
            groupStart = null;
            if (!startTimes.TryGetValue(tool.SessionKey, out var times)) return null;
            var index = Array.BinarySearch(times, tool.Timestamp);
            if (index < 0) index = ~index - 1;
            if (index < 0) return null;
            groupStart = times[index];
            if (groupStart != tool.Start || !starts.TryGetValue((tool.SessionKey, tool.Start), out var turns))
                return null;
            bool CanOwn(string turn) => !ends.TryGetValue((tool.SessionKey, turn), out var end)
                || end < tool.Start || end >= tool.Timestamp;
            if (tool.DeclaredTurn is { } declared)
                return turns.Contains(declared) && CanOwn(declared) ? declared : null;
            if (tool.Overflow || turns.Length > MaximumTrackedTurns) return null;
            string? owner = null;
            foreach (var turn in turns)
            {
                if (!CanOwn(turn)) continue;
                if (owner is not null) return null;
                owner = turn;
            }
            return tool.TurnKey is null || tool.TurnKey == owner ? owner : null;
        }

        IEnumerable<DailySourceEvidence> ProjectedRows()
        {
            foreach (var row in retained)
            {
                if (row.Event is not InferredTool tool) yield return row;
                else if (Owner(tool, out var groupStart) is { } owner)
                    yield return row with { Event = new DailyToolEvent(tool.SessionKey, owner, tool.CallKey, tool.Phase, tool.Timestamp) };
                else
                {
                    var start = starts.ContainsKey((tool.SessionKey, tool.Start)) ? tool.Start : (DateTimeOffset?)null;
                    var unavailable = new DailyTimingUnavailableEvent(tool.SessionKey, null, tool.Timestamp, start, tool.CallKey)
                        { ToolPhase = tool.Phase };
                    yield return row with { Event = unavailable };
                    if (start is not null && groupStart is { } actualStart && actualStart != start)
                        yield return row with { Event = unavailable with { StartTimestamp = actualStart } };
                }
            }
        }
    }

    private IReadOnlyList<StatsEvent> SessionUnavailable(DateTimeOffset time) =>
        [new DailyTimingUnavailableEvent(_session, null, time)];
    private IReadOnlyList<StatsEvent> TurnUnavailable(DateTimeOffset time, string turn) =>
        [new DailyTimingUnavailableEvent(_session, turn, time)];
    private static JsonElement Field(JsonElement node, string name) => node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) ? value : default;
    private static string? Text(JsonElement node, string name) => Field(node, name) is var field && field.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(field.GetString()) ? field.GetString() : null;
    private static string? Hash(JsonElement node, string name, string category) => Text(node, name) is { } value ? EventParser.Key(category, value) : null;
    private static DateTimeOffset Time(JsonElement root) => Text(root, "timestamp") is { } text
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : DateTimeOffset.MinValue;
    private static DateTimeOffset AbortTime(JsonElement root) => Field(root, "timestamp") is { ValueKind: JsonValueKind.String } timestamp
        && timestamp.TryGetDateTimeOffset(out _) ? Time(root) : DateTimeOffset.MinValue;
    private static bool Unique(JsonElement node) => node.ValueKind == JsonValueKind.Object
        && node.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() == node.EnumerateObject().Count();
    private static bool HasSupportedVersion(JsonElement node) => Field(node, "schema_version") is var value
        && (value.ValueKind == JsonValueKind.Undefined || value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) && n == 1
            || value.ValueKind == JsonValueKind.String && value.GetString() == "1");
}
