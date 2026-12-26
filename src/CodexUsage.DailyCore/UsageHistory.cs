namespace CodexUsage.Daily;

// Missing days remain explicit gaps. Only an observed request can establish zero.
public sealed record UsageDay(DateOnly Day, long? InputTokens, long? OutputTokens, int RequestCount)
{
    public long? CachedInputTokens { get; init; }
    public long? Total => InputTokens is >= 0 && OutputTokens is >= 0
        && InputTokens <= long.MaxValue - OutputTokens ? InputTokens + OutputTokens : null;
}

public sealed record UsageHistory(IReadOnlyList<UsageDay> Days, bool HasGaps)
{
    public long? WeekTotal => Sum(Days.TakeLast(7));
    public long? MonthTotal => Sum(MonthDays());
    public int MonthDaysRecorded => MonthDays().Count(x => x.Total.HasValue);

    internal static DateOnly Start(DateOnly day) => day.AddDays(-Math.Min(day.DayNumber, Math.Max(6, day.Day - 1)));

    private IEnumerable<UsageDay> MonthDays() => Days.Count == 0 ? [] :
        Days.Where(x => x.Day.Year == Days[^1].Day.Year && x.Day.Month == Days[^1].Day.Month);

    private static long? Sum(IEnumerable<UsageDay> days)
    {
        long? total = null;
        foreach (var row in days)
        {
            if (row.RequestCount == 0) continue;
            if (row.Total is not long amount || amount > long.MaxValue - (total ?? 0)) return null;
            total = (total ?? 0) + amount;
        }
        return total;
    }
}
