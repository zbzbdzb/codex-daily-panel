using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CodexUsage.Core;
using CodexUsage.Daily;

namespace CodexUsage.DailyPanel;

// Keep historical identity and usage, but promote files with current events
// to the full reader even when an open writer has not updated the file time.
internal sealed class HistorySources : IDisposable
{
    private readonly Dictionary<string, Archive> _archives = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<StatsEvent> _missing = [];
    private bool _unknownLoss;
    internal bool Incomplete => _unknownLoss || _missing.Count > 0 || _archives.Values.Any(x => x.Incomplete);
    private IEnumerable<StatsEvent> Current => _archives.Values.SelectMany(x => x.Events);
    internal IEnumerable<UsageLabels> Labels => _archives.Values.Select(x => x.Labels);
    internal int HintCount => _archives.Values.Sum(x => x.Buffer.HintCount);
    internal int EventCount => _archives.Values.Sum(x => x.Buffer.Count);
    internal void AddHints(UsageLabels target)
    {
        foreach (var archive in _archives.Values) archive.Buffer.AddHints(target);
    }
    internal void ReleaseRows()
    {
        foreach (var archive in _archives.Values) archive.Buffer.ReleaseRows();
    }
    internal IEnumerable<StatsEvent> Events => Current.Concat(_missing.Where(e => e is MetadataEvent { IsChild: true }));

    private void Retire(Archive archive)
    {
        _missing.UnionWith(archive.Events);
        _unknownLoss |= archive.Incomplete;
    }

    internal void Reconcile(IEnumerable<StatsEvent> live, Dictionary<(string, string), DateTimeOffset> origins)
    {
        if (_missing.Count == 0) return;
        // A resumed file moves to the live reader. Require the same normalized
        // evidence there or in an archive mirror before clearing the warning.
        // Withdraw missing amounts, retaining only original dates and child
        // exclusions in the projection, so a revision cannot move into today.
        _missing.ExceptWith(Current);
        if (_missing.Count != 0) _missing.ExceptWith(live);
        foreach (var row in _missing)
        {
            if (row is not UsageEvent { RequestKey: { } id } use || use.Timestamp == DateTimeOffset.MinValue) continue;
            var key = (use.SessionKey, id);
            if (!origins.TryGetValue(key, out var first) || use.Timestamp < first) origins[key] = use.Timestamp;
        }
    }

    internal async Task<bool> UpdateAsync(List<string> paths, DateTime midnightUtc, List<string> livePaths,
        CancellationToken token)
    {
        var changed = false;
        var retained = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in _archives.Keys.Where(x => !retained.Contains(x)).ToArray())
        {
            var old = _archives[path];
            Retire(old);
            old.Dispose();
            _archives.Remove(path);
            changed = true;
        }
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            if (!_archives.TryGetValue(path, out var file))
            {
                try { _archives[path] = file = new Archive(path, Retire); }
                catch (ArgumentException) { _unknownLoss = true; changed = true; continue; }
                changed = true;
            }
            changed |= await file.ReadAsync(token).ConfigureAwait(false);
            if (file.LatestTurnUtc < midnightUtc) continue;
            // Hand off before the live pass. Reconcile checks that the new reader
            // actually recovered the archived identities, including earlier days.
            Retire(file);
            file.Dispose();
            _archives.Remove(path);
            livePaths.Add(path);
            changed = true;
        }
        return changed;
    }

    public void Dispose()
    {
        foreach (var file in _archives.Values) file.Dispose();
        _archives.Clear();
        _missing.Clear();
        _unknownLoss = false;
    }

    private sealed class Archive : IDisposable
    {
        private readonly DailyLogReader _reader;
        private readonly EventParser _parser = new();
        private SourceContext _context;
        private bool _malformed;
        internal DailyEvidenceBuffer Buffer { get; } = new();
        internal IEnumerable<StatsEvent> Events => Buffer.Rows.Select(x => x.Event);
        internal UsageLabels Labels { get; private set; } = new();
        internal bool Incomplete { get; private set; }
        internal DateTime LatestTurnUtc { get; private set; }

        internal Archive(string path, Action<Archive> retire)
        {
            var key = EventParser.Key("daily-source", path);
            _context = new(key);
            _reader = new(path);
            _reader.ResetDetected += () =>
            {
                retire(this);
                Buffer.Clear();
                LatestTurnUtc = default;
                Labels = new();
                _context = new(key);
                _malformed = false;
            };
        }

        private bool ProjectBody(ReadOnlyMemory<byte> bytes, int chars) =>
            DailyToolTimingParser.TryProjectBody(bytes, Labels, null, out _);

        private void AddLine(string line)
        {
            var parsed = _parser.Parse(line, _context);
            var hint = Labels.Read(line, parsed);
            _malformed |= parsed.Malformed || parsed.Unsupported;
            foreach (var item in parsed.Events)
            {
                if (item is MetadataEvent or UsageEvent { Legacy: false }) Buffer.Add(new(item, Hint: hint));
                if (item is StartEvent or CompletionEvent or UsageEvent { Legacy: false })
                    Observe(item.Timestamp);
            }
            // An abort alone can end yesterday's work after midnight. The core
            // parser doesn't emit it. Use the live parser only for candidate rows.
            if (line.Contains("_aborted", StringComparison.Ordinal))
            {
                var parser = new DailyToolTimingParser(_context.SessionKey);
                foreach (var item in parser.Parse(line, parsed.Events, _context.SessionKey, out _))
                    if (item is DailyTurnAbortedEvent) Observe(item.Timestamp);
            }
        }

        private void Observe(DateTimeOffset time)
        {
            if (time.UtcDateTime > LatestTurnUtc) LatestTurnUtc = time.UtcDateTime;
        }

        internal async Task<bool> ReadAsync(CancellationToken token)
        {
            var changed = Incomplete;
            if (_reader.IsStopped) _reader.RetryAccessDenied();
            long? left = null;
            try
            {
                while (true)
                {
                    var batch = await _reader.ReadAvailableAsync(AddLine, token, ProjectBody).ConfigureAwait(false);
                    changed |= batch.BytesRead > 0 || batch.ResetDetected;
                    _malformed |= batch.InvalidUtf8 || batch.OversizedLine;
                    Incomplete = _malformed || batch.Missing || batch.AccessDenied || batch.WaitingForCompleteLine || batch.HasMore;
                    left = left.HasValue ? left - batch.BytesRead : _reader.ObservedLength - _reader.Offset;
                    if (!batch.HasMore || left <= 0 || batch.BytesRead == 0) return changed || Incomplete;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                var pending = _reader.DrainPendingResult();
                _malformed |= pending.InvalidUtf8 || pending.OversizedLine;
                Incomplete = true;
                if (e is OperationCanceledException) throw;
                return true;
            }
        }
        public void Dispose() => _reader.Dispose();
    }
}
