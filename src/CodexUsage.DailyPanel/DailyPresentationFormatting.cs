using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using CodexUsage.Daily;

namespace CodexUsage.DailyPanel;

internal static class DailyPresentationFormatting
{
    internal static string Exact(long? value, DailyStrings strings) => value is >= 0 ? value.Value.ToString("N0", CultureInfo.InvariantCulture) : strings["Unavailable"];
    internal static string Seconds(double? value, DailyStrings strings) => value is >= 0 && double.IsFinite(value.Value)
        ? strings.Format("Seconds", value.Value.ToString("N2", CultureInfo.InvariantCulture)) : strings["Unavailable"];
    internal static string Stamp(DateTimeOffset at, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(at, zone).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
    internal static string Zone(DateOnly day, TimeZoneInfo zone, DailyStrings strings)
    {
        var offset = zone.GetUtcOffset(day.ToDateTime(TimeOnly.MinValue));
        return strings["LocalTime"] + " · UTC" + (offset < TimeSpan.Zero ? "−" : "+") + offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);
    }
    internal static string WeeklyUnavailable(DailyPresentationProjection view, DailyStrings strings) =>
        strings[view.Issues.Any(x => x.Code == DailyIssueCodes.WeeklyExpired) ? "ExpiredWeekly" : "NoWeekly"];

    internal static string RequestCoverage(DailySnapshot? snapshot, DailyStrings strings)
    {
        if (snapshot is not { RequestCount: > 0, SourceCount: > 0 }) return "";
        string requests = snapshot.RequestCount == 1 ? strings["OneRequest"]
            : strings.Format("CountedRequests", Exact(snapshot.RequestCount, strings));
        string sources = snapshot.SourceCount == 1 ? strings["OneSource"]
            : strings.Format("CountedSources", Exact(snapshot.SourceCount, strings));
        var counts = requests + " · " + sources;
        return TurnMatches(snapshot, strings) is { } matches
            ? counts + " · " + strings["TurnTotalsMatched"] + " " + matches : counts;
    }

    private static string? TurnMatches(DailySnapshot value, DailyStrings strings) =>
        value.UsageTurnCount is > 0 && value.ReconciledUsageTurnCount is >= 0
            && value.ReconciledUsageTurnCount <= value.UsageTurnCount && value.UsageTurnCount <= value.RequestCount
            ? Exact(value.ReconciledUsageTurnCount, strings) + "/" + Exact(value.UsageTurnCount, strings) : null;

    private static bool Matched(DailySnapshot? snapshot) =>
        snapshot is { UsageTurnCount: > 0 } && snapshot.ReconciledUsageTurnCount == snapshot.UsageTurnCount
        && snapshot.UsageTurnCount <= snapshot.RequestCount
        && DailyFormatting.TotalTokens(snapshot.InputTokens, snapshot.OutputTokens) is not null;

    // Only known, bounded diagnostics can explain a non-token partial flag.
    // An informational code alone must never clear an unexplained partial.
    private static bool Advisory(DailyIssue issue, DailySnapshot? snapshot) => issue.IsAbortTiming() || issue.Code switch
    {
        DailyIssueCodes.LegacyCoverageUnknown or DailyIssueCodes.CompletionReconciliation => Matched(snapshot),
        DailyIssueCodes.CurrentStartConflict or DailyIssueCodes.TurnTimeConflict
            or DailyIssueCodes.HistoricalClosureMissing or DailyIssueCodes.HistoricalStartMissing
            or DailyIssueCodes.DurationMismatch or DailyIssueCodes.TimingCoveragePartial
            or DailyIssueCodes.TimingUnavailable => true,
        _ => false
    };

    private static bool Detail(DailyIssue issue, DailySnapshot? snapshot) => Advisory(issue, snapshot) || issue.Code is
        DailyIssueCodes.ObservedActive or DailyIssueCodes.ActivityObservationExpired or DailyIssueCodes.WeeklyExpired
        or DailyIssueCodes.WeeklyObservationFuture or DailyIssueCodes.MultipleWeekly;

    internal static bool TokenWarning(DailyPresentationProjection view)
    {
        if (view.Snapshot is not { } snapshot) return false;
        if (snapshot.Issues.Any(i => i.Code is DailyIssueCodes.AnalysisIncomplete or DailyIssueCodes.TurnTokenMismatch or DailyIssueCodes.TokenOverflow
            or DailyIssueCodes.RequestTokensInvalid or DailyIssueCodes.CoverageLost)) return true;
        if (!snapshot.IsPartial) return false;
        return !snapshot.Issues.Any(i => Advisory(i, snapshot))
            || snapshot.Issues.Any(i => !Detail(i, snapshot) && i.Code is not
                (DailyIssueCodes.LocalRootScope or DailyIssueCodes.EstimatedTps or DailyIssueCodes.NoTokens));
    }

    internal static string Quality(DailyPresentationProjection view, DailyStrings strings)
    {
        var values = new List<string>();
        if (view.IsStale) values.Add(strings["Stale"]);
        if (TokenWarning(view)) values.Add(strings["Partial"]);
        else if (!view.IsStale && Matched(view.Snapshot)) values.Add(strings["Matched"]);
        if (view.Snapshot is not { } snapshot || snapshot.SourceCount == 0 && snapshot.InputTokens is null && snapshot.OutputTokens is null)
            values.Add(strings["NoData"]);
        else if (snapshot.InputTokens is null && snapshot.OutputTokens is null) values.Add(strings["Unavailable"]);
        return values.Count == 0 ? strings["Local"] : string.Join(" · ", values);
    }
    internal static string Activity(DailyPresentationProjection view, DailyStrings strings, bool demo)
    {
        var values = new List<string>();
        if (view.State.IsExiting) values.Add(strings["Exiting"]);
        if (view.State.IsPaused) values.Add(strings["Paused"]);
        if (view.State.IsBusy) values.Add(strings["Refreshing"]);
        if (demo) values.Add(strings["Demo"]);
        if (view.DisplayActiveTurns is > 0) values.Add(strings.Format("Running", view.DisplayActiveTurns.Value));
        return string.Join(" · ", values);
    }
    internal static string Reasons(DailyPresentationProjection view, DailyStrings strings, bool? details = null)
    {
        var messages = new List<string>();
        if (details != true && view.State.IsPaused) messages.Add(strings["PausedNote"]);
        if (details != true && view.IsStale && view.Snapshot is { } retained) messages.Add(strings.Format("Retained", retained.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        if (details != true && TokenWarning(view)) messages.Add(strings["PartialNote"]);
        // Compatibility for external callers predating structured issues. Do not
        // reverse-translate legacy text or use it to determine statistics quality.
        if (details != true && view.Snapshot is { IsPartial: true, Issues.Count: 0 } legacy && !string.IsNullOrWhiteSpace(legacy.Status))
            messages.Add(strings.Format("LegacyDiagnostic", legacy.Status));
        foreach (var issue in view.Issues)
        {
            if (details.HasValue && Detail(issue, view.Snapshot) != details.Value) continue;
            // Activity in old snapshots cannot be promoted to a present-tense claim.
            if (issue.Code == DailyIssueCodes.ObservedActive && view.DisplayActiveTurns is null) continue;
            if (issue.Code is DailyIssueCodes.LocalRootScope or DailyIssueCodes.EstimatedTps) continue;
            messages.Add(DailyIssueText.Format(issue, strings));
        }
        return string.Join(Environment.NewLine, messages.Distinct(StringComparer.Ordinal));
    }
    // Relative labels apply only to a current snapshot. Never advance a
    // retained reading to the next day just because the window is still open.
    internal static UsageHistory? CurrentHistory(DailyPresentationProjection view)
    {
        if (view.IsStale || view.Snapshot?.History is not { Days.Count: >= 7 } h
            || h.Days[^1].Day != view.CurrentDay) return null;
        return h;
    }

    internal static string Change(UsageHistory history)
    {
        if (history.HasGaps || history.Days.Count < 2 || history.Days[^1].Total is not long current
            || history.Days[^2].Total is not long previous || previous == 0) return "";
        var delta = ((decimal)current - previous) * 100 / previous;
        if (delta == 0) return "0%";
        var magnitude = Math.Abs(delta);
        var number = magnitude < 0.1m ? "<0.1" : magnitude.ToString("0.#", CultureInfo.InvariantCulture);
        return (delta > 0 ? "+" : "−") + number + "%";
    }

    internal static string DayAmount(UsageDay day, DailyStrings strings) =>
        day.RequestCount == 0 ? strings["NoRecord"] : Exact(day.Total, strings);

    internal static string WorkTimeKey(DailyPresentationProjection view) =>
        view.IsDifferentDay ? "WorkOnDate" : "WorkToday";

    internal static string Copy(DailyPresentationProjection view, DailyStrings strings, TimeZoneInfo zone, bool demo)
    {
        var value = view.Snapshot;
        if (value is null) return strings["Title"] + Environment.NewLine + strings["NoData"] + Environment.NewLine + Reasons(view, strings);
        var text = new StringBuilder();
        text.AppendLine(strings["Title"] + (demo ? " — " + strings["Demo"] : ""));
        text.AppendLine(strings["SnapshotDate"] + ": " + value.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " · " + Zone(value.Day, zone, strings));
        void Line(string key, string val) => text.AppendLine(strings[key] + ": " + val);
        Line("Input", Exact(value.InputTokens, strings)); Line("Output", Exact(value.OutputTokens, strings));
        Line(value.IsCombined ? "Combined" : "Total", Exact(DailyFormatting.TotalTokens(value.InputTokens, value.OutputTokens), strings));
        if (value.IsCombined && value.Analysis is { } usage)
        {
            Line("MainUsage", Exact(usage.Days[^1].Main.Total, strings));
            Line("AgentUsage", Exact(usage.Days[^1].Agents.Total, strings));
        }
        if (value.RequestCount is >= 0) Line("UniqueRequests", Exact(value.RequestCount, strings));
        if (TurnMatches(value, strings) is { } matches) Line("TurnTotalsMatched", matches);
        if (CurrentHistory(view) is { } history)
        {
            Line("Yesterday", DayAmount(history.Days[^2], strings));
            if (Change(history) is { Length: > 0 } change)
                text.AppendLine(strings.Format("TodayAt", TimeZoneInfo.ConvertTime(value.UpdatedAt, zone).ToString("HH:mm", CultureInfo.InvariantCulture))
                    + " " + strings["VsYesterday"] + "  " + change);
            Line("PastWeek", Exact(history.WeekTotal, strings));
            Line("ThisMonth", Exact(history.MonthTotal, strings));
            text.AppendLine(strings.Format("MonthDetail", history.MonthDaysRecorded));
            text.AppendLine(strings["HistoryScope"]);
            if (history.HasGaps) text.AppendLine(strings["HistoryWarning"]);
        }
        Line("CachedInput", Exact(value.CachedInputTokens, strings)); Line("Cache", DailyFormatting.CacheRate(value.InputTokens, value.CachedInputTokens));
        Line("Uncached", Exact(DailyFormatting.Uncached(value.InputTokens, value.CachedInputTokens), strings)); Line("Reasoning", Exact(value.ReasoningTokens, strings));
        Line("Speed", DailyFormatting.Tps(value.AverageTps) is "—" ? strings["Unavailable"] : DailyFormatting.Tps(value.AverageTps) + " tok/s");
        Line(WorkTimeKey(view), Seconds(value.ActiveSeconds, strings));
        Line("NetTime", Seconds(value.ProcessingSeconds, strings));
        text.AppendLine(strings.Format("Coverage", value.TimedTurnCount, value.ExcludedTimingTurnCount));
        Line("WaitUnion", Seconds(value.ExcludedWaitSeconds, strings));
        Line("Chats", Exact(value.ChatCount, strings)); Line("Turns", Exact(value.TurnCount, strings));
        Line("ActiveTurns", Exact(view.DisplayActiveTurns, strings)); Line("Sources", Exact(value.SourceCount, strings));
        if (view.DisplayWeekly is { } weekly && double.IsFinite(weekly.UsedPercent) && weekly.UsedPercent is >= 0 and <= 100)
        {
            Line("Weekly", strings.Format("Remaining", DailyFormatting.RemainingPercent(weekly.UsedPercent)));
            text.AppendLine(strings.Format("Observed", Stamp(weekly.ObservedAt, zone)));
            text.AppendLine(strings.Format("Reset", weekly.ResetsAt is { } resets ? Stamp(resets, zone) : strings["Unavailable"]));
        }
        else Line("Weekly", WeeklyUnavailable(view, strings));
        text.AppendLine(strings["NotLive"]); text.AppendLine(strings[value.IsCombined ? "CombinedScope" : "Scope"]); text.AppendLine(strings["Subsets"]);
        text.AppendLine(strings["TpsExplanation"]); text.AppendLine(strings["TpsLimit"]);
        Line("Status", string.Join(" · ", new[] { Activity(view, strings, demo), Quality(view, strings) }.Where(x => x.Length > 0)));
        var reasons = Reasons(view, strings); if (reasons.Length > 0) text.AppendLine(reasons);
        text.Append(strings.Format("Updated", Stamp(value.UpdatedAt, zone)));
        return text.ToString();
    }
}
