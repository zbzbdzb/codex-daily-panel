using CodexUsage.Core;

namespace CodexUsage.Daily;

public sealed record WeeklyAllowance(double UsedPercent, DateTimeOffset? ResetsAt, DateTimeOffset ObservedAt);

public sealed record DailySnapshot(DateOnly Day, DateTimeOffset UpdatedAt, long? InputTokens,
    long? CachedInputTokens, long? OutputTokens, long? ReasoningTokens, double? ProcessingSeconds,
    double? ActiveSeconds, double? AverageTps, int ChatCount, int TurnCount, int ActiveTurns,
    int SourceCount, bool IsPartial, string Status, WeeklyAllowance? Weekly)
{
    public IReadOnlyList<DailyIssue> Issues { get; init; } = [];
    public UsageHistory? History { get; init; }
    public UsageAnalysis? Analysis { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public bool IsCombined { get; private init; }

    // The top-level snapshot retains its historical root-only API. The tray, marks,
    // trends and copy actions all use the same combined presentation.
    public DailySnapshot ForDisplay()
    {
        if (IsCombined || Analysis is not { Days.Count: > 0 } analysis) return this;
        var day = analysis.Days[^1];
        var totals = day.Combined;
        var issues = Issues.Where(i => i.Code != DailyIssueCodes.NoTokens || totals.Requests == 0).ToList();
        if (day.HasGaps) issues.Add(new(DailyIssueCodes.AnalysisIncomplete));
        return this with
        {
            IsCombined = true, InputTokens = totals.Input, CachedInputTokens = totals.Cached,
            OutputTokens = totals.Output, ReasoningTokens = totals.Reasoning, RequestCount = totals.Requests,
            History = analysis.CombinedHistory, UsageTurnCount = day.Turns, ReconciledUsageTurnCount = day.MatchedTurns,
            IsPartial = IsPartial || day.HasGaps, Issues = issues.AsReadOnly()
        };
    }
    // Null denotes a snapshot from a producer that did not supply this field.
    public int? RequestCount { get; init; }
    public int? UsageTurnCount { get; init; }
    public int? ReconciledUsageTurnCount { get; init; }
    public int TimedTurnCount { get; init; }
    public int ExcludedTimingTurnCount { get; init; }
    public double? ExcludedWaitSeconds { get; init; }
}

// The frozen parser has no abort projection. The standalone monitor may project only
// a known abort event's hashed session/turn identity and timestamp into this type.
public sealed record DailyTurnAbortedEvent(string SessionKey, string TurnKey, DateTimeOffset Timestamp)
    : StatsEvent(SessionKey, Timestamp);
