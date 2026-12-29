using CodexUsage.Core;

namespace CodexUsage.Daily;

public static partial class DailyAggregator
{
    private sealed record Ledger(List<AcceptedRequest> Accepted, HashSet<(string Session, string Turn)> Rejected,
        HashSet<(string Session, string Turn)> Later);

    // The same occurrence, validity, replay and correction rules apply to every scope.
    private static Ledger NormalizeRequests(IReadOnlyCollection<UsageEvent> modern, DateTimeOffset now,
        IReadOnlyDictionary<(string Session, string Request), DateTimeOffset>? requestOrigins,
        IReadOnlySet<(string Session, string Request)>? requestConflicts,
        Action<UsageEvent, string, string> reject)
    {
        var rejectedTurns = new HashSet<(string Session, string Turn)>();
        var laterRequests = new HashSet<(string Session, string Turn)>();
        var accepted = new List<AcceptedRequest>(modern.Count);
        // Most identities appear only once. Allocate a revision list only for
        // actual repeats, preserving the first appearance and all corrections.
        var firstRows = new Dictionary<string, UsageEvent>(modern.Count, StringComparer.Ordinal);
        var repeats = new Dictionary<string, List<UsageEvent>>(StringComparer.Ordinal);
        foreach (var row in modern)
        {
            if (string.IsNullOrWhiteSpace(row.RequestKey) || string.IsNullOrWhiteSpace(row.SessionKey)
                || string.IsNullOrWhiteSpace(row.TurnKey) || string.IsNullOrWhiteSpace(row.RootTurnKey))
            {
                reject(row, DailyIssueCodes.RequestIdentityMissing, "请求身份缺失");
                if (row.TurnKey is { } turn) rejectedTurns.Add((row.SessionKey, turn));
                continue;
            }
            if (firstRows.TryAdd(row.RequestKey, row)) continue;
            if (!repeats.TryGetValue(row.RequestKey, out var list))
                repeats.Add(row.RequestKey, list = [firstRows[row.RequestKey]]);
            list.Add(row);
        }
        foreach (var (id, original) in firstRows)
        {
            var revisions = repeats.TryGetValue(id, out var group) ? OrderedRevisions(group) : null;
            ReadOnlySpan<UsageEvent> versions = revisions is null ? [original] : revisions;
            var conflict = revisions is not null && RequestConflict(revisions);
            bool invalid = false, missingTime = false;
            foreach (var version in versions)
            {
                conflict |= requestConflicts?.Contains((version.SessionKey, id)) == true;
                invalid |= !ValidUsage(version.Usage);
                missingTime |= version.Timestamp == DateTimeOffset.MinValue;
            }
            if (conflict || invalid || missingTime)
            {
                foreach (var rejected in versions) reject(rejected, conflict ? DailyIssueCodes.RequestRevisionConflict
                    : invalid ? DailyIssueCodes.RequestTokensInvalid : DailyIssueCodes.TimestampMissing,
                    conflict ? "请求修订冲突" : invalid ? "请求 token 字段无效" : "统计事件缺少时间");
                foreach (var value in versions) rejectedTurns.Add((value.SessionKey, value.TurnKey!));
                continue;
            }
            var selected = versions[^1];
            // Do not fall back to an older revision when the latest one is from the future.
            if (selected.Timestamp > now)
            {
                // A separate request wholly after this sample cannot invalidate
                // its observed prefix. An unresolved correction still can.
                var turn = (selected.SessionKey, selected.TurnKey!);
                if (versions[0].Timestamp <= now || requestOrigins is not null
                    && requestOrigins.TryGetValue((selected.SessionKey, selected.RequestKey!), out var first) && first <= now)
                    rejectedTurns.Add(turn);
                else laterRequests.Add(turn);
                continue;
            }
            // A request's first valid occurrence is lifecycle evidence. Revision
            // arrival time must neither move it to another day nor outside its turn.
            // Keep latest counters separately, with their original revision ordering.
            var evidence = versions[0];
            var coverageEvidence = versions[0];
            List<UsageEvent>? coverageHistory = null;
            for (var index = 1; index < versions.Length; index++)
            {
                var version = versions[index];
                // Exact replays must not promote an intermediate cumulative snapshot
                // above a later request's final snapshot. A real counter/snapshot
                // correction advances evidence order; a thread-only change does not.
                if (version.Usage != evidence.Usage || version.TurnSnapshot != evidence.TurnSnapshot)
                    evidence = version;
                // Aggregate legacy coverage also depends on the thread snapshot.
                // Keep its revision order separate from unchanged TPS evidence.
                if (!SamePayload(version, coverageEvidence))
                {
                    coverageEvidence = version;
                    (coverageHistory ??= [versions[0]]).Add(version);
                }
            }
            var occurredAt = versions[0].Timestamp;
            // A remembered identity/date is a classification fact, not an old token
            // sample. Current counters still come exclusively from selected.
            if (requestOrigins is not null && requestOrigins.TryGetValue((selected.SessionKey, selected.RequestKey!), out var origin) && origin < occurredAt)
                occurredAt = origin;
            accepted.Add(new(selected, occurredAt, evidence, coverageEvidence, versions[0].Ordinal, coverageHistory));
        }
        return new(accepted, rejectedTurns, laterRequests);
    }

    private sealed record ClassifiedRequest(AcceptedRequest Request, string? Root, bool Agent, UsageLabels.Match Tag);

    private static UsageAnalysis Analyze(List<StatsEvent> rows, DateOnly day, TimeZoneInfo zone, DateTimeOffset now,
        HashSet<string> roots, Dictionary<string, string?> parents, Ledger main, UsageLabels labels,
        IReadOnlyDictionary<(string Session, string Request), DateTimeOffset>? origins,
        IReadOnlySet<(string Session, string Request)>? conflicts, bool gaps)
    {
        var start = UsageHistory.Start(day);
        var missing = new HashSet<DateOnly>();
        var mirrors = new Dictionary<DateOnly, int>();
        DateOnly Local(DateTimeOffset time) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, zone).DateTime);
        void Incomplete(DateTimeOffset time)
        {
            if (time == DateTimeOffset.MinValue) { gaps = true; missing.Add(day); return; }
            var when = Local(time);
            if (when >= start && when <= day) missing.Add(when);
        }

        bool legacy = false;
        var childRows = new List<UsageEvent>();
        foreach (var row in rows.OfType<UsageEvent>())
        {
            if (row.Legacy)
            {
                if (row.Timestamp <= now && Local(row.Timestamp) >= start) legacy = true;
                continue;
            }
            if (parents.ContainsKey(row.SessionKey)) childRows.Add(row);
            else if (!roots.Contains(row.SessionKey)) Incomplete(row.Timestamp);
        }
        var agents = NormalizeRequests(childRows, now, origins, conflicts, (row, _, _) => Incomplete(row.Timestamp));
        var ancestry = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? ResolveRoot(string key)
        {
            if (roots.Contains(key)) return key;
            if (ancestry.TryGetValue(key, out var cached)) return cached;
            var chain = new HashSet<string>(StringComparer.Ordinal);
            var at = key;
            while (chain.Add(at) && parents.TryGetValue(at, out var parent) && parent is not null)
            {
                at = parent;
                if (roots.Contains(at)) return ancestry[key] = at;
            }
            return ancestry[key] = null;
        }

        var current = new List<ClassifiedRequest>(main.Accepted.Count + agents.Accepted.Count);
        foreach (var row in main.Accepted.Concat(agents.Accepted))
        {
            var thread = row.Latest.SessionKey;
            current.Add(new(row, ResolveRoot(thread), parents.ContainsKey(thread), labels.Resolve(row.Latest)));
        }

        // Five-part identities have already been normalized. A response copied into
        // a fork or agent may have a different thread ID. Prefer its original main
        // request. A contradictory copy cannot silently add a second amount.
        var omitted = new HashSet<string>(StringComparer.Ordinal);
        var seen = new Dictionary<(string, string?), ClassifiedRequest>(current.Count);
        var copies = new Dictionary<(string, string?), List<ClassifiedRequest>>();
        foreach (var entry in current)
        {
            if (entry.Tag.Response is not { } response) continue;
            var key = (response, entry.Request.Latest.RootTurnKey);
            if (seen.TryAdd(key, entry)) continue;
            if (!copies.TryGetValue(key, out var list)) copies.Add(key, list = [seen[key]]);
            list.Add(entry);
        }
        foreach (var collision in copies.Values)
        {
            var ordered = collision.OrderBy(x => x.Agent).ThenBy(x => x.Request.OccurredAt)
                .ThenBy(x => x.Request.Latest.RequestKey, StringComparer.Ordinal).ToArray();
            var first = ordered[0].Request;
            foreach (var duplicate in ordered.Skip(1))
            {
                var other = duplicate.Request;
                omitted.Add(other.Latest.RequestKey!);
                if (first.Latest.Usage == other.Latest.Usage)
                {
                    var date = Local(other.OccurredAt);
                    mirrors[date] = mirrors.GetValueOrDefault(date) + 1;
                }
                else
                {
                    Incomplete(first.OccurredAt);
                    Incomplete(other.OccurredAt);
                }
            }
        }

        // Reconcile each full thread/turn before slicing it into local calendar days.
        var balances = new Dictionary<(string, string), TurnBalance>();
        foreach (var group in current.GroupBy(x => (x.Request.Latest.SessionKey, x.Request.Latest.TurnKey!)))
        {
            var rejected = (group.First().Agent ? agents : main).Rejected.Contains(group.Key);
            balances[group.Key] = Reconcile(group.Select(r => r.Request).ToList(), rejected);
        }
        var items = current.Where(x => !omitted.Contains(x.Request.Latest.RequestKey!))
            .ToLookup(x => Local(x.Request.OccurredAt));
        var lines = new List<UsageLine>();
        var days = new List<AnalysisDay>();
        for (int n = start.DayNumber; n <= day.DayNumber; n++)
        {
            var date = DateOnly.FromDayNumber(n);
            var batch = items[date];
            var turns = batch.Select(r => (r.Request.Latest.SessionKey, r.Request.Latest.TurnKey!))
                .Distinct().Select(k => balances[k]).ToArray();
            var groups = batch.GroupBy(r => (Thread: r.Request.Latest.SessionKey, r.Root, r.Agent,
                r.Tag.Directory, r.Tag.Model, r.Tag.Inferred, r.Tag.FallbackDirectory));
            var dayLines = new List<UsageLine>();
            foreach (var group in groups)
            {
                var key = group.Key;
                dayLines.Add(new(date, key.Thread, key.Root, key.Agent, key.Directory, key.Model, key.Inferred, key.FallbackDirectory,
                    Sum(group.Select(x => x.Request)), group.Count()));
            }
            lines.AddRange(dayLines);
            var all = UsageValues.Sum(dayLines, false);
            var root = UsageValues.Sum(dayLines.Where(x => !x.Agent), all.Requests > 0);
            var child = UsageValues.Sum(dayLines.Where(x => x.Agent), all.Requests > 0);
            var incomplete = missing.Contains(date) || turns.Contains(TurnBalance.Shortfall)
                || (all.Requests > 0 && all.Total is null);
            days.Add(new(date, root, child, all, turns.Length, turns.Count(x => x == TurnBalance.Matched),
                mirrors.GetValueOrDefault(date), incomplete));
        }
        return new(days.AsReadOnly(), lines.ToArray(), gaps, legacy);
    }
}
