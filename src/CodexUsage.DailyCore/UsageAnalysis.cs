using System.Text.Json.Serialization;
using CodexUsage.Core;

namespace CodexUsage.Daily;

public enum UsageScope { Combined, Main, Agents }
public enum UsageDimension { Conversation, Project, Model, Thread, Directory }
public enum UsageMetric { Total, Uncached, Output, Cached, Input, Requests }

public sealed record UsageValues(long? Input, long? Cached, long? Output, long? Reasoning, int Requests)
{
    public long? Total => Input is >= 0 && Output is >= 0 && Input <= long.MaxValue - Output ? Input + Output : null;
    public long? Uncached => Cached is >= 0 && Cached <= Input ? Input - Cached : null;
    public double? CacheRate => Input is > 0 && Uncached.HasValue ? (double)Cached!.Value / Input.Value : null;
    public long? Value(UsageMetric metric) => metric switch
    {
        UsageMetric.Uncached => Uncached,
        UsageMetric.Output => Output,
        UsageMetric.Cached => Cached,
        UsageMetric.Input => Input,
        UsageMetric.Requests => Requests,
        _ => Total
    };

    internal static readonly UsageValues None = new(null, null, null, null, 0);
    internal static readonly UsageValues Zero = new(0, 0, 0, 0, 0);
    internal static UsageValues From(TokenVector value, int count) =>
        new(value.Input, value.CachedInput, value.Output, value.ReasoningOutput, count);
    internal static UsageValues Sum(IEnumerable<UsageLine> lines, bool observed)
    {
        var vector = TokenVector.Zero;
        var requests = 0;
        foreach (var line in lines)
        {
            requests += line.Requests;
            vector += line.Tokens;
        }
        return requests == 0 && !observed ? None : From(vector, requests);
    }
}

public sealed record AnalysisDay(DateOnly Day, UsageValues Main, UsageValues Agents, UsageValues Combined,
    int Turns, int MatchedTurns, int Mirrors, bool HasGaps)
{
    public UsageValues For(UsageScope scope) =>
        scope == UsageScope.Main ? Main : scope == UsageScope.Agents ? Agents : Combined;
}

// Projected usage stays in memory. Snapshots expose daily numbers, never directories,
// thread hashes, local titles, request identities or names from untrusted logs.
internal sealed record UsageLine(DateOnly Day, string Thread, string? Root, bool Agent, string? Directory,
    string? Model, bool Inferred, bool FallbackDirectory, TokenVector Tokens, int Requests);

public sealed class UsageAnalysis
{
    private readonly UsageLine[] _lines;
    public IReadOnlyList<AnalysisDay> Days { get; }
    public bool HasGaps { get; }
    public bool LegacyCoverageUnknown { get; }
    public int UnlinkedRequests { get; }
    public int InferredModelRequests { get; }
    public int UnknownModelRequests { get; }
    public int UnknownProjectRequests { get; }
    [JsonIgnore] internal UsageHistory CombinedHistory { get; }

    internal UsageAnalysis(IReadOnlyList<AnalysisDay> days, UsageLine[] lines, bool gaps, bool legacy)
    {
        Days = days;
        _lines = lines;
        HasGaps = gaps || days.Any(x => x.HasGaps);
        LegacyCoverageUnknown = legacy;
        UnlinkedRequests = lines.Where(x => x.Root is null).Sum(x => x.Requests);
        InferredModelRequests = lines.Where(x => x.Inferred).Sum(x => x.Requests);
        UnknownModelRequests = lines.Where(x => x.Model is null).Sum(x => x.Requests);
        UnknownProjectRequests = lines.Where(x => x.Directory is null).Sum(x => x.Requests);
        CombinedHistory = new(Array.AsReadOnly(days.Select(d => new UsageDay(d.Day, d.Combined.Input,
            d.Combined.Output, d.Combined.Requests)
        { CachedInputTokens = d.Combined.Cached }).ToArray()), HasGaps);
    }

    public UsageReport Report(DateOnly from, DateOnly through, UsageScope scope = UsageScope.Combined)
    {
        var range = _lines.Where(x => from <= x.Day && x.Day <= through).ToArray();
        return new(range.Where(x => scope == UsageScope.Combined || (scope == UsageScope.Agents) == x.Agent)
            .ToArray(), range.Length > 0);
    }
}

public sealed record UsageRank([property: JsonIgnore] string? Key, [property: JsonIgnore] string? Label,
    UsageReport Report);

public sealed class UsageReport
{
    private readonly UsageLine[] _lines;
    public UsageValues Main { get; }
    public UsageValues Agents { get; }
    public UsageValues Combined { get; }
    public int UnlinkedRequests => _lines.Where(x => x.Root is null).Sum(x => x.Requests);
    public int InferredModelRequests => _lines.Where(x => x.Inferred).Sum(x => x.Requests);
    public int UnknownModelRequests => _lines.Where(x => x.Model is null).Sum(x => x.Requests);
    public int UnknownProjectRequests => _lines.Where(x => x.Directory is null).Sum(x => x.Requests);
    public int FallbackDirectoryRequests => _lines.Where(x => x.FallbackDirectory).Sum(x => x.Requests);
    public int AgentCount => _lines.Where(x => x.Agent).Select(x => x.Thread).Distinct().Count();

    internal UsageReport(UsageLine[] lines, bool observed)
    {
        _lines = lines;
        Combined = UsageValues.Sum(lines, observed);
        Main = UsageValues.Sum(lines.Where(x => !x.Agent), observed);
        Agents = UsageValues.Sum(lines.Where(x => x.Agent), observed);
    }

    public IReadOnlyList<UsageRank> Rank(UsageDimension dimension, UsageMetric metric = UsageMetric.Total,
        IReadOnlyList<ProjectRule>? rules = null)
    {
        var mapping = (rules ?? []).Select(r => new ProjectRule(ProjectRule.Normalize(r.Directory) ?? "",
                UsageLabels.DisplayText(r.Name, 64) ?? ""))
            .Where(x => x.Directory.Length > 0 && x.Name.Length > 0).OrderByDescending(x => x.Directory.Length)
            .ThenBy(x => x.Name, StringComparer.Ordinal).ToArray();
        (string? Key, string? Label) Category(UsageLine line)
        {
            if (dimension == UsageDimension.Conversation) return (line.Root, null);
            if (dimension == UsageDimension.Thread) return (line.Thread, null);
            if (dimension == UsageDimension.Model) return (line.Model, line.Model);
            if (line.Directory is not { } directory) return (null, null);
            if (dimension == UsageDimension.Project && mapping.FirstOrDefault(r => r.Covers(directory)) is { } match)
                return ("group/" + match.Name.ToUpperInvariant(), match.Name);
            return ("dir/" + ProjectRule.Key(directory), directory);
        }
        return _lines.Select(line => (Line: line, Group: Category(line))).GroupBy(x => x.Group.Key, StringComparer.Ordinal)
            .Select(g => new UsageRank(g.Key, g.Select(x => x.Group.Label).Min(StringComparer.Ordinal),
                new UsageReport(g.Select(x => x.Line).ToArray(), true)))
            .OrderByDescending(x => x.Report.Combined.Value(metric))
            .ThenByDescending(x => x.Report.Combined.Total).ThenBy(x => x.Key, StringComparer.Ordinal).ToArray();
    }
}
