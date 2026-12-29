using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using CodexUsage.Core;
using CodexUsage.Daily;

namespace CodexUsage.DailyPanel;

// A monitor normally needs only the aggregate and file cursors between polls.
// Keep the evidence for replay, corrections, clock changes and source loss in
// memory. Reuse complete pages across appends. No log bodies or disk cache.
internal sealed class DailyEvidenceBuffer
{
    private const int PageSize = 512;
    private readonly List<Page> _pages = [];
    private readonly HashSet<int> _changed = [];
    private List<DailySourceEvidence>? _rows = [];
    private int _count;

    internal int Count => _rows?.Count ?? _count;
    internal long PackedPayloadBytes
    {
        get
        {
            long total = 0;
            foreach (var page in _pages) total += page.PayloadBytes;
            return total;
        }
    }
    internal List<DailySourceEvidence> Rows => _rows ??= Expand();

    internal int HintCount { get; private set; }

    internal void Add(DailySourceEvidence row)
    {
        Rows.Add(row);
        if (row.Hint != default) HintCount++;
    }

    internal void Replace(int index, DailySourceEvidence row)
    {
        if (Rows[index].Hint != default) HintCount--;
        Rows[index] = row;
        if (row.Hint != default) HintCount++;
        // The most recent quota is the only in-place update. It can live on a
        // much earlier page than the latest token record.
        int page = index / PageSize;
        if (page < _pages.Count) _changed.Add(page);
    }

    internal void AddHints(UsageLabels labels)
    {
        foreach (var row in Rows)
            if (row.Event is UsageEvent { RequestKey: { } key } && row.Hint != default)
                labels.AddRequest(key, row.Hint);
    }

    internal bool ReleaseRows()
    {
        if (_rows is not { Count: >= 64 } rows) return false;
        if (_count % PageSize != 0 && _count != rows.Count) _pages.RemoveAt(_pages.Count - 1);
        // A backlog may update a quota hundreds of times in a single read.
        // Encode the last value once, after all updates to this page.
        foreach (int page in _changed)
            if (page < _pages.Count) _pages[page] = new Page(rows, page * PageSize);
        _changed.Clear();
        for (int i = _pages.Count * PageSize; i < rows.Count; i += PageSize)
            _pages.Add(new Page(rows, i));
        _count = rows.Count;
        _rows = null;
        return true;
    }

    internal void Clear()
    {
        _count = 0;
        HintCount = 0;
        _pages.Clear();
        _changed.Clear();
        _rows = [];
    }

    private List<DailySourceEvidence> Expand()
    {
        // The first new row after expansion must not double a whole rollout.
        var result = new List<DailySourceEvidence>(_count + PageSize);
        foreach (var page in _pages) page.Read(result);
        return result;
    }

    // Common events consist of repeated session/turn keys, complete SHA-256
    // identities and mostly small counters. Keep uncommon records directly.
    // Null values, signed counters, original offsets and input order all matter.
    private sealed class Page
    {
        private enum Kind : byte { Other, Usage, Inferred, Tool }
        private readonly byte[] _data;
        private readonly int _expandedLength;
        private readonly byte[] _identities;
        internal int PayloadBytes => _data.Length + _identities.Length;
        private readonly string[] _names;
        private readonly DailySourceEvidence[] _other;

        internal Page(List<DailySourceEvidence> rows, int start)
        {
            // Repeated fields compress well. Full-width hashes do not, and
            // timing evidence may reference them after decoding has finished.
            using var stream = new MemoryStream(PageSize * 48);
            using var identities = new MemoryStream(PageSize * 64);
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            var names = new Dictionary<string, int>(StringComparer.Ordinal);
            var calls = new Dictionary<string, int>(StringComparer.Ordinal);
            DateTimeOffset time = default, startTime = default;
            var other = new List<DailySourceEvidence>();
            var end = Math.Min(rows.Count, start + PageSize);
            for (int i = start; i < end; i++)
            {
                var row = rows[i];
                switch (row.Event)
                {
                    case UsageEvent use:
                        writer.Write((byte)Kind.Usage);
                        Name(use.SessionKey); Name(use.TurnKey); Name(use.RootTurnKey);
                        Digest(use.RequestKey); Time(use.Timestamp, ref time); writer.Write(use.Legacy);
                        writer.Write(use.Ordinal.HasValue);
                        if (use.Ordinal is { } ordinal) writer.Write7BitEncodedInt64(ordinal);
                        Vector(use.Usage); Vector(use.TurnSnapshot); Vector(use.ThreadSnapshot);
                        Digest(row.Hint.Response); Name(row.Hint.Model);
                        break;
                    case DailyToolTimingParser.InferredTool inferred:
                        writer.Write((byte)Kind.Inferred);
                        Name(inferred.SessionKey); Name(inferred.TurnKey); Call(inferred.CallKey);
                        writer.Write((byte)inferred.Phase); Time(inferred.Timestamp, ref time); Time(inferred.Start, ref startTime);
                        writer.Write(inferred.Overflow); Name(inferred.DeclaredTurn);
                        Digest(row.RawTimingDigest);
                        break;
                    case DailyToolEvent tool:
                        writer.Write((byte)Kind.Tool);
                        Name(tool.SessionKey); Name(tool.TurnKey); Call(tool.CallKey);
                        writer.Write((byte)tool.Phase); Time(tool.Timestamp, ref time); Digest(row.RawTimingDigest);
                        break;
                    default:
                        writer.Write((byte)Kind.Other);
                        other.Add(row);
                        break;
                }
            }
            _data = Pack(stream.GetBuffer().AsSpan(0, (int)stream.Length), out _expandedLength);
            _identities = identities.ToArray();
            _names = new string[names.Count];
            foreach (var (text, index) in names) _names[index - 1] = text;
            _other = other.ToArray();

            void Name(string? text)
            {
                if (text is null) { writer.Write7BitEncodedInt(0); return; }
                if (!names.TryGetValue(text, out var id)) names.Add(text, id = names.Count + 1);
                writer.Write7BitEncodedInt(id);
            }
            void Digest(string? value)
            {
                writer.Write(value is not null);
                if (value is null) return;
                Span<byte> bytes = stackalloc byte[32];
                if (value.Length != 64 || Convert.FromHexString(value, bytes, out _, out var written)
                    != System.Buffers.OperationStatus.Done || written != bytes.Length)
                    throw new InvalidDataException("Unexpected internal identity.");
                identities.Write(bytes);
            }
            // Calls and results normally share an identity within one page.
            // 0 introduces a new digest (including null), positive values
            // refer to a preceding non-null call identity on this page.
            void Call(string? key)
            {
                if (key is not null && calls.TryGetValue(key, out int id)) { writer.Write7BitEncodedInt(id); return; }
                writer.Write7BitEncodedInt(0);
                Digest(key);
                if (key is not null) calls.Add(key, calls.Count + 1);
            }
            void Time(DateTimeOffset value, ref DateTimeOffset previous)
            {
                if (previous.Offset != value.Offset)
                {
                    writer.Write7BitEncodedInt64(0);
                    writer.Write(value.Ticks);
                    writer.Write((short)value.Offset.TotalMinutes);
                }
                else
                {
                    // Signed tick deltas preserve late and sub-millisecond rows.
                    long delta = value.Ticks - previous.Ticks;
                    writer.Write7BitEncodedInt64(1 + ((delta << 1) ^ (delta >> 63)));
                }
                previous = value;
            }
            void Vector(TokenVector? v)
            {
                if (v is null) { writer.Write((byte)0); return; }
                bool exact = v.Input is >= 0 && v.Output is >= 0 && v.Total is >= 0 && v.Total - v.Output == v.Input;
                writer.Write((byte)(32 | (v.Input.HasValue ? 1 : 0) | (v.CachedInput.HasValue ? 2 : 0)
                    | (v.Output.HasValue ? 4 : 0) | (v.ReasoningOutput.HasValue ? 8 : 0) | (exact ? 64 : v.Total.HasValue ? 16 : 0)));
                if (v.Input is { } input) writer.Write7BitEncodedInt64(input);
                if (v.CachedInput is { } cached) writer.Write7BitEncodedInt64(cached);
                if (v.Output is { } output) writer.Write7BitEncodedInt64(output);
                if (v.ReasoningOutput is { } reasoning) writer.Write7BitEncodedInt64(reasoning);
                if (!exact && v.Total is { } total) writer.Write7BitEncodedInt64(total);
            }
        }

        private static byte[] Pack(ReadOnlySpan<byte> values, out int expandedLength)
        {
            expandedLength = 0;
            if (values.Length < 2048) return values.ToArray();
            var scratch = ArrayPool<byte>.Shared.Rent(values.Length);
            try
            {
                if (!BrotliEncoder.TryCompress(values, scratch, out int used, quality: 2, window: 16)
                    || used >= values.Length - values.Length / 8) return values.ToArray();
                expandedLength = values.Length;
                return scratch.AsSpan(0, used).ToArray();
            }
            finally { ArrayPool<byte>.Shared.Return(scratch, clearArray: true); }
        }

        internal void Read(List<DailySourceEvidence> result)
        {
            if (_expandedLength == 0) { Decode(result, _data, _data.Length); return; }
            var scratch = ArrayPool<byte>.Shared.Rent(_expandedLength);
            try
            {
                if (!BrotliDecoder.TryDecompress(_data, scratch, out int size) || size != _expandedLength)
                    throw new InvalidDataException("Invalid evidence page.");
                Decode(result, scratch, size);
            }
            finally { ArrayPool<byte>.Shared.Return(scratch, clearArray: true); }
        }

        private void Decode(List<DailySourceEvidence> result, byte[] values, int length)
        {
            using var stream = new MemoryStream(values, 0, length, writable: false);
            using var reader = new BinaryReader(stream);
            int other = 0, identityOffset = 0;
            var calls = new List<string>();
            DateTimeOffset time = default, startTime = default;
            while (stream.Position < stream.Length)
            {
                switch ((Kind)reader.ReadByte())
                {
                    case Kind.Usage:
                        var session = Name()!;
                        var turn = Name();
                        var root = Name();
                        var request = Digest();
                        var at = Time(ref time);
                        bool legacy = reader.ReadBoolean();
                        long? ordinal = reader.ReadBoolean() ? reader.Read7BitEncodedInt64() : null;
                        result.Add(new(new UsageEvent(session, turn, root, request, at, ordinal, Vector(), Vector(), Vector(), legacy),
                            Hint: new(Digest(), Name())));
                        break;
                    case Kind.Inferred:
                        result.Add(new(new DailyToolTimingParser.InferredTool(Name()!, Name(), Call()!,
                            (DailyToolPhase)reader.ReadByte(), Time(ref time), Time(ref startTime), reader.ReadBoolean(), Name()),
                            TimingBytes: DigestBytes()));
                        break;
                    case Kind.Tool:
                        result.Add(new(new DailyToolEvent(Name()!, Name(), Call(), (DailyToolPhase)reader.ReadByte(), Time(ref time)),
                            TimingBytes: DigestBytes()));
                        break;
                    case Kind.Other: result.Add(_other[other++]); break;
                    default: throw new InvalidDataException("Invalid evidence kind.");
                }
            }
            if (identityOffset != _identities.Length || other != _other.Length)
                throw new InvalidDataException("Incomplete evidence page.");

            string? Name() => reader.Read7BitEncodedInt() is var id && id != 0 ? _names[id - 1] : null;
            ReadOnlyMemory<byte> DigestBytes()
            {
                if (!reader.ReadBoolean()) return default;
                var bytes = _identities.AsMemory(identityOffset, 32);
                identityOffset += bytes.Length;
                return bytes;
            }
            string? Digest() => DigestBytes() is { IsEmpty: false } bytes ? Convert.ToHexString(bytes.Span) : null;
            string? Call()
            {
                int id = reader.Read7BitEncodedInt();
                if (id != 0) return calls[id - 1];
                var key = Digest();
                if (key is not null) calls.Add(key);
                return key;
            }
            DateTimeOffset Time(ref DateTimeOffset previous)
            {
                long encoded = reader.Read7BitEncodedInt64() - 1;
                return previous = encoded < 0 ? new(reader.ReadInt64(), TimeSpan.FromMinutes(reader.ReadInt16()))
                    : previous.AddTicks((encoded >> 1) ^ -(encoded & 1));
            }
            TokenVector? Vector()
            {
                var mask = reader.ReadByte();
                long? Value(int bit) => (mask & bit) != 0 ? reader.Read7BitEncodedInt64() : null;
                if (mask == 0) return null;
                long? input = Value(1), cached = Value(2), output = Value(4), reasoning = Value(8);
                return new(input, cached, output, reasoning, (mask & 64) != 0 ? input + output : Value(16));
            }
        }
    }
}
