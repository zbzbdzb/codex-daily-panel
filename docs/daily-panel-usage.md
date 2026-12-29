# CodexDaily v0.3.1 使用说明

CodexDaily 在 Windows x64 托盘中显示本机 Codex 的今日用量。解压完整目录，双击 `CodexDaily.exe`，再点击通知区域的蓝底白色柱状图。找不到时，展开任务栏的 **∧** 隐藏图标区，或在解压目录的 PowerShell 中运行以下命令。

```powershell
.\CodexDaily.exe --show
```

使用 [GitHub Releases](https://github.com/zbzbdzb/codex-daily-panel/releases) 提供的自包含 ZIP 时，解压后即可启动。请保留同目录的全部文件。可在 `BUILD-PROVENANCE.json` 中查看交付类型。`selfContained=true` 表示包内带有运行时，`false` 需要另有 .NET 10 Windows Desktop Runtime。

## 启动与日常操作

| 操作 | 结果 |
| --- | --- |
| 直接运行 | 首次启动后驻留托盘，不占任务栏。再运行一次可打开已有面板。 |
| `.\CodexDaily.exe --window` | 打开独立的实时窗口。不新增托盘图标，不影响已有实例。拖动标题可移动窗口，切换应用时保持打开，按 Esc 或点 × 可退出该窗口。外观和语言更改只对当前窗口生效。 |
| 顶部的暂停、恢复按钮 | 与托盘右键菜单共用一个状态，只控制面板的自动读取。 |
| **F5** 或底部刷新按钮 | 立即请求一次读取。自动刷新暂停时也能使用。 |
| **Ctrl+C** 或复制统计 | 复制当前语言的统计。能取得读数时，包含精确整数、日期、更新时间、范围、估算口径和数据质量。没有快照时会给出标题、无数据及可用原因。 |
| **Esc**、**×** 或点击外部 | 收起面板，后台继续运行。下拉框展开时，第一次 Esc 只关闭列表。 |
| 文件夹图标 | 打开当前日志的 `sessions` 目录。若它不存在，尝试打开所选日志根目录。 |
| 电源按钮或托盘菜单的退出面板 | 停止新刷新，取消当前读取并等待收尾，然后退出。 |

键盘快捷键在面板获得焦点、下拉列表收起时使用。复制后会短暂显示“已复制”，写入失败时会提示重试。滚动查看“明细与统计范围”中的缓存、推理、会话、回合、计时覆盖和时区。底部操作按钮保持可见。

通常每 10 秒读取一次。首次启动或跨日时，面板在后台分批读取当前日志，文件较大时需要多等片刻。积压仍在增长时，每秒继续读取。面板隐藏时仍会刷新。暂停后已经开始的读取可以完成，恢复会请求一次新读取。忙时连续手动刷新会合并为至多一次后续读取。托盘提示会列出总 token、估算速度和状态。

升级前请在托盘菜单中退出旧版，再从新目录运行 `CodexDaily.exe --show`。普通模式以当前用户和规范化的日志根目录区分实例。再次打开同一路径时，程序请求现有窗口显示在鼠标指针所在的屏幕上，新进程随后退出。只改 `--settings-dir` 不会另开实例。不同日志根可以各自运行。路径规范化无法识别所有符号链接、联接和短路径别名。演示、渲染、快照模式独立运行。

## 看一段工作期间的用量变化

1. 等待面板出现今天的输入、输出和总量。需要时按 **F5**，等“正在读取”消失，再点**记下当前值**。
2. 收起面板继续工作。回来后查看**自标记以来的变化**。时间取自两次统计读数，可能早于点击时间。
3. 例如开始时输入 300、输出 120，后来输入 400、输出 160，变化就是输入 `+100`、输出 `+40`、合计 `+140`。按 **Ctrl+C** 还会复制这段比较、起止时间和适用范围。
4. 要从当前数字重新计量，点**重新标记**。点**清除**会停止比较并恢复普通复制。隐藏、切换语言或主题都会保留标记。本地日期变化或退出程序后清除。

变化涵盖本机纳入统计的主会话与子代理去重合计。其他窗口、迟到的日志和对原记录的修订都可能影响结果。数字减少时保留负号并给出提示。任一端统计不完整时会注明比较的是可核验小计。数据未知、过期、读取失败、计数溢出或时间回退时，面板不会给出猜测的差值。当天重新取得可靠读数后，可以继续使用原标记。

标记仅存于当前进程内。另行运行 `--snapshot` 导出的是数值快照，不含窗口中的标记和差值。

## 登录 Windows 后自动启动

右键点击托盘图标，或展开面板底部的**设置 · 外观、语言与启动**，勾选**登录 Windows 后自动启动**。默认关闭。下次登录时仅显示托盘图标，同一数据目录已有实例时也不会唤起面板。取消勾选后，当前实例仍会运行到你手动退出。演示和独立窗口没有此开关。

启动项保存在当前用户的启动文件夹（`shell:startup`）中，名称为 `CodexDaily.lnk`。快捷方式指向当前程序，参数包含 `--autostart`、当前日志目录及明确指定的设置目录。每个 Windows 账户只有一个由该开关管理的快捷方式。换目录或换版本时，请在新的托盘实例中勾选开关以更新指向。程序不会接管不属于它的同名文件。

开关反映快捷方式的配置。如果登录后未启动，请确认解压目录仍可访问，并在 Windows 的“设置 → 应用 → 启动”中检查是否被系统禁用。

## 外观、语言与设置位置

展开“设置 · 外观、语言与启动 / Settings · Appearance, language and startup”。独立窗口和演示中显示为“外观与语言 / Appearance and language”。

- 主题：跟随系统 / System、浅色 / Light、深色 / Dark。默认跟随 Windows 的应用主题。
- 语言：跟随系统 / System、简体中文、English。系统 UI 语言以 `zh` 开头时选择简体中文，其他语言选择 English。

选择后应用于当前面板、托盘菜单和复制文字。`settings.json` 只保存 schema 版本、主题、语言。该文件不保存日志 home、暂停状态或统计数据。程序不读取 Codex 的私人外观配置。

默认文件是 `%LOCALAPPDATA%\CodexDaily\settings.json`。传入 `--settings-dir <目录>` 后，程序只使用指定目录内的 `settings.json`。即使保存失败，也不会改用默认路径。保存先写临时文件，再在同一目录整体替换。

没有设置文件时使用系统默认值。遇到损坏、无法读取、版本不支持或超过 16 KiB 的文件，会显示提示并使用默认值。保存失败时仍能在本次会话中使用所选主题和语言。手动编辑只接受三个不重复的字段，枚举区分大小写。

```json
{"schemaVersion": 1, "theme": "Dark", "language": "ZhCN"}
```

主题可选 `System`、`Light` 和 `Dark`，语言可选 `System`、`ZhCN` 和 `EnUS`。

普通 demo 和 render 也会读取所选设置，demo 中的外观选择可以保存。`--help`、`--version` 与 snapshot 不加载设置。需要完全隔离的演示或渲染时，也请显式传入 `--settings-dir`。

## 如何看用量趋势

**近 7 天**显示本机日历中的今天及前六天。柱高按七天内的最高用量缩放。点选日期，或用 Tab 选中日期后按空格，查看当天的精确总量、输入和输出。再次点选可收起。**本月累计**从本地时间本月 1 日零点算到本次读数，月初的七天图可以包含上月日期。展开**本月明细**可查看有记录的天数、逐日用量和两个区间的精确合计。

**昨日全天**旁的百分比按“今日截至更新时间的用量减去昨日全天用量，再除以昨日全天用量”计算。昨天为零、任一日缺少可靠数字或历史只能给出小计时，省略百分比。旧日期或过期快照不显示相对日期趋势。

只合计有记录的本机主会话和子代理。无记录的日期显示 `—`，已知零用量显示 `0`。历史统计读取从月初和七天起点中较早者起更新的日志，文件的修改时间用于选择来源，请求的首次发生时间决定归属日期。镜像、修订和子代理沿用今日统计的处理方式。发现历史来源缺失、读取失败或历史回合短缺时，卡片会标出可核验小计。当日的“日志来源”仅指当日监测文件。导出的 JSON 保留主会话兼容字段，在 `History.Days` 中提供日期、输入、输出、总量和请求数，并提供 `WeekTotal`、`MonthTotal`、`MonthDaysRecorded` 和 `HasGaps`。

Windows 有时会在文件仍打开时保留较早的修改时间。如果历史扫描范围内的文件含有当天的回合起止、中止或请求记录，面板会将它交给当日监测器，补读完整计时依据并复用原来的请求去重规则。修改时间早于整个扫描范围且从未被发现的文件仍有可能缺失。

## 用量分析

从主面板顶部或托盘右键菜单打开**用量分析**，也可以运行 `CodexDaily.exe --analysis`。新窗口和主面板共用同一次读取。默认显示本月至今的去重合计。点击上方的今天、昨天、近 7 天或本月，再点去重合计、主会话或子代理卡片，缓存与排行就会切换到相应范围。F5 刷新，Esc 返回上一级或关闭分析窗口，关闭分析窗口后托盘继续运行。

- **用量构成**按请求归属拆分。主会话包含普通独立对话和分叉会话，子代理按会话元数据判断。沿父链归到主对话，找不到父对话的代理列在“未关联父对话”。同一根回合中的不同请求独立计数。相同响应在同一根回合有镜像时只计一次，主会话优先。镜像金额冲突时提示缺口。没有可核验请求的日子显示 `—`。有主会话记录但没有子代理请求时，子代理显示 `0`。
- **缓存输入占比**用所选范围的缓存输入之和除以全部输入之和。非缓存输入等于全部输入减去缓存输入。无输入或缓存数量未知时，比例显示 `—`。这个比例只描述输入 Token 的构成。点击**逐日明细**可看整个可用日期范围的缓存与非缓存输入，点击一天查看当天排行。
- **用量排行**默认按总 Token 从高到低排列。点击非缓存输入、输出、请求数等列头可以换指标，右侧占比也随之改变。筛选名称时保留原名次和占比分母。点击一行可以看该项的用量构成和关联分组。各张榜分别拆解同一批请求，不能把三张榜相加。
- **对话**默认直接显示 Codex 本机索引 `session_index.jsonl` 中的最新标题，长标题自动换行。同名对话各自保留原名，名次单列。点进一条可查看主会话及各子代理、项目和模型。索引缺少标题时显示“标题暂不可用”，不会用消息正文猜测标题。主动点击**隐藏名称**可遮住标题，点击**显示名称**恢复。
- **项目**默认按回合工作目录分别统计，缺少回合路径时退回会话初始目录。一个对话可以跨项目。托盘版在项目榜点击**项目归类**，给多个路径填写同名项目即可合并。规则包括子目录，优先匹配最长的完整目录前缀。清空名称可移除该规则。只在明确保存时写入设置目录的 `projects.json`。演示和独立窗口不写入项目规则。
- **模型**优先使用请求中记录的模型。缺失时只取同一线程、同一回合及同一根回合的唯一模型配置。无法确定的请求列在“未知模型”。推断数量可在模型榜下方或该行提示中查看。

分享截图前可点**隐藏名称**，遮住对话、目录和项目名。主面板的复制统计包含去重合计、主会话与子代理小计、缓存与非缓存输入。名称、目录、请求标识和榜单不写入复制文本或 JSON。

为兼容旧脚本，`--snapshot` 顶层的用量字段、`RequestCount`、回合对账数量和 `History` 保持主会话范围。使用 **`Analysis.Days`** 获取与面板一致的逐日数据。每项的 `Day` 是本机日期，`Main`、`Agents`、`Combined` 分别提供主会话、子代理和去重合计的 `Input`、`Cached`、`Uncached`、`Output`、`Reasoning`、`Total`、`Requests` 和 `CacheRate`。比例为 0 到 1 的小数。最后一天的 `Combined` 对应面板当日读数。`MatchedTurns`、`Turns` 对应合计对账数量，`Mirrors` 表示排除的镜像数量，`Analysis.HasGaps` 表示存在未确认覆盖的来源或记录。旧格式快照仅作为检查依据。

## 怎样理解状态

活动状态与数据质量分别显示，可以同时出现，例如“已暂停 + 统计不完整”或“正在读取 + 数据已过期”。

| 显示 | 含义 |
| --- | --- |
| 正在读取 / Refreshing、已暂停 / Paused、正在退出 / Exiting | 当前读取与界面操作状态。不等于 token 是否完整 |
| 回合已对账 / Turns matched | 今日已计入请求的回合都与可核验累计量相符。旧快照或未落盘请求的覆盖仍有限制 |
| 统计不完整 / Partial | 发现可能影响 token 用量的来源缺失、请求冲突或明细短缺等问题。查看下方原因 |
| 暂无数据 / No data、不可用 / Unavailable、`—` | 没有可靠数值。不自动当作 0 |
| 数据已过期 / Stale | 保留的快照不再代表当前统计，仍显示其原日期与更新时间 |
| 本地 / Local | 当前可见数据没有触发上述质量标记，不证明账号账单完整 |

整轮刷新异常可以保留上一次成功快照，但会标记过期和失败原因。跨越本地日期或快照时间晚于当前时钟，也会标为过期。收到新的 Partial 快照后显示新的可核验小计，不拿旧的较大数字填补缺失。

暂停时保留上次数据及日期，界面仍会检查日期和周额度快照有效期。打开面板或复制时也重新检查。过期快照不显示为当前运行中回合。暂停、退出或活动观察过旧时，运行中回合显示不可用。旧 token、TPS 和工作总时长可以作为带日期的快照保留。跨日后，旧读数标为“当日工作总时长”，直到取得今天的快照。周额度到期、观察时间在未来或整体快照过期时不继续展示为有效周额度。

**日志与计时详情**默认收起，保留中止记录、计时覆盖、活动判断和额度快照等说明。已计入回合全部核对相符时，未确认覆盖的旧快照会在“日志详情”入口标注，展开可看具体限制。未全部核对相符且旧快照覆盖未知时，仍会直接提示风险。复制统计会保留详细说明。JSON 中的 `IsPartial` 和 `Status` 仍包括计时等整体诊断，不能仅凭该标记判断 token 总量。只有缺少回合标识的有效中止记录导致来源告警时，来源诊断才会注明 `scope=abort_timing`。

## 统计范围

- 本机时区的今日请求，来自选定 home 下的 `sessions` 和 `archived_sessions`。路径按显式 `--codex-home <目录>`、非空白的 `CODEX_HOME`、用户目录的 `.codex` 的顺序确定。
- 用量包含本机可核验的主会话和子代理请求。工作时长、速度与会话活动沿用主会话范围。云端未落入本机日志的用量和其他设备数据不在范围内。
- 面板检查两个目录中当天更新的所有合格日志，也包括保存在旧日期目录、今天继续写入的会话。遇到锁定、损坏或无法访问的文件时，面板保留可核验小计，也会说明数据可能不完整。
- **去重请求数**按本机主会话与子代理中符合条件的请求身份计算。归档副本和修订不会增加请求数。**日志来源**是纳入监测的文件数，可能包括副本或暂时锁定的文件。JSON 中对应当日 `Analysis.Days` 的 `Combined.Requests` 和顶层 `SourceCount`。
- **回合对账相符**的分母是今天有已计入请求的回合数，分子是请求合计与最新有效回合快照的输入、输出、缓存、推理和总量都一致的回合数。例子中的 `9/10` 表示 10 个回合中有 9 个核对相符。JSON 中当日 `Analysis.Days` 的 `MatchedTurns` 和 `Turns` 与面板一致。跨午夜的回合用全部请求核对，今日用量只取今天发生的请求。核对相符不保证未落盘的请求或旧格式快照均已覆盖。
- 回合尚未结束时也会核对。有效回合累计总量大于请求合计时，面板会提示可能缺少请求，继续保留已核实的小计。缺失、冲突或较小的快照不能证明少了多少用量。程序不会直接用快照补差。
- 每批读取最多 4 MiB。面板与命令行快照分批读到本轮观察到的文件长度，后续追加继续从已读位置处理。v0.2.1 取消了原先按文件数和事件数截断用量的限制。内存需求取决于实际统计事件、身份和时间证据的数量。监测器读完一整行到文件末尾后会释放行缓冲区。
- 普通统计行的读取上限是 4 MiB。超大行使用流式校验，只有结构完整且类型明确的 `response_item`、`turn_context`、`compacted` 或 `event_msg.item_completed` 通知可以丢弃正文。工具事件只提取允许的时序字段。无法识别的超大工具时序会影响速度估算。超大的统计行、未知类型、存在歧义或损坏的行仍会触发不完整提示。
- 只投影统计字段到内存。不保存聊天正文、不读取认证文件、不发起账号查询。日志以只读共享方式打开。统计不会写回 Codex。
- 历史分类、首现、闭合及冲突依据只保留在当前 monitor 实例内。重启后的新实例无法证明启动前已丢失来源的完整性。头部/读取边界探针也不保证发现任意内部改写。证据容量不足或未知尾部可能使统计继续保守地标记 Partial。

## 数值含义

大数可能以 K、M、B、T 或科学计数法缩写。缩写下方显示完整整数。短数字只显示一次。速度以每秒输出 token 数（tok/s）表示。

**总输入 / 总输出（Total input/output）** 为今日按请求身份去重的输入和输出。每个请求按最早有效发生时间归入日期，最后有效修订替换 token 数值。午夜之后收到的修订不会变成另一天的新请求。缓存是输入的一部分，推理是输出的一部分。两者不能再次加到总量中。旧格式 token_count 累计快照不相加。仅有旧格式时不编造今日总量。缺失数值显示 `—`。

已知为零的统计仍显示 `0`。`No data` 不是零用量的证明。缺失依据仍影响当前统计时保留 Partial。依据恢复或不再影响当前统计后解除对应提示。其他缺失或冲突仍可使整体保持 Partial，恢复冲突记录不自动恢复时长/TPS 资格。`Partial=false` 不代表完整账号账单。

同一天混合出现现代请求和旧格式快照时，若无法证明快照已被现代请求覆盖，面板会保留可核验小计，并提示“为避免重复，旧格式快照未另行累加，可能漏计。”其他会话或回合存在现代请求，不能消除这项提示。已完整对账的镜像快照不会重复累计或触发这项告警。

**总 token（Total tokens）** 为输入与输出相加，在面板、托盘提示和复制统计中同时提供。缓存和推理不再另加。输入或输出未知、无效或总和超出整数范围时保持未知。统计不完整时托盘提示同时包含“统计不完整 / Partial”状态。

**平均速度 · 估算（Est. avg. speed）** 使用当天合格完成回合的输出 token，除以同一组回合的净处理秒数。每回合先将首 token 等待和工具等待合并，重叠区间只扣一次。不同回合分别累计。

- 首 token 延迟（TTFT）来自完成记录的 `time_to_first_token_ms`。这是整轮等待时间，和界面上看到第一个字的时间可能不同。它也不能还原工具返回后每次模型请求的首字等待。
- 工具等待按调用与返回时间戳配对估算。扣除已知等待后，仍可能包含推理、网络和调度时间，因此不能用来衡量实时解码速度。

运行中、跨日、缺少可靠时长或 TTFT、工具配对有疑问、数据无法对账以及净时间不为正的回合都不计入速度。缺失的等待时间不会按零处理。“明细与统计范围”列出纳入和排除的完成回合数，复制统计还列出合并后扣除的等待总时长。因此当天总输出与估算速度乘以净处理时间的结果可能不同。

开始/结束事件与声明耗时相差超过 1 秒或声明耗时的 5%（取较大值）时，该回合不计速度。回合结束后收到的有效修订，仍按原始发生时间定位。只有最终 token 和回合快照能重新对账时才保留该回合 TPS。缺少真实回合内发生证据时，不臆造开始时间。

同一实例曾观察到的唯一历史开始记录，即使暂时无法再次读取，仍可用于排除同一回合中互相矛盾的耗时声明。程序不会用它补齐缺失的活动区间、TTFT、处理时间或 token。能核实 token 数并不保证能估算速度。

**今日工作总时长（Today's work time）** 在主面板显示。按本地时间把主会话中有起止依据的回合裁剪到今天零点至当前时刻，再合并重叠区间。包含首 token 和工具等待，不计回合间的空档。例如两个任务分别在 09:00–09:40 和 09:20–10:00 运行，合计 1 小时。这个数字反映日志中可观察的任务时长，不能当作人工工时或后台连续运行的证明。

对仍未结束的回合，仅考虑主会话最近一次、未被其他记录排除的开始事件。开始后 15 分钟内暂计到当前时刻。超过 15 分钟时，若本回合的请求能完整对账，暂计至最后一笔请求的首次发生时刻，未确认的尾段会回退。修订、重复副本不会延长时长。此时不据此推断回合仍在运行。收到有效结束记录后再合并完整区间。没有可核实的区间时显示 `—`。快照中的字段仍为 `ActiveSeconds`。

**净处理时间（Net processing time）** 在“明细与统计范围”中显示。它只累加纳入估算速度的回合在扣除已知等待后的时长，对应快照中的 `ProcessingSeconds`。复制统计同时保留这两种时长。

**周额度日志快照（Weekly log snapshot）** 读取本机日志中有效的 10080 分钟窗口。进度条表示剩余比例 `100 − usedPercent`，旁边显示观测时间和重置时间。真实用尽显示 `0%`，仍有极少量余额时显示 `<0.1%`。接近全满的非满额读数显示 `>99.9%`。

有重置时间的记录在到期时失效。没有重置时间时，读数超过 15 分钟即失效。能确认唯一有效记录到期时显示“快照已过期”。缺少可靠记录时显示“暂无有效周额度快照”。两种状态都不显示进度条。多个有效额度窗口存在歧义时不合并。程序不查询实时账号额度，也不从 token 总量推算余额。

## 命令行与隔离使用

日志 home 的优先级是显式 `--codex-home`、非空白 `CODEX_HOME`、用户目录下的 `.codex`。路径按启动时的工作目录解析为绝对路径。`--settings-dir` 只选择偏好设置，不改变日志 home。

| 参数 | 行为 |
| --- | --- |
| `--codex-home <目录>` | 明确选择日志 home。读取 `sessions` 与 `archived_sessions`，显示对话名时另读 `session_index.jsonl` |
| `--settings-dir <目录>` | 明确选择主题、语言和项目归类设置目录 |
| `--show` | 启动后直接显示面板，支持与 `--demo` 一起使用。不能和 `--snapshot` 或 `--render` 同时使用。 |
| `--analysis` | 打开用量分析，支持 `--demo`。与 `--show`、`--window`、登录启动、快照和渲染选项互斥。 |
| `--startup on`、`--startup off`、`--startup status` | 创建或更新、移除、查询当前用户的启动快捷方式，然后退出。可附加目录参数，不读取日志。 |
| `--autostart` | 供登录快捷方式使用。仅启动托盘，若同一目录已有实例则直接退出。可附加目录参数，不能与其他操作组合。 |
| `--window` | 独立窗口模式，支持 `--demo`。不能与 `--show`、`--snapshot` 或 `--render` 同时使用。 |
| `--demo` | 使用合成演示数值，不读取真实日志。时间标签按当前时间生成 |
| `--render <PNG路径>` | 隐含 demo，按所选设置渲染后退出。输出固定为 144 DPI，主题和语言按设置文件确定 |
| `--snapshot <JSON路径>` | 导出数字快照后退出。可与 `--demo` 组合导出演示快照 |
| `--help` | 输出帮助，不解析 home、读取日志或加载设置 |
| `--version` | 输出构建版本后退出，不读取日志或加载设置 |

选项名区分大小写。超过64个参数、未知选项、缺少值或路径值以 `--` 开头时返回2。重复的带值选项使用最后一次值。

`--help` / `--version` 在上述语法检查通过后直接返回：不解析路径、不读取日志或设置，也不再检查 show、render、snapshot 的互斥关系。两者同时出现时帮助优先。因此有效信息查询可以忽略不适用的路径或输出组合，但不能忽略未知选项和缺值。

执行实际操作时，`--analysis`、`--show`、`--render`、`--snapshot` 四项至多选一。无效或空白路径返回 2。路径规范化拒绝设备路径、保留设备名、文件流及不支持的字符等。该检查不证明目标存在或可写。实际读写失败另按执行结果处理。

| 退出码 | 含义 |
| --- | --- |
| `0` | 正常完成/退出，或收到既有普通实例的本地激活协议确认。协议确认不单独证明窗口已可见 |
| `1` | 执行失败，例如输出不可写、启动失败或已有实例无法激活 |
| `2` | 参数或路径无效 |
| `3` | 已写入可核验的快照，初次扫描及一次补读后仍有积压。持续写入或文件被替换时可稍后再试 |

snapshot 返回 0 不要求 `IsPartial=false`，也不证明真实账号完整。输出文件的父目录必须已存在。render/snapshot 会覆盖指定的已有文件，请选择新路径。snapshot 失败时尽力写入异常类型。输出本身不可写时可能没有 JSON 文件，避免因此再次抛出写入异常。程序是 WinExe。从 PowerShell 观察退出码时可用 `Start-Process -Wait -PassThru`，不要把异步启动完成当作应用已退出。

普通 EXE 的合成隔离示例（先创建相应的物理目录）。

```powershell
.\CodexDaily.exe --codex-home .\synthetic-home --settings-dir .\synthetic-settings
.\CodexDaily.exe --show --demo --settings-dir .\synthetic-demo-settings
.\CodexDaily.exe --demo --snapshot .\synthetic-output\demo.json
.\CodexDaily.exe --help
.\CodexDaily.exe --version
```

测试目录及上级目录应避免联接或链接到真实数据。显式指定日志和设置路径只是选择文件位置。如需测试普通托盘行为，请使用第一条命令。

## 升级与移除

升级时先从应用菜单正常退出旧实例，把新包完整解压到新目录，再启动新 EXE。不要覆盖仍在运行的目录。只复制 EXE 或混用 Core、DailyCore、面板 DLL 会失去构建身份保证。默认偏好设置位于解压目录外，因此新目录仍会读取同一份主题/语言设置。使用不同 `--settings-dir` 可独立保存偏好。

没有安装程序或后台服务。移除前请先取消勾选登录启动（或执行 `CodexDaily.exe --startup off`），再正常退出并删除不再需要的解压目录。若也要清除偏好，另行处理 `%LOCALAPPDATA%\CodexDaily\settings.json`、同目录的 `projects.json` 或自己指定设置目录内的文件。删除程序目录不会自动清除外部偏好或启动快捷方式，日志 home 不属于卸载范围。自包含包内的 Microsoft .NET 许可随 `licenses` 目录保留。

## 构建与验证

产品源码固定 .NET SDK `10.0.402`，目标 .NET 10。自包含构建固定 runtime `10.0.13`。原九份 Core 源码和冻结 DLL 保留不变，历史字节核验单独使用 SDK `9.0.318`，不要求新产品 DLL 与旧 DLL 哈希相同。

源码构建脚本 `scripts/build-daily-panel.ps1` 需要干净且已提交的源码和全新的输出目录。默认执行框架依赖 Release、回归和来源校验。生成自包含 ZIP 还需指定 `-Package` 和已核验的 Microsoft 运行时包目录。详见源码仓库中的 `docs/build-v020.md`。开发脚本不随 ZIP 分发。

可用交付目录的 `BUILD-PROVENANCE.json` 和 `--version` 核对源码提交与构建身份。对应的 GitHub Release 和 PR 记录实际验收的附件、时间、环境与限制。合成测试和窗口渲染只覆盖标明的条件，无法代表其他设备、所有缩放值、真实账号或长期稳定性。

历史修复验证期间，SDK 曾自动生成并安装 ASP.NET Core HTTPS 开发证书，未核到撤销或清理记录。运行构建命令前请设置 `DOTNET_GENERATE_ASPNET_CERTIFICATE=false`。现有脚本也设置该变量。移除应用不会处理历史开发证书。

## English quick start

Extract the complete Windows x64 ZIP into a new folder. Run `CodexDaily.exe` and click the blue bar-chart icon in the notification area. You can also launch `CodexDaily.exe --show` to open the panel immediately. A second launch with the same user and log directory asks the existing instance to show its panel on the screen under the pointer. Self-contained builds include the runtime. Framework-dependent builds require .NET 10 Windows Desktop Runtime.

- **Usage analysis** opens from the tray, panel or `CodexDaily.exe --analysis`. Choose a date range and select Combined, Main chats or Subagents. View daily cached and uncached input, then sort chats, projects or models. Select an entry for its breakdown. Group folders using project names and hide local names before sharing screenshots. Project rules are stored in `projects.json` only when saved. Chat names come from the local `session_index.jsonl` when available.
- **Mark usage** saves today's current reading in memory. For example, a total of 420 followed by 560 shows **+140**. The comparison includes other local chats and subagents, delayed entries and corrections. A decrease keeps its sign. The timestamps are reading times. **Reset mark** starts again, and **Clear** removes the comparison. Leaving the panel hidden keeps the mark until the local date changes or the app exits.
- **Pause** and **Resume** control automatic refresh from either the panel or the tray. An in-flight read can finish. Press **F5** to request one read even while paused. **Ctrl+C** copies exact counts, dates, scope, timing notes, quality and any active comparison. Shortcuts apply while the panel has focus and the pickers are closed.
- **Esc**, clicking outside or the close button hides the panel. Press Esc once to close an open picker. Use **Exit panel** or the power button to quit.
- **Appearance and language** offers System, Light and Dark themes plus System, Simplified Chinese and English. Preferences are stored in `%LOCALAPPDATA%\CodexDaily\settings.json`. Use `--settings-dir` to choose a different location.

**Partial** means only a verifiable subtotal is available. Comparisons keep this qualification if either reading is partial. **Stale** shows an earlier dated reading. Missing counts appear as a dash. Missing, stale or reversed readings cannot produce a new delta.

The panel scans eligible files in both `sessions` and `archived_sessions` in batches. The total card shows the number of unique local requests and monitored files. Replayed requests count once, and corrections stay on the original day. Legacy cumulative snapshots may overlap with known requests, so they are never added separately. A locked or malformed log can also trigger a coverage warning. Local subagent usage is included. Work time and speed cover main chats only. Remote-only tasks and other computers are excluded. The JSON snapshot includes `Analysis.Days` with `Main`, `Agents` and `Combined`. Its original top-level usage fields retain main-chat totals. Exit an older tray instance before opening an updated build.

The weekly bar shows the remaining balance reported in a local log. Zero, expired and missing balances have different displays. A log snapshot may lag behind actual account usage. For an isolated example, use `CodexDaily.exe --demo --show --settings-dir .\example-settings`. Use `--codex-home` to select a log root. Do not combine `--analysis`, `--show`, `--render` or `--snapshot` with one another. The JSON snapshot does not contain the in-memory mark.
