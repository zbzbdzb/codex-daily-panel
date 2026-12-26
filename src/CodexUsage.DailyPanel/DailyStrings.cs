using System;
using System.Collections.Generic;
using System.Globalization;

namespace CodexUsage.DailyPanel;

public sealed class DailyStrings
{
    public LanguagePreference Language { get; }
    public CultureInfo Culture => CultureInfo.GetCultureInfo(Language == LanguagePreference.ZhCN ? "zh-CN" : "en-US");
    public DailyStrings(LanguagePreference preference, string? systemCulture = null)
    {
        Language = preference == LanguagePreference.System
            ? ((systemCulture ?? CultureInfo.CurrentUICulture.Name).StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                ? LanguagePreference.ZhCN : LanguagePreference.EnUS) : preference;
    }
    public string this[string key] => Texts.TryGetValue(key, out var pair)
        ? Language == LanguagePreference.ZhCN ? pair.Zh : pair.En : key;
    public string Format(string key, params object?[] values) => string.Format(Culture, this[key], values);

    private static readonly IReadOnlyDictionary<string, (string En, string Zh)> Texts = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["Title"]=("Codex Usage", "Codex 用量"), ["Today"]=("Today", "今日"),
        ["PastWeek"]=("Last 7 days", "近 7 天"), ["ThisMonth"]=("Month to date", "本月累计"),
        ["Yesterday"]=("Yesterday (full day)", "昨日全天"), ["NoRecord"]=("No record", "无记录"),
        ["TodayAt"]=("Today by {0}", "今日截至 {0}"),
        ["VsYesterday"]=("vs. yesterday", "比昨日全天"),
        ["MonthDetail"]=("Month details · days recorded: {0}", "本月明细 · {0} 天有记录"),
        ["HistoryScope"]=("Only recorded local requests are included. A dash means no records, not zero usage.", "仅合计本地有记录的请求。“—”表示无记录，用量未知。"),
        ["HistoryWarning"]=("Some records could not be verified. History shows subtotals only.", "部分记录无法核验，历史用量仅显示可核验小计。"),
        ["TrendDay"]=("{0}   {1} Token", "{0}   {1} Token"),
        ["DayAmounts"]=("In {0}  ·  Out {1}", "输入 {0}  ·  输出 {1}"),
        ["LocalTime"]=("Local time", "本地时间"), ["Input"]=("Total input", "总输入"),
        ["Output"]=("Total output", "总输出"), ["Total"]=("Total tokens", "总 token"),
        ["MarkUsage"]=("Mark usage", "记下当前值"), ["ResetUsageMark"]=("Reset mark", "重新标记"),
        ["ClearUsageMark"]=("Clear", "清除"), ["UsageChange"]=("Change since mark", "自标记以来的变化"),
        ["UsageMarkedAt"]=("Marked at {0}", "标记读数时间 {0}"),
        ["UsageTimeReversed"]=("The latest reading predates the mark.", "最新读数时间早于标记时间。"),
        ["UsageInput"]=("Input {0}", "输入 {0}"), ["UsageOutput"]=("Output {0}", "输出 {0}"),
        ["UsageSubtotal"]=("Change in verifiable subtotals only.", "统计不完整，仅显示可核验小计的变化。"),
        ["UsageRevision"]=("Counts fell. Past usage may have been revised.", "数值减少，统计可能有修订。"),
        ["UsageScope"]=("Includes eligible root sessions in the selected log folder. Other windows and late log entries can affect totals.", "仅统计所选日志目录中符合条件的根会话。其他窗口和延迟写入也会影响总量。"),
        ["Speed"]=("Average speed · estimate", "平均速度 · 估算"), ["NetTime"]=("Net processing time", "净处理时间"),
        ["Weekly"]=("Weekly log snapshot", "周额度日志快照"), ["Remaining"]=("{0}% remaining", "剩余 {0}%"),
        ["Observed"]=("Observed: {0}", "记录时间：{0}"), ["Reset"]=("Resets: {0}", "重置时间：{0}"),
        ["NoWeekly"]=("No valid weekly snapshot", "暂无有效周额度快照"),
        ["ExpiredWeekly"]=("Snapshot expired", "快照已过期"),
        ["SpeedLabel"]=("Est. avg. speed", "平均速度 · 估算"),
        ["PauseShort"]=("Pause", "暂停"), ["ResumeShort"]=("Resume", "恢复"),
        ["NoLogsHint"]=("Finish a turn in Codex or check the log folder, then refresh.", "在 Codex 完成一轮对话，或检查日志目录后刷新。"),
        ["LoadingHint"]=("Reading local usage…", "正在读取本机用量…"),
        ["RetryHint"]=("Check the log folder, then press F5 to try again.", "请检查日志目录，然后按 F5 重试。"),
        ["PauseHint"]=("Automatic refresh is paused. Press F5 for a single update.", "已暂停自动刷新。按 F5 可单次更新。"),
        ["PartialHint"]=("Only a subtotal is available. See the notes below for missing data.", "这里只显示已核实的小计。可在下方查看缺失原因。"),
        ["MarkHint"]=("Compare later readings with this one until midnight or exit.", "与之后的读数比较。跨日或退出后自动清除。"),
        ["MarkNeedsData"]=("Refresh to get today's input and output before marking.", "刷新取得今天的输入和输出读数后，即可标记。"),
        ["NotLive"]=("Local log snapshot; live account allowance was not queried.", "来自本地日志；未查询实时账号额度。"),
        ["Details"]=("Breakdown and scope", "明细与统计范围"), ["Cache"]=("Cache hit rate", "缓存命中率"),
        ["CachedInput"]=("Cached input", "缓存输入"), ["Uncached"]=("Uncached input", "非缓存输入"),
        ["Reasoning"]=("Reasoning output", "推理输出"),
        ["WorkToday"]=("Today's work time", "今日工作总时长"),
        ["WorkOnDate"]=("Work time for that day", "当日工作总时长"),
        ["WorkTimeHint"]=("Root-session time including waits. Overlaps count once within the displayed day. After 15 minutes, open turns count only through the last verified request.",
            "当天主会话的时长包含等待，并行时段只计一次，跨日只计当天部分。超过 15 分钟仍未结束的回合，暂计至最后一笔可核实请求。"),
        ["Chats"]=("Chats", "会话"), ["Turns"]=("Turns", "回合"), ["ActiveTurns"]=("Active turns", "运行中回合"),
        ["Sources"]=("Sources", "日志来源"), ["Running"]=("{0} running", "{0} 个运行中"),
        ["UniqueRequests"]=("Unique requests", "去重请求数"),
        ["TurnTotalsMatched"]=("Turn totals matched", "回合对账相符"),
        ["CountedRequests"]=("{0} unique requests", "去重请求 {0} 笔"),
        ["CountedSources"]=("{0} log files", "日志来源 {0} 份"),
        ["OneRequest"]=("1 unique request", "去重请求 1 笔"),
        ["OneSource"]=("1 log file", "日志来源 1 份"),
        ["Coverage"]=("TPS: {0} included / {1} excluded", "TPS：纳入 {0} / 排除 {1}"),
        ["CoverageUnavailable"]=("TPS coverage: {0}", "TPS 覆盖：{0}"),
        ["Scope"]=("Root sessions in the selected log folder. Excludes subagents and cloud tasks.", "仅统计所选日志目录中的根会话。子代理与云任务不计入。"),
        ["Subsets"]=("Input includes cached input; output includes reasoning. Do not add these subsets again.", "输入包含缓存输入，输出包含推理输出；请勿重复相加。"),
        ["TpsExplanation"]=("Estimated TPS uses output and net time from the same eligible completed turns. TTFT and observed tool waits are merged before subtraction.", "估算 TPS 使用同一组可核验完成回合的输出与净时间；首 token 等待和工具等待合并后扣除。"),
        ["TpsLimit"]=("Whole-turn TTFT is not necessarily visible-text latency. Remaining time may include reasoning, network and scheduling; this is not pure generation TPS.", "整轮首 token 不一定等于可见首字；剩余时间可能包含推理、网络与调度，并非纯生成 TPS。"),
        ["WaitUnion"]=("Excluded TTFT and tool wait union", "已扣除的首 token 与工具等待并集"),
        ["Copy"]=("Copy stats", "复制统计"), ["Copied"]=("Copied", "已复制"), ["CopyFailed"]=("Copy failed; try again", "复制失败，请重试"),
        ["Refresh"]=("Refresh statistics", "刷新统计"), ["Folder"]=("Open log folder", "打开日志目录"),
        ["RefreshPending"]=("Request another refresh; repeated requests are combined", "请求后续刷新；重复请求会合并"),
        ["LegacyDiagnostic"]=("Legacy diagnostic (original text): {0}", "旧版诊断（原文）：{0}"),
        ["Exit"]=("Exit panel", "退出面板"), ["Hide"]=("Hide to tray (Esc)", "隐藏至托盘（Esc）"),
        ["CloseWindow"]=("Close window (Esc)", "关闭窗口（Esc）"),
        ["TemporarySettings"]=("Changes apply to this window only.", "更改只对当前独立窗口生效。"),
        ["Open"]=("Open daily statistics", "打开今日统计"), ["Pause"]=("Pause automatic refresh", "暂停自动刷新"),
        ["Resume"]=("Resume automatic refresh", "恢复自动刷新"), ["Paused"]=("Paused", "已暂停"),
        ["Refreshing"]=("Refreshing", "正在读取"), ["Exiting"]=("Exiting", "正在退出"), ["Waiting"]=("Waiting", "等待数据"),
        ["Local"]=("Local", "本地"), ["Partial"]=("Partial", "统计不完整"), ["Stale"]=("Stale", "数据已过期"),
        ["Matched"]=("Turns matched", "回合已对账"),
        ["LogDetails"]=("Log and timing details", "日志与计时详情"),
        ["LogLegacy"]=("Log details · older coverage uncertain", "日志详情 · 旧快照覆盖待确认"),
        ["AbortTiming"]=("An aborted turn has no turn ID. Its timing cannot be verified.", "中止记录缺少回合编号，无法核验相关耗时。"),
        ["NoData"]=("No data", "暂无数据"), ["Unavailable"]=("Unavailable", "不可用"), ["Demo"]=("Demo", "演示"),
        ["Updated"]=("Updated: {0}", "更新于：{0}"), ["NotUpdated"]=("Not updated yet", "尚未更新"),
        ["Retained"]=("Showing the last verified snapshot from {0}. These are not current statistics.", "显示 {0} 的上次可核验快照，并非当前统计。"),
        ["PausedNote"]=("Automatic refresh is paused. In-flight reads can finish; manual refresh still works.", "已暂停自动刷新；在途读取可完成，仍可手动刷新。"),
        ["RefreshFailed"]=("The last refresh failed. The dated snapshot is retained; retry when the source is available.", "最近一次刷新失败，保留带日期的原快照；来源可用后可重试。"),
        ["PartialNote"]=("Some source coverage is unavailable; only the verifiable subtotal is shown.", "部分来源覆盖无法确认，仅显示可核验小计。"),
        ["Settings"]=("Appearance and language", "外观与语言"), ["Theme"]=("Theme", "主题"), ["Language"]=("Language", "语言"),
        ["TraySettings"]=("Settings · Appearance, language and startup", "设置 · 外观、语言与启动"),
        ["LoginStartup"]=("Start when I sign in to Windows", "登录 Windows 后自动启动"),
        ["StartupHint"]=("Start in the tray without opening the panel.", "仅常驻托盘，不自动弹出面板。"),
        ["StartupOther"]=("Another copy or data folder is set to start. Select to switch to this one.", "启动项指向其他版本或数据目录。勾选即可改用当前版本和目录。"),
        ["StartupConflict"]=("A different shortcut already uses this name. It was left unchanged.", "启动文件夹中已有同名文件，已保留原文件。"),
        ["StartupFailedWrite"]=("Cannot update the shortcut. Check access to the Windows Startup folder.", "未能更改启动项，请检查启动文件夹权限。"),
        ["StartupUnavailable"]=("Cannot read the Windows Startup shortcut.", "无法读取 Windows 启动项。"),
        ["System"]=("System", "跟随系统"), ["Light"]=("Light", "浅色"), ["Dark"]=("Dark", "深色"),
        ["English"]=("English", "English"), ["Chinese"]=("简体中文", "简体中文"),
        ["SettingsProblem"]=("Preferences could not be read or saved. This session can continue with the selected defaults.", "偏好设置无法读取或保存；本次仍可使用当前选择或默认设置。"),
        ["FolderMissing"]=("The selected log folder does not exist yet.", "所选日志目录尚不存在。"),
        ["FolderFailed"]=("The log folder could not be opened.", "无法打开日志目录。"),
        ["DemoFolder"]=("Demo mode does not access real logs.", "演示模式不访问真实日志。"),
        ["Status"]=("Status", "状态"), ["SnapshotDate"]=("Snapshot date", "快照日期"),
        ["Seconds"]=("{0} seconds", "{0} 秒"), ["UnknownIssue"]=("Diagnostic: {0}", "诊断：{0}"),
        ["TrayTotal"]=("Daily total {0} tokens", "今日总 token {0}"), ["TraySnapshot"]=("Snapshot {0}: {1} tokens", "{0} 快照：{1} token"),
        ["CopyAccessible"]=("Copy exact statistics, date, scope and data quality", "复制精确统计、日期、范围与数据状态"),
        ["OperationFailed"]=("This operation could not be completed. Please refresh or restart the panel.", "这次操作未能完成，请刷新或重新启动面板。"),
        ["StartupFailed"]=("The panel could not start. Check the selected paths and required Windows Desktop Runtime, or use the self-contained package.", "面板无法启动。请检查所选路径和 Windows Desktop Runtime，或使用自包含版本。")
    };
}
