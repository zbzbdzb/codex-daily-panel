using CodexUsage.Core;

namespace CodexUsage.Daily;

public static partial class DailyAggregator
{
    internal static readonly TimeSpan RecentObservation = TimeSpan.FromMinutes(15);

    // With unchanged rows, only newly observable events, activity expiration
    // and quota boundaries can change the selection within a local day.
    internal static DateTimeOffset NextChange(IEnumerable<StatsEvent> events, DateTimeOffset now)
    {
        long next = DateTimeOffset.MaxValue.UtcTicks;
        void Consider(long ticks)
        {
            if (ticks > now.UtcTicks && ticks < next) next = ticks;
        }
        foreach (var row in events)
        {
            Consider(row.Timestamp.UtcTicks);
            // RecentObservation is inclusive. Compare UTC ticks to avoid
            // constructing an out-of-range date near DateTimeOffset.MaxValue.
            if (row is StartEvent or QuotaEvent)
                Consider(row.Timestamp.UtcTicks + RecentObservation.Ticks + 1);
            if (row is not QuotaEvent quota) continue;
            if (quota.Primary?.ResetsAt is { } primary) Consider(primary.UtcTicks);
            if (quota.Secondary?.ResetsAt is { } secondary) Consider(secondary.UtcTicks);
        }
        return new(next, TimeSpan.Zero);
    }

    public static DailySnapshot Summarize(IEnumerable<StatsEvent> events, DateOnly day, TimeZoneInfo zone,
        DateTimeOffset now, bool partial = false, ISet<StatsEvent>? coverageProof = null,
        ISet<StatsEvent>? exclusionProof = null,
        IReadOnlyDictionary<(string Session, string Request), DateTimeOffset>? requestOrigins = null,
        IEnumerable<StartEvent>? startHistory = null,
        IEnumerable<(string Session, string Turn, DateTimeOffset At)>? closureHistory = null,
        IEnumerable<DailyClosureFact>? closureFacts = null,
        IReadOnlySet<(string Session, string Request)>? requestConflicts = null,
        ISet<(string Session, string Request)>? requestConflictProof = null,
        bool includeHistory = false, bool historyGaps = false, UsageLabels? labels = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(zone);
        // The monitor supplies a private list sized from its page counts. Avoid
        // going through a second, pooled copy of an entire month's event stream.
        var rows = events as List<StatsEvent> ?? new List<StatsEvent>(events);
        var issues = new HashSet<string>(StringComparer.Ordinal);
        var diagnostics = new Dictionary<string, DailyIssue>(StringComparer.Ordinal);
        void Issue(string code, string compatibilityReason)
        {
            issues.Add(compatibilityReason);
            diagnostics.TryAdd(code, new(code));
        }
        if (partial) Issue(DailyIssueCodes.SourcePartial, "来源仍在读取或部分来源不可用");
        var lower = DayBoundary(day, zone);
        var upper = DayBoundary(day.AddDays(1), zone);
        var firstHistory = includeHistory ? DayBoundary(UsageHistory.Start(day), zone) : lower;
        bool InDay(DateTimeOffset value) => value != DateTimeOffset.MinValue && value >= lower && value < upper;
        bool Relevant(StatsEvent value) => value.Timestamp == DateTimeOffset.MinValue || InDay(value.Timestamp);

        // Metadata is projected independently of input order. A late child marker must
        // exclude earlier rows too; replayed metadata never changes a root's totals.
        var children = new HashSet<string>(StringComparer.Ordinal);
        var roots = new HashSet<string>(StringComparer.Ordinal);
        var metadataConflicts = new HashSet<string>(StringComparer.Ordinal);
        var parents = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var group in rows.OfType<MetadataEvent>().GroupBy(x => x.SessionKey))
        {
            var lastTime = group.Max(x => x.Timestamp);
            var latest = group.Where(x => x.Timestamp == lastTime).Distinct().ToArray();
            if (latest.Select(x => (x.IsChild, x.ParentKey)).Distinct().Count() > 1)
                metadataConflicts.Add(group.Key);
            else if (latest[0].IsChild)
            {
                children.Add(group.Key);
                parents[group.Key] = latest[0].ParentKey;
            }
            else roots.Add(group.Key);
        }
        bool Root(StatsEvent value) => roots.Contains(value.SessionKey);
        if (rows.Any(x => metadataConflicts.Contains(x.SessionKey) && Relevant(x))) Issue(DailyIssueCodes.MetadataConflict, "会话关系冲突");
        if (rows.Any(x => x is not MetadataEvent && x is not QuotaEvent && Relevant(x)
            && !roots.Contains(x.SessionKey) && !children.Contains(x.SessionKey) && !metadataConflicts.Contains(x.SessionKey)))
            Issue(DailyIssueCodes.MetadataMissing, "缺少会话元数据，无法确认根会话范围");
        // Keep the full request/tool history, but only observed lifecycle rows
        // are used by the activity calculation. A late revision belongs to the
        // original request day; its arrival must never create a new chat.
        var modern = new List<UsageEvent>(rows.Count(x => x is UsageEvent { Legacy: false }));
        var toolRows = new List<DailyToolEvent>(rows.Count(x => x is DailyToolEvent));
        var timingUnavailable = new HashSet<DailyTimingUnavailableEvent>();
        var observed = new List<StatsEvent>();
        var dailyObservations = new List<StatsEvent>();
        bool missingTime = false, future = false;
        foreach (var row in rows)
        {
            if (row is MetadataEvent or QuotaEvent || !Root(row)) continue;
            missingTime |= row.Timestamp == DateTimeOffset.MinValue;
            future |= row.Timestamp > now && InDay(row.Timestamp);
            switch (row)
            {
                case UsageEvent { Legacy: false } request: modern.Add(request); continue;
                case DailyToolEvent tool: toolRows.Add(tool); continue;
                case DailyTimingUnavailableEvent gap: timingUnavailable.Add(gap); continue;
            }
            if (row.Timestamp == DateTimeOffset.MinValue || row.Timestamp > now) continue;
            if (row is StartEvent or CompletionEvent or DailyTurnAbortedEvent) observed.Add(row);
            if (InDay(row.Timestamp)) dailyObservations.Add(row);
        }
        if (missingTime) Issue(DailyIssueCodes.TimestampMissing, "统计事件缺少时间");
        if (future) Issue(DailyIssueCodes.TimestampFuture, "统计事件时间超前");
        if (includeHistory)
            historyGaps |= rows.OfType<UsageEvent>().Any(x => !x.Legacy && !Root(x) && !children.Contains(x.SessionKey));
        var ledger = NormalizeRequests(modern, now, requestOrigins, requestConflicts, (row, code, reason) =>
        {
            historyGaps = true;
            if (Relevant(row)) Issue(code, reason);
        });
        var (accepted, rejectedTurns, laterRequests) = ledger;

        var dayRequests = accepted.Where(x => InDay(x.OccurredAt)).ToArray();
        TokenVector? totals = dayRequests.Length == 0 ? null : Sum(dayRequests);
        if (dayRequests.Any(x => !x.Latest.Usage!.IsComplete)) Issue(DailyIssueCodes.TokenFieldsMissing, "部分 token 字段未提供");
        if (totals is { IsComplete: false } && dayRequests.All(x => x.Latest.Usage!.IsComplete)) Issue(DailyIssueCodes.TokenOverflow, "累计数值超出范围");
        var legacy = dailyObservations.OfType<UsageEvent>().ToArray();
        if (legacy.Length > 0 && !AllLegacyCovered(legacy, accepted))
            Issue(DailyIssueCodes.LegacyCoverageUnknown, "旧格式快照覆盖关系未知，无法还原全部今日用量");
        // Revision arrival alone is not a new daily chat or turn. Lifecycle rows
        // and legacy snapshots establish observed chat/turn presence on their own
        // event dates; modern usage follows its request occurrence. Legacy presence
        // never supplies token totals or invents a missing turn identity.
        var chats = dailyObservations.Select(x => x.SessionKey).Concat(dayRequests.Select(x => x.Latest.SessionKey))
            .Distinct(StringComparer.Ordinal).Count();
        var turnKeys = dailyObservations.Select(TurnKey).Where(x => x.HasValue).Select(x => x!.Value)
            .Concat(dayRequests.Select(x => (x.Latest.SessionKey, x.Latest.TurnKey!))).Distinct().Count();

        // Inspect timing evidence before discarding future or timestamp-less rows.
        // An invalid row must make its scope unavailable, never masquerade as no wait.
        var untimedSessions = timingUnavailable.Where(x => x.ObservedToolWait is null && x.StartTimestamp is null
                && string.IsNullOrWhiteSpace(x.TurnKey)).Select(x => x.SessionKey)
            .Concat(toolRows.Where(x => string.IsNullOrWhiteSpace(x.TurnKey)).Select(x => x.SessionKey))
            .ToHashSet(StringComparer.Ordinal);
        var untimedTurns = timingUnavailable.Where(x => !string.IsNullOrWhiteSpace(x.TurnKey))
            .Select(x => (Session: x.SessionKey, Turn: x.TurnKey!)).ToHashSet();
        var untimedStarts = timingUnavailable.Where(x => x.StartTimestamp.HasValue)
            .Select(x => (x.SessionKey, x.StartTimestamp!.Value)).ToHashSet();
        var uncertainToolWindows = UncertainToolWindows(timingUnavailable, now);
        // Only today's observed completions can contribute adjusted processing
        // time. Index their calls, but check ownership against the ENTIRE stream:
        // a historical replay under another turn still makes a call ambiguous.
        var completedToday = dailyObservations.OfType<CompletionEvent>().Select(x => (x.SessionKey, x.TurnKey)).ToHashSet();
        var toolsByTurn = toolRows.Where(x => !string.IsNullOrWhiteSpace(x.TurnKey)
                && completedToday.Contains((x.SessionKey, x.TurnKey))).Distinct()
            .GroupBy(x => (x.SessionKey, Turn: x.TurnKey!)).ToDictionary(x => x.Key, x => x.ToArray());
        var relevantCalls = new Dictionary<(string Session, string Call), string>();
        foreach (var group in toolsByTurn.Values)
            foreach (var tool in group)
                if (!string.IsNullOrWhiteSpace(tool.CallKey))
                    relevantCalls.TryAdd((tool.SessionKey, tool.CallKey), tool.TurnKey!);
        if (relevantCalls.Count > 0)
        {
            foreach (var tool in toolRows)
            {
                if (tool.CallKey is null || !relevantCalls.TryGetValue((tool.SessionKey, tool.CallKey), out var owner)
                    || owner == tool.TurnKey) continue;
                untimedTurns.Add((tool.SessionKey, owner));
                if (tool.TurnKey is not null) untimedTurns.Add((tool.SessionKey, tool.TurnKey));
            }
        }

        var turns = new Dictionary<(string Session, string Turn), Turn>();
        Turn Get(string session, string key)
        {
            var identity = (session, key);
            if (!turns.TryGetValue(identity, out var value)) turns.Add(identity, value = new Turn(session, key));
            return value;
        }
        foreach (var row in observed)
        {
            switch (row)
            {
                case StartEvent start: Get(start.SessionKey, start.TurnKey).Starts.Add(start.Timestamp); break;
                case CompletionEvent completion: Get(completion.SessionKey, completion.TurnKey).Completions.Add(completion); break;
                case DailyTurnAbortedEvent abort: Get(abort.SessionKey, abort.TurnKey).Aborts.Add(abort.Timestamp); break;
            }
        }
        foreach (var request in accepted) Get(request.Latest.SessionKey, request.Latest.TurnKey!).Requests.Add(request);
        var unresolvedLatestStarts = new HashSet<(string Session, string Turn)>();
        Dictionary<string, (DateTimeOffset At, string? Key)> LatestStarts(IEnumerable<StartEvent> values, bool collectAmbiguities) =>
            values.GroupBy(x => x.SessionKey).ToDictionary(x => x.Key, x =>
            {
                var timestamp = x.Max(start => start.Timestamp);
                var keys = x.Where(start => start.Timestamp == timestamp).Select(start => start.TurnKey).Distinct().ToArray();
                if (collectAmbiguities && keys.Length > 1 && InDay(timestamp))
                    unresolvedLatestStarts.UnionWith(keys.Select(key => (x.Key, key)));
                return (At: timestamp, Key: keys.Length == 1 ? keys[0] : null);
            }, StringComparer.Ordinal);
        var rawLastStarts = LatestStarts(observed.OfType<StartEvent>(), true);
        // Retired starts constrain ordering and timing eligibility. They never create a turn,
        // an interval, or a replacement completion duration in the current view.
        var lastStarts = startHistory is null ? rawLastStarts : LatestStarts(observed.OfType<StartEvent>()
            .Concat(startHistory.Where(x => x.Timestamp != DateTimeOffset.MinValue && x.Timestamp <= now)), false);
        // A retired closure may disqualify activity, but cannot supply an old
        // completion, duration, TTFT or interval to the current statistics.
        var historicalEndTimes = (closureHistory ?? []).Where(x => x.At != DateTimeOffset.MinValue && x.At <= now
            && !string.IsNullOrWhiteSpace(x.Session) && !string.IsNullOrWhiteSpace(x.Turn))
            .GroupBy(x => (x.Session, x.Turn)).ToDictionary(x => x.Key, x => x.Max(end => end.At));
        var knownClosures = (closureFacts ?? []).Where(x => x.At != DateTimeOffset.MinValue && x.At <= now)
            .GroupBy(x => (x.Session, x.Turn)).ToDictionary(x => x.Key, x => x.Distinct().ToArray());
        var knownStarts = (startHistory ?? []).Where(x => x.Timestamp != DateTimeOffset.MinValue && x.Timestamp <= now)
            .GroupBy(x => (x.SessionKey, x.TurnKey)).ToDictionary(x => x.Key, x => x.Select(s => s.Timestamp).Distinct().ToArray());
        var intervals = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        void AddInterval(DateTimeOffset start, DateTimeOffset finish)
        {
            if (finish < start || finish < lower || start >= upper || start > now) return;
            var clippedStart = start < lower ? lower : start;
            var clippedEnd = finish > upper ? upper : finish;
            if (clippedEnd > now) clippedEnd = now;
            if (clippedEnd >= clippedStart) intervals.Add((clippedStart, clippedEnd));
        }
        decimal processingMs = 0;
        decimal excludedWaitMs = 0;
        decimal matchedOutput = 0;
        var timedTurns = 0;
        var unavailableTiming = 0;
        var usageTurns = 0;
        var reconciledUsageTurns = 0;
        var active = 0;
        var coverageTurns = coverageProof is null ? null : new HashSet<(string Session, string Turn)>();
        foreach (var turn in turns.Values)
        {
            var starts = turn.Starts.Distinct().Order().ToArray();
            var completions = turn.Completions.Distinct().ToArray();
            var aborts = turn.Aborts.Distinct().Order().ToArray();
            var hasDailyUsage = turn.Requests.Any(x => InDay(x.OccurredAt));
            var completesToday = completions.Any(x => InDay(x.Timestamp));
            var relevantTurn = hasDailyUsage || starts.Any(InDay) || completesToday || aborts.Any(InDay);
            // Use all of a turn's requests, including a pre-midnight prefix.
            // This cross-check cannot contribute tokens or replace a missing row.
            var inHistory = includeHistory && turn.Requests.Any(x => x.OccurredAt >= firstHistory && x.OccurredAt < upper);
            var balance = hasDailyUsage || completesToday || inHistory
                ? Reconcile(turn.Requests, rejectedTurns.Contains((turn.Session, turn.Key)))
                : TurnBalance.Unknown;
            if (inHistory && balance == TurnBalance.Shortfall) historyGaps = true;
            if (hasDailyUsage)
            {
                usageTurns++;
                if (balance == TurnBalance.Matched) reconciledUsageTurns++;
                if (balance == TurnBalance.Shortfall)
                    Issue(DailyIssueCodes.TurnTokenMismatch, "请求明细小于回合累计值，可能缺少请求");
            }
            if (relevantTurn) coverageTurns?.Add((turn.Session, turn.Key));
            var retiredClosures = knownClosures.GetValueOrDefault((turn.Session, turn.Key)) ?? [];
            var completionCount = completions.Select(x => DailyClosureFact.From(x).Fingerprint)
                .Concat(retiredClosures.Where(x => x.Kind == DailyClosureKind.Completed).Select(x => x.Fingerprint)).Distinct().Count();
            var abortCount = aborts.Concat(retiredClosures.Where(x => x.Kind == DailyClosureKind.Aborted).Select(x => x.At)).Distinct().Count();
            var startEvidence = starts.Concat(knownStarts.GetValueOrDefault((turn.Session, turn.Key)) ?? []).Distinct().ToArray();
            var timingConflict = startEvidence.Length > 1 || completionCount > 1 || abortCount > 1
                || (completionCount > 0 && abortCount > 0);
            if (timingConflict)
            {
                if (relevantTurn) Issue(DailyIssueCodes.TurnTimeConflict, "回合时间事件冲突");
                if (completions.Any(x => InDay(x.Timestamp))) unavailableTiming++;
                continue;
            }
            DateTimeOffset? explicitStart = starts.Length == 1 ? starts[0] : null;
            var endAt = aborts.Length == 1 ? aborts[0] : completions.FirstOrDefault()?.Timestamp;
            // Compare the sole observed end to the start of this same turn.
            // Retain all terminal facts above for conflict detection first.
            bool endInOrder = endAt is { } ended && (startEvidence.Length == 0 || ended >= startEvidence[0]);
            // A tied start matters for current activity only while a candidate
            // lacks an observed, consistent end. Retired evidence may expose a
            // conflict above, but cannot stand in for a current terminal event.
            if (endInOrder && explicitStart is not null)
                unresolvedLatestStarts.Remove((turn.Session, turn.Key));
            if (endInOrder && aborts.Length == 1)
            {
                if (explicitStart is { } began) AddInterval(began, aborts[0]);
                continue;
            }
            // The latest observed start may still indicate activity if the
            // only end was premature. A log start is not proof of liveness.
            if (!endInOrder && explicitStart is { } currentStart && InDay(now)
                && rawLastStarts.TryGetValue(turn.Session, out var rawLatest) && currentStart == rawLatest.At && turn.Key == rawLatest.Key)
            {
                var closed = retiredClosures.Any(end => end.At >= currentStart)
                    || historicalEndTimes.TryGetValue((turn.Session, turn.Key), out var pastEnd) && pastEnd >= currentStart;
                var isLatest = lastStarts.TryGetValue(turn.Session, out var latest)
                    && currentStart == latest.At && turn.Key == latest.Key;
                if (now - currentStart > RecentObservation)
                {
                    // A long turn can still have verifiable work after the live indicator expires.
                    // Never extend it to now, a replay timestamp or the time of a later correction.
                    if (isLatest && !closed && endAt is null && hasDailyUsage && balance == TurnBalance.Matched
                        && turn.Requests.All(r => r.OccurredAt >= currentStart))
                        AddInterval(currentStart, turn.Requests.Max(r => r.OccurredAt));
                }
                else if (closed)
                    Issue(DailyIssueCodes.HistoricalClosureMissing, "历史回合闭合依据缺失，活动状态无法确认");
                else if (isLatest)
                {
                    coverageTurns?.Add((turn.Session, turn.Key));
                    active++;
                    AddInterval(currentStart, now);
                }
                else Issue(DailyIssueCodes.HistoricalStartMissing, "历史回合启动依据缺失，活动状态无法确认");
            }
            if (completions.Length == 0) continue;

            var completed = completions[0];
            var duration = completed.DurationMs is > 0 ? completed.DurationMs : null;
            var durationWindow = DailyTimingWindow.FromCompletion(completed);
            var durationStart = durationWindow?.Start;
            var beganAt = explicitStart ?? durationStart;
            if (endInOrder && beganAt is { } intervalStart) AddInterval(intervalStart, completed.Timestamp);
            if (!InDay(completed.Timestamp)) continue;
            // The completion's declared duration and an explicit start/end pair are
            // independent evidence for the same turn. Allow modest write/scheduling
            // skew, but never use a grossly shorter duration to inflate throughput.
            // The larger of one second and five percent is deliberately symmetric.
            // A retained start can still disprove the declared duration after its
            // source disappears. It is not an explicitStart or an interval source.
            var durationMismatch = startEvidence.Length == 1 && duration is { } declared
                && Math.Abs((completed.Timestamp - startEvidence[0]).TotalMilliseconds - declared)
                    > Math.Max(1000d, declared * .05d);
            if (durationMismatch) Issue(DailyIssueCodes.DurationMismatch, "回合声明耗时与起止时间不一致");
            // A completion followed by an unobserved request still cannot
            // establish timing for a finished turn.
            var reconciliation = balance == TurnBalance.Matched && !laterRequests.Contains((turn.Session, turn.Key));
            if (!reconciliation && relevantTurn) Issue(DailyIssueCodes.CompletionReconciliation, "完成回合快照缺失或对账不一致");
            var sameDay = endInOrder && durationStart is { } inferred && InDay(inferred) && beganAt is { } beganSameDay
                && InDay(beganSameDay) && beganSameDay <= completed.Timestamp
                && turn.Requests.All(x => InDay(x.OccurredAt) && x.OccurredAt >= beganSameDay && x.OccurredAt <= completed.Timestamp);
            if (!reconciliation || duration is null || !sameDay || durationMismatch)
            {
                unavailableTiming++;
                continue;
            }
            if (completed.TimeToFirstTokenMs is not >= 0 || completed.TimeToFirstTokenMs >= duration)
            {
                unavailableTiming++;
                continue;
            }
            if (untimedSessions.Contains(turn.Session) || untimedTurns.Contains((turn.Session, turn.Key))
                || startEvidence.Length == 1 && untimedStarts.Contains((turn.Session, startEvidence[0]))
                || explicitStart is null && uncertainToolWindows.TryGetValue(turn.Session, out var uncertain)
                    && Overlaps(uncertain, durationWindow!.Value)
                || !TryExcludedWait(durationStart!.Value, explicitStart, completed.Timestamp,
                    completed.TimeToFirstTokenMs.Value,
                    toolsByTurn.GetValueOrDefault((turn.Session, turn.Key)) ?? [], now, out var waitMs)
                || duration.Value - waitMs <= 0)
            {
                unavailableTiming++;
                continue;
            }
            processingMs += duration.Value - waitMs;
            excludedWaitMs += waitMs;
            matchedOutput += Sum(turn.Requests).Output!.Value;
            timedTurns++;
        }

        if (unresolvedLatestStarts.Count > 0)
            Issue(DailyIssueCodes.CurrentStartConflict, "当前回合启动关系冲突");
        var status = dayRequests.Length > 0 ? "本地日志 · 根会话" : "暂无今日可核验 token 记录";
        if (active > 0) status += $"；观察到 {active} 个运行中回合（最近15分钟启动）";
        if (timedTurns > 0) status += "；平均 TPS 为扣除首字与工具等待后的估算";
        if (unavailableTiming > 0)
            status += timedTurns > 0
                ? $"；平均 TPS 仅含 {timedTurns} 个可核验完成回合，另有 {unavailableTiming} 个回合缺少同日可靠耗时、首字、工具配对或对账"
                : "；完成回合缺少同日可靠耗时、首字、工具配对或对账，处理时长与 TPS 暂不可用";
        if (issues.Count > 0) status += "；统计不完整：" + string.Join("、", issues.Order(StringComparer.Ordinal));
        var weekly = LatestWeekly(rows.OfType<QuotaEvent>(), now, out var weeklyIssue);
        if (weeklyIssue == DailyIssueCodes.MultipleWeekly) status += "；日志报告多个独立周额度窗口，未合并显示";
        // Informational diagnostics share the transport but do not alter the
        // established partial reasons or compatibility Status string above.
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        var scopeCode = dayRequests.Length > 0 ? DailyIssueCodes.LocalRootScope : DailyIssueCodes.NoTokens;
        diagnostics.Add(scopeCode, new(scopeCode));
        if (active > 0) diagnostics.Add(DailyIssueCodes.ObservedActive,
            DailyIssue.With(DailyIssueCodes.ObservedActive, ("count", active.ToString(invariant))));
        if (timedTurns > 0) diagnostics.Add(DailyIssueCodes.EstimatedTps, new(DailyIssueCodes.EstimatedTps));
        if (unavailableTiming > 0)
        {
            var code = timedTurns > 0 ? DailyIssueCodes.TimingCoveragePartial : DailyIssueCodes.TimingUnavailable;
            diagnostics.Add(code, DailyIssue.With(code, ("included", timedTurns.ToString(invariant)),
                ("excluded", unavailableTiming.ToString(invariant))));
        }
        if (weeklyIssue is not null) diagnostics.Add(weeklyIssue, new(weeklyIssue));
        if (exclusionProof is not null)
        {
            // These dependencies can be dormant: a request's first occurrence,
            // a child relation, or historical timing may govern later input today.
            // The caller retains only identity/date/scope facts and replay hashes.
            // Today's child/unknown scope may later become root. Classification
            // dependencies therefore come from raw identities, before Root filters.
            foreach (var group in rows.OfType<UsageEvent>().Where(x => !x.Legacy && !string.IsNullOrWhiteSpace(x.RequestKey))
                .GroupBy(x => (x.SessionKey, x.RequestKey)))
            {
                var versions = OrderedRevisions(group);
                if (RequestConflict(versions) || versions.Any(x => requestConflicts?.Contains((x.SessionKey, x.RequestKey!)) == true))
                {
                    // A contradictory identity observed in child scope may later
                    // become root. Export its dependencies without retaining any
                    // of their counters as historical samples.
                    requestConflictProof?.Add((group.Key.SessionKey, group.Key.RequestKey!));
                    foreach (var version in versions) exclusionProof.Add(version);
                    continue;
                }
                if (versions.Any(x => string.IsNullOrWhiteSpace(x.SessionKey) || string.IsNullOrWhiteSpace(x.TurnKey)
                    || string.IsNullOrWhiteSpace(x.RootTurnKey) || x.Timestamp == DateTimeOffset.MinValue
                    || x.Usage is not { IsValid: true })) continue;
                // Same-day occurrence time also governs whether a request lies
                // inside its turn's interval and may contribute to adjusted TPS.
                if (versions[0].Timestamp <= now) exclusionProof.Add(versions[0]);
            }
            foreach (var group in rows.OfType<MetadataEvent>().Where(x => children.Contains(x.SessionKey)).GroupBy(x => x.SessionKey))
            {
                var latestTime = group.Max(x => x.Timestamp);
                foreach (var metadata in group.Where(x => x.Timestamp == latestTime)) exclusionProof.Add(metadata);
            }
            foreach (var timing in rows.Where(x => x is DailyToolEvent or DailyTimingUnavailableEvent)) exclusionProof.Add(timing);
            foreach (var closure in rows.Where(x => x is CompletionEvent or DailyTurnAbortedEvent
                && x.Timestamp != DateTimeOffset.MinValue && x.Timestamp <= now))
                if (TurnKey(closure) is { } identity && !string.IsNullOrWhiteSpace(identity.Session)
                    && !string.IsNullOrWhiteSpace(identity.Turn)) exclusionProof.Add(closure);
            // Older starts may contradict another start of the same turn after a
            // child session becomes root. Keep their ordering facts as well.
            foreach (var start in rows.OfType<StartEvent>().Where(x => x.Timestamp != DateTimeOffset.MinValue && x.Timestamp <= now
                && !string.IsNullOrWhiteSpace(x.SessionKey) && !string.IsNullOrWhiteSpace(x.TurnKey))) exclusionProof.Add(start);
        }
        if (coverageProof is not null)
        {
            // Export proof dependencies from the same projection that produced the
            // statistics. Independent prior-day requests and no-op arrival copies
            // are not today's coverage; original occurrence/revision evidence is.
            var legacySessions = legacy.Select(x => x.SessionKey).ToHashSet(StringComparer.Ordinal);
            foreach (var request in accepted.Where(x => InDay(x.OccurredAt) || legacySessions.Contains(x.Latest.SessionKey)
                || coverageTurns!.Contains((x.Latest.SessionKey, x.Latest.TurnKey!))))
                foreach (var evidence in request.CoverageHistory) coverageProof.Add(evidence);
            var acceptedKeys = accepted.Select(x => x.Latest.RequestKey!).ToHashSet(StringComparer.Ordinal);
            foreach (var group in modern.Where(x => x.RequestKey is not null && !acceptedKeys.Contains(x.RequestKey)).GroupBy(x => x.RequestKey))
                if (group.Any(Relevant)) foreach (var evidence in group) coverageProof.Add(evidence);
            if (includeHistory)
            {
                // The combined view has positive agent contributions of its own.
                // Save identity evidence only. A disappearing file must lower the
                // visible subtotal and flag the gap until its archive is verified.
                var childRows = rows.OfType<UsageEvent>().Where(x => children.Contains(x.SessionKey) && !x.Legacy).ToArray();
                var childLedger = NormalizeRequests(childRows, now, requestOrigins, requestConflicts,
                    (row, _, _) => { if (Relevant(row)) coverageProof.Add(row); });
                var agentTurns = childLedger.Accepted.Where(x => InDay(x.OccurredAt))
                    .Select(x => (x.Latest.SessionKey, x.Latest.TurnKey)).ToHashSet();
                foreach (var request in childLedger.Accepted)
                    if (agentTurns.Contains((request.Latest.SessionKey, request.Latest.TurnKey)))
                        foreach (var evidence in request.CoverageHistory) coverageProof.Add(evidence);
            }
            foreach (var row in rows.Where(x => x is not (MetadataEvent or QuotaEvent)))
            {
                if (!Root(row))
                {
                    if (!children.Contains(row.SessionKey) && Relevant(row)) coverageProof.Add(row);
                    continue;
                }
                if (row is UsageEvent { Legacy: false } usage)
                {
                    if (usage.RequestKey is null && Relevant(usage)) coverageProof.Add(row);
                    continue;
                }
                var turn = row switch
                {
                    DailyToolEvent tool => tool.TurnKey is { } key ? (tool.SessionKey, key) : ((string, string)?)null,
                    DailyTimingUnavailableEvent timing => timing.TurnKey is { } key ? (timing.SessionKey, key) : ((string, string)?)null,
                    _ => TurnKey(row)
                };
                if (Relevant(row) || turn is { } keyTurn && coverageTurns!.Contains(keyTurn)
                    || (row is DailyTimingUnavailableEvent missing && string.IsNullOrWhiteSpace(missing.TurnKey)
                        || row is DailyToolEvent unpaired && string.IsNullOrWhiteSpace(unpaired.TurnKey))
                        && coverageTurns!.Any(x => x.Session == row.SessionKey))
                    coverageProof.Add(row);
            }
            var sessions = coverageProof.Select(x => x.SessionKey).ToHashSet(StringComparer.Ordinal);
            foreach (var group in rows.OfType<MetadataEvent>().Where(x => sessions.Contains(x.SessionKey)).GroupBy(x => x.SessionKey))
            {
                var latestTime = group.Max(x => x.Timestamp);
                foreach (var metadata in group.Where(x => x.Timestamp == latestTime)) coverageProof.Add(metadata);
            }
        }
        return new(day, now, totals?.Input, totals?.CachedInput, totals?.Output, totals?.ReasoningOutput,
            timedTurns > 0 ? (double)(processingMs / 1000m) : null, UnionSeconds(intervals),
            timedTurns > 0 ? (double)(matchedOutput / (processingMs / 1000m)) : null,
            chats, turnKeys, active, 0, issues.Count > 0, status, weekly)
        {
            Issues = Array.AsReadOnly(diagnostics.Values.OrderBy(x => x.Code, StringComparer.Ordinal).ToArray()),
            RequestCount = dayRequests.Length,
            Analysis = includeHistory ? Analyze(rows, day, zone, now, roots, parents, ledger, labels ?? new(),
                requestOrigins, requestConflicts, historyGaps) : null,
            History = includeHistory ? BuildHistory(accepted, day, zone, historyGaps) : null,
            UsageTurnCount = usageTurns,
            ReconciledUsageTurnCount = reconciledUsageTurns,
            TimedTurnCount = timedTurns,
            ExcludedTimingTurnCount = unavailableTiming,
            ExcludedWaitSeconds = timedTurns > 0 ? (double)(excludedWaitMs / 1000m) : null
        };
    }

    private sealed class Turn(string session, string key)
    {
        public string Session { get; } = session;
        public string Key { get; } = key;
        public List<DateTimeOffset> Starts { get; } = [];
        public List<CompletionEvent> Completions { get; } = [];
        public List<DateTimeOffset> Aborts { get; } = [];
        public List<AcceptedRequest> Requests { get; } = [];
    }

    private sealed record AcceptedRequest(UsageEvent Latest, DateTimeOffset OccurredAt, UsageEvent SnapshotEvidence,
        UsageEvent CoverageEvidence, long? FirstOrdinal, List<UsageEvent>? Corrections)
    {
        // Only proof export and legacy reconciliation need to enumerate this.
        public IEnumerable<UsageEvent> CoverageHistory => Corrections is null ? [CoverageEvidence] : Corrections;
    }

    private sealed record LegacyCheckpoint(UsageEvent Evidence, long? PrefixMaxKnownOrdinal);

    private sealed class LegacyCheckpoints
    {
        public LegacyCheckpoint? KnownOrdinal { get; private set; }
        public LegacyCheckpoint? UnknownOrdinal { get; private set; }

        public void Include(UsageEvent checkpoint, long? prefixMaxKnownOrdinal)
        {
            // Both position and the prefix's known ordinal bound must survive a
            // later missing ordinal. Missing evidence never erases a contradiction.
            if (checkpoint.Ordinal.HasValue) KnownOrdinal ??= new(checkpoint, prefixMaxKnownOrdinal);
            else UnknownOrdinal ??= new(checkpoint, prefixMaxKnownOrdinal);
        }

        public bool Covers(UsageEvent legacy)
        {
            bool Matches(LegacyCheckpoint? checkpoint) => checkpoint is { } value
                && !(value.PrefixMaxKnownOrdinal > legacy.Ordinal)
                && AtOrBefore(value.Evidence.Timestamp, value.Evidence.Ordinal, legacy.Timestamp, legacy.Ordinal) == true;
            return Matches(KnownOrdinal) || Matches(UnknownOrdinal);
        }
    }

    private static bool AllLegacyCovered(UsageEvent[] rows, List<AcceptedRequest> accepted)
    {
        // The frozen parser supplies no native legacy request/turn identity. A
        // contextual turn constrains scope; it does not turn last_token_usage
        // into a request. Only a fully reconciled cumulative checkpoint can
        // prove aggregate coverage, and no legacy value enters the sum.
        var sessions = new HashSet<string>(StringComparer.Ordinal);
        var required = new HashSet<(string Session, string Turn, TokenVector Snapshot)>();
        foreach (var legacy in rows)
        {
            if (string.IsNullOrWhiteSpace(legacy.TurnKey)
                || legacy.Usage is not { IsComplete: true } last || !ValidUsage(last)
                || legacy.ThreadSnapshot is not { IsComplete: true } snapshot || !ValidUsage(snapshot)
                || last.Input > snapshot.Input || last.CachedInput > snapshot.CachedInput
                || last.Output > snapshot.Output || last.ReasoningOutput > snapshot.ReasoningOutput
                || last.Total > snapshot.Total) return false;
            sessions.Add(legacy.SessionKey);
            required.Add((legacy.SessionKey, legacy.TurnKey, snapshot));
        }
        // A missing final checkpoint proves the answer is unknown. Avoid
        // building the per-session prefix history in that case. A hit alone
        // proves nothing: keep the full prefix and ordering checks below.
        var missing = new HashSet<(string, string, TokenVector)>(required);
        foreach (var request in accepted)
        {
            var row = request.CoverageEvidence;
            if (row.ThreadSnapshot is { } snapshot) missing.Remove((row.SessionKey, row.TurnKey!, snapshot));
            if (missing.Count == 0) break;
        }
        if (missing.Count != 0) return false;
        var covered = new Dictionary<(string Session, string Turn, TokenVector Snapshot), LegacyCheckpoints>();
        foreach (var session in accepted.Where(x => sessions.Contains(x.Latest.SessionKey)).GroupBy(x => x.Latest.SessionKey))
        {
            // Sweep final meaningful revisions once. A still-pending request
            // whose first occurrence belongs to this prefix makes it unknown;
            // its revised counters must not be backdated into the checkpoint.
            var ordered = session.OrderBy(x => x.CoverageEvidence.Timestamp).ThenBy(x => x.CoverageEvidence.Ordinal).ToArray();
            var pendingFirst = new AcceptedRequest?[ordered.Length + 1];
            var pendingOrdinal = new long?[ordered.Length + 1];
            for (var i = ordered.Length - 1; i >= 0; i--)
            {
                var next = pendingFirst[i + 1];
                var request = ordered[i];
                pendingFirst[i] = next is null || request.OccurredAt < next.OccurredAt
                    || (request.OccurredAt == next.OccurredAt && Nullable.Compare(request.FirstOrdinal, next.FirstOrdinal) < 0)
                    ? request : next;
                pendingOrdinal[i] = request.FirstOrdinal is { } ordinal
                    ? Math.Min(ordinal, pendingOrdinal[i + 1] ?? long.MaxValue) : pendingOrdinal[i + 1];
            }
            var firstTimes = session.GroupBy(x => x.OccurredAt)
                .ToDictionary(x => x.Key, x => (Count: x.Count(), MissingOrdinal: x.Count(r => r.FirstOrdinal is null)));
            var revisionTimes = session.GroupBy(x => x.CoverageEvidence.Timestamp)
                .ToDictionary(x => x.Key, x => (Count: x.Count(), MissingOrdinal: x.Count(r => r.CoverageEvidence.Ordinal is null)));
            // Preserve ordering evidence from every meaningful version, including
            // intermediate corrections. Replays do not become new positions.
            var history = session.SelectMany(x => x.CoverageHistory)
                .OrderBy(x => x.Timestamp).ThenBy(x => x.Ordinal).ToArray();
            var historyIndex = 0;
            long? maxHistoryOrdinal = null;
            var historyConflict = false;
            var total = TokenVector.Zero;
            long? maxFirstOrdinal = null, maxRevisionOrdinal = null;
            for (var index = 0; index < ordered.Length;)
            {
                var evidence = ordered[index].CoverageEvidence;
                var end = index;
                while (end < ordered.Length && ordered[end].CoverageEvidence.Timestamp == evidence.Timestamp
                    && ordered[end].CoverageEvidence.Ordinal == evidence.Ordinal)
                {
                    var request = ordered[end++];
                    total += request.Latest.Usage!;
                    if (request.FirstOrdinal is { } first) maxFirstOrdinal = Math.Max(first, maxFirstOrdinal ?? long.MinValue);
                    if (request.CoverageEvidence.Ordinal is { } revision) maxRevisionOrdinal = Math.Max(revision, maxRevisionOrdinal ?? long.MinValue);
                }
                while (historyIndex < history.Length && (history[historyIndex].Timestamp < evidence.Timestamp
                    || (history[historyIndex].Timestamp == evidence.Timestamp
                        && Nullable.Compare(history[historyIndex].Ordinal, evidence.Ordinal) <= 0)))
                {
                    if (history[historyIndex++].Ordinal is not { } ordinal) continue;
                    historyConflict |= maxHistoryOrdinal > ordinal;
                    maxHistoryOrdinal = Math.Max(ordinal, maxHistoryOrdinal ?? long.MinValue);
                }
                var pending = pendingFirst[end];
                var completePrefix = total.IsComplete && ValidUsage(total) && !historyConflict
                    && (pending is null || AtOrBefore(pending.OccurredAt, pending.FirstOrdinal, evidence.Timestamp, evidence.Ordinal) == false)
                    && !(pendingOrdinal[end] < maxHistoryOrdinal)
                    && !(evidence.Ordinal is { } boundary && (maxFirstOrdinal > boundary
                        || maxRevisionOrdinal > boundary || pendingOrdinal[end] < boundary));
                var revisionsAtTime = revisionTimes[evidence.Timestamp];
                completePrefix &= revisionsAtTime.Count == 1 || revisionsAtTime.MissingOrdinal == 0;
                for (var i = index; completePrefix && i < end; i++)
                {
                    var request = ordered[i];
                    var checkpoint = request.CoverageEvidence;
                    var firstAtTime = firstTimes.GetValueOrDefault(evidence.Timestamp);
                    if (evidence.Ordinal.HasValue ? firstAtTime.MissingOrdinal > 0
                        : firstAtTime.Count > (request.OccurredAt == evidence.Timestamp ? 1 : 0)) continue;
                    if (checkpoint.ThreadSnapshot is { } snapshot && snapshot == total
                        && !string.IsNullOrWhiteSpace(checkpoint.TurnKey))
                    {
                        var key = (session.Key, checkpoint.TurnKey, snapshot);
                        if (!required.Contains(key)) continue;
                        if (!covered.TryGetValue(key, out var checkpoints)) covered.Add(key, checkpoints = new());
                        checkpoints.Include(checkpoint, maxHistoryOrdinal);
                    }
                }
                index = end;
            }
        }
        return rows.All(row => covered.TryGetValue((row.SessionKey, row.TurnKey!, row.ThreadSnapshot!), out var checkpoints)
            && checkpoints.Covers(row));
    }

    private static bool? AtOrBefore(DateTimeOffset at, long? ordinal, DateTimeOffset boundary, long? boundaryOrdinal)
    {
        if (at == boundary)
            return ordinal is { } same && boundaryOrdinal is { } other ? same <= other : null;
        if (ordinal is { } known && boundaryOrdinal is { } limit
            && (at < boundary ? known > limit : known < limit)) return null;
        return at < boundary;
    }

    private static (string Session, string Turn)? TurnKey(StatsEvent row) => row switch
    {
        StartEvent value => (value.SessionKey, value.TurnKey),
        CompletionEvent value => (value.SessionKey, value.TurnKey),
        DailyTurnAbortedEvent value => (value.SessionKey, value.TurnKey),
        UsageEvent { TurnKey: { } key } value => (value.SessionKey, key),
        _ => null
    };

    private static UsageHistory BuildHistory(List<AcceptedRequest> accepted, DateOnly day, TimeZoneInfo zone, bool gaps)
    {
        // Same identities, counters and first-occurrence dates as today's total.
        // Never sum cumulative snapshots or run the entire aggregator once per date.
        var start = UsageHistory.Start(day);
        var days = Enumerable.Range(0, day.DayNumber - start.DayNumber + 1)
            .Select(i => new UsageDay(start.AddDays(i), null, null, 0)).ToArray();
        foreach (var group in accepted.GroupBy(x => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(x.OccurredAt, zone).DateTime)))
        {
            if (group.Key < start || group.Key > day) continue;
            var sum = Sum(group);
            var row = new UsageDay(group.Key, sum.Input, sum.Output, group.Count()) { CachedInputTokens = sum.CachedInput };
            days[group.Key.DayNumber - start.DayNumber] = row;
            gaps |= !row.Total.HasValue;
        }
        return new(Array.AsReadOnly(days), gaps);
    }

    // Only normalized (nonnegative) request values reach this path. Propagate
    // unknowns and overflow per field without allocating a vector at every step.
    private static TokenVector Sum(IEnumerable<AcceptedRequest> values)
    {
        long? input = 0, cached = 0, output = 0, reasoning = 0, total = 0;
        foreach (var request in values)
        {
            var value = request.Latest.Usage!;
            input = Add(input, value.Input);
            cached = Add(cached, value.CachedInput);
            output = Add(output, value.Output);
            reasoning = Add(reasoning, value.ReasoningOutput);
            total = Add(total, value.Total);
        }
        return new(input, cached, output, reasoning, total);

        static long? Add(long? a, long? b) =>
            a is { } x && b is { } y && x <= long.MaxValue - y ? x + y : null;
    }

    // Same rules as the frozen TokenVector.IsValid, without its per-check
    // array of five nullable numbers on the request hot path.
    private static bool ValidUsage(TokenVector? value) => value is not null
        && !(value.Input < 0 || value.CachedInput < 0 || value.Output < 0 || value.ReasoningOutput < 0 || value.Total < 0)
        && !(value.CachedInput > value.Input || value.ReasoningOutput > value.Output)
        && (value.Input is not { } input || value.Output is not { } output || value.Total is not { } total
            || input == total - output);

    private static bool SamePayload(UsageEvent a, UsageEvent b) => a.SessionKey == b.SessionKey
        && a.TurnKey == b.TurnKey && a.RootTurnKey == b.RootTurnKey && a.Usage == b.Usage
        && a.TurnSnapshot == b.TurnSnapshot && a.ThreadSnapshot == b.ThreadSnapshot;

    // Most requests have a single observation. Avoid a sort, a distinct set
    // and revision conflict groupings for every such identity on each append.
    private static UsageEvent[] OrderedRevisions(IEnumerable<UsageEvent> group) =>
        group is IList<UsageEvent> { Count: 1 } single ? [single[0]]
            : group.Distinct().OrderBy(x => x.Timestamp).ThenBy(x => x.Ordinal).ToArray();

    private static bool RequestConflict(UsageEvent[] versions)
    {
        if (versions.Length == 1) return false;
        if (versions.Select(x => (x.SessionKey, x.TurnKey, x.RootTurnKey)).Distinct().Count() != 1) return true;
        long? greatestEarlierOrdinal = null;
        foreach (var sameTime in versions.GroupBy(x => x.Timestamp).OrderBy(x => x.Key))
        {
            var values = sameTime.ToArray();
            foreach (var sameOrdinal in values.GroupBy(x => x.Ordinal))
            {
                var first = sameOrdinal.First();
                if (sameOrdinal.Any(x => !SamePayload(first, x))) return true;
            }
            if (values.Any(x => x.Ordinal is null) && values.Any(x => x.Ordinal is not null)
                && values.Any(x => !SamePayload(values[0], x))) return true;
            var knownOrdinals = values.Where(x => x.Ordinal.HasValue).Select(x => x.Ordinal!.Value).ToArray();
            if (greatestEarlierOrdinal is { } prior && knownOrdinals.Any(x => x < prior)) return true;
            if (knownOrdinals.Length > 0) greatestEarlierOrdinal = Math.Max(greatestEarlierOrdinal ?? long.MinValue, knownOrdinals.Max());
        }
        return false;
    }

    private enum TurnBalance { Unknown, Matched, Shortfall }

    private static TurnBalance Reconcile(List<AcceptedRequest> requests, bool rejected)
    {
        // Normalization rejected invalid fields before placing a row in this ledger.
        if (rejected || requests.Count == 0 || requests.Any(x => x.Latest.Usage is not { IsComplete: true }))
            return TurnBalance.Unknown;
        var total = Sum(requests);
        if (!total.IsComplete || !ValidUsage(total)) return TurnBalance.Unknown;
        var lastTime = requests.Max(x => x.SnapshotEvidence.Timestamp);
        long? lastOrdinal = null;
        bool missingOrdinal = false;
        foreach (var request in requests)
        {
            var row = request.SnapshotEvidence;
            if (row.Timestamp != lastTime) continue;
            if (row.Ordinal is { } ordinal) lastOrdinal = Math.Max(lastOrdinal ?? long.MinValue, ordinal);
            else missingOrdinal = true;
        }
        // When any final ordinal is missing all tied snapshots must agree.
        // Otherwise only ties at the greatest ordinal can affect the result.
        TokenVector? snapshot = null;
        foreach (var request in requests)
        {
            var row = request.SnapshotEvidence;
            if (row.Timestamp != lastTime || !missingOrdinal && row.Ordinal != lastOrdinal) continue;
            if (row.TurnSnapshot is null || snapshot is not null && row.TurnSnapshot != snapshot) return TurnBalance.Unknown;
            snapshot = row.TurnSnapshot;
        }
        if (snapshot is not { IsComplete: true } || !ValidUsage(snapshot)) return TurnBalance.Unknown;
        if (snapshot == total) return TurnBalance.Matched;
        // A lower or stale snapshot cannot prove a missing request. It still
        // fails the match and keeps the turn out of timing estimates.
        return snapshot.Total > total.Total ? TurnBalance.Shortfall : TurnBalance.Unknown;
    }

    private static Dictionary<string, DailyTimingWindow[]> UncertainToolWindows(
        IEnumerable<DailyTimingUnavailableEvent> unavailable, DateTimeOffset now)
    {
        // A duration-derived interval has no explicit start identity to match
        // against the tool's group. Keep bounded time evidence for that case.
        var windows = unavailable.Where(x => x.ObservedToolWait is null && x.StartTimestamp.HasValue)
            .Select(x => (Session: x.SessionKey, Window: new DailyTimingWindow(x.Timestamp, x.Timestamp)))
            .Concat(unavailable.Where(x => x.ObservedToolWait.HasValue)
                .Select(x => (Session: x.SessionKey, Window: x.ObservedToolWait!.Value)));
        return windows.Where(x => x.Window.IsObservedAt(now)).GroupBy(x => x.Session, StringComparer.Ordinal).ToDictionary(group => group.Key, group =>
        {
            var ordered = group.Select(x => x.Window).OrderBy(x => x.Start).ToArray();
            // The running maximum makes overlap checks logarithmic even for
            // nested intervals or many calls in the same source.
            for (int i = 1; i < ordered.Length; i++)
                if (ordered[i - 1].End > ordered[i].End) ordered[i] = ordered[i] with { End = ordered[i - 1].End };
            return ordered;
        }, StringComparer.Ordinal);
    }

    private static bool Overlaps(DailyTimingWindow[] windows, DailyTimingWindow completion)
    {
        int low = 0, high = windows.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (windows[middle].Start <= completion.End) low = middle + 1;
            else high = middle;
        }
        return low > 0 && windows[low - 1].Overlaps(completion);
    }

    private static bool TryExcludedWait(DateTimeOffset declaredStart, DateTimeOffset? explicitStart,
        DateTimeOffset completedAt, long ttftMs, DailyToolEvent[] tools, DateTimeOffset now, out decimal waitMs)
    {
        waitMs = 0;
        var intervals = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        if (ttftMs > 0) intervals.Add((declaredStart, declaredStart.AddMilliseconds(ttftMs)));
        foreach (var call in tools.GroupBy(x => x.CallKey, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(call.Key)) return false;
            var rows = call.Distinct().ToArray();
            if (rows.Any(x => x.Phase is not DailyToolPhase.Call and not DailyToolPhase.Result
                || x.Timestamp == DateTimeOffset.MinValue || x.Timestamp > now
                || x.Timestamp < declaredStart || x.Timestamp > completedAt
                || explicitStart is { } began && x.Timestamp < began)) return false;
            if (DailyTimingWindow.TryPair(rows.Select(x => new DailyToolEndpoint(x.Phase, x.Timestamp)), now) is not { } pair)
                return false;
            intervals.Add((pair.Start, pair.End));
        }
        if (intervals.Count == 0) return true;
        var ordered = intervals.OrderBy(x => x.Start).ThenBy(x => x.End).ToArray();
        var start = ordered[0].Start;
        var end = ordered[0].End;
        decimal ticks = 0;
        foreach (var interval in ordered.Skip(1))
        {
            if (interval.Start <= end) { if (interval.End > end) end = interval.End; }
            else { ticks += (end - start).Ticks; start = interval.Start; end = interval.End; }
        }
        ticks += (end - start).Ticks;
        waitMs = ticks / TimeSpan.TicksPerMillisecond;
        return true;
    }

    private static double? UnionSeconds(List<(DateTimeOffset Start, DateTimeOffset End)> intervals)
    {
        if (intervals.Count == 0) return null;
        var ordered = intervals.OrderBy(x => x.Start).ThenBy(x => x.End).ToArray();
        var began = ordered[0].Start;
        var ended = ordered[0].End;
        double total = 0;
        foreach (var interval in ordered.Skip(1))
        {
            if (interval.Start <= ended) { if (interval.End > ended) ended = interval.End; }
            else { total += (ended - began).TotalSeconds; began = interval.Start; ended = interval.End; }
        }
        return total + (ended - began).TotalSeconds;
    }

    internal static DateTimeOffset DayBoundary(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // Some zones advance their clocks at midnight. Pick the first real instant
        // of that local date, and the earlier instant when midnight is ambiguous.
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }

    private static WeeklyAllowance? LatestWeekly(IEnumerable<QuotaEvent> values, DateTimeOffset now, out string? issue)
    {
        issue = null;
        var reportedBuckets = 0;
        var expired = false;
        var candidates = new List<WeeklyAllowance>();
        foreach (var bucket in values.Where(x => x.Timestamp != DateTimeOffset.MinValue && x.Timestamp <= now)
            .GroupBy(x => x.LimitKey, StringComparer.Ordinal))
        {
            var timestamp = bucket.Max(x => x.Timestamp);
            // Identical account snapshots mirrored in separate chats are the same
            // allowance sample; SessionKey does not identify an account quota bucket.
            var latest = bucket.Where(x => x.Timestamp == timestamp)
                .Select(x => (x.Primary, x.Secondary)).Distinct().ToArray();
            if (latest.Any(x => x.Primary?.WindowMinutes == 10080 || x.Secondary?.WindowMinutes == 10080))
                reportedBuckets++;
            if (latest.Length != 1) continue;
            var sample = latest[0];
            var windows = new[] { sample.Primary, sample.Secondary }.Where(x => x?.WindowMinutes == 10080).Distinct().ToArray();
            if (windows.Length != 1 || windows[0] is not { } window || !double.IsFinite(window.UsedPercent)
                || window.UsedPercent < 0 || window.UsedPercent > 100) continue;
            if (window.ResetsAt is { } resets ? resets <= now : now - timestamp > RecentObservation)
            {
                expired = true;
                continue;
            }
            candidates.Add(new(window.UsedPercent, window.ResetsAt, timestamp));
        }
        if (candidates.Count == 1) return candidates[0];
        // Never label a conflict, unrelated account or invalid sample as an expired balance.
        if (candidates.Count > 1) issue = DailyIssueCodes.MultipleWeekly;
        else if (expired && reportedBuckets == 1) issue = DailyIssueCodes.WeeklyExpired;
        return null;
    }
}
