# CodexDaily v0.2.0 使用说明

CodexDaily 在 Windows x64 托盘中显示本机 Codex 的今日用量。解压完整目录，双击 `CodexDaily.exe`，再点击通知区域的蓝底白色柱状图。找不到时，展开任务栏的 **∧** 隐藏图标区，或在解压目录的 PowerShell 中运行以下命令。

```powershell
.\CodexDaily.exe --show
```

使用 [GitHub Releases](https://github.com/zbzbdzb/codex-daily-panel/releases) 提供的自包含 ZIP 时，解压后即可启动。请保留同目录的全部文件。可在 `BUILD-PROVENANCE.json` 中查看交付类型。`selfContained=true` 表示包内带有运行时，`false` 需要另有 .NET 10 Windows Desktop Runtime。

## 启动与日常操作

| 操作 | 结果 |
| --- | --- |
| 直接运行 | 首次启动后驻留托盘，不占任务栏。再运行一次可打开已有面板。 |
| 顶部的暂停、恢复按钮 | 与托盘右键菜单共用一个状态，只控制面板的自动读取。 |
| **F5** 或底部刷新按钮 | 立即请求一次读取。自动刷新暂停时也能使用。 |
| **Ctrl+C** 或复制统计 | 复制当前语言的统计。能取得读数时，包含精确整数、日期、更新时间、范围、估算口径和数据质量。没有快照时会给出标题、无数据及可用原因。 |
| **Esc**、**×** 或点击外部 | 收起面板，后台继续运行。下拉框展开时，第一次 Esc 只关闭列表。 |
| 文件夹图标 | 打开当前日志的 `sessions` 目录。若它不存在，尝试打开所选日志根目录。 |
| 电源按钮或托盘菜单的退出面板 | 停止新刷新，取消当前读取并等待收尾，然后退出。 |

键盘快捷键在面板获得焦点、下拉列表收起时使用。复制后会短暂显示“已复制”，写入失败时会提示重试。滚动查看“明细与统计范围”中的缓存、推理、会话、回合、计时覆盖和时区。底部操作按钮保持可见。

通常每 10 秒读取一次，读取积压时每秒继续。面板隐藏时仍会刷新。暂停后已经开始的读取可以完成，恢复会请求一次新读取。忙时连续手动刷新会合并为至多一次后续读取。托盘提示会列出总 token、估算速度和状态。

普通模式以当前用户和规范化的日志根目录区分实例。再次打开同一路径时，程序请求现有窗口显示在鼠标指针所在的屏幕上，新进程随后退出。只改 `--settings-dir` 不会另开实例。不同日志根可以各自运行。路径规范化无法识别所有符号链接、联接和短路径别名。演示、渲染、快照模式独立运行。

## 看一段工作期间的用量变化

1. 等待面板出现今天的输入、输出和总量。需要时按 **F5**，等“正在读取”消失，再点**记下当前值**。
2. 收起面板继续工作。回来后查看**自标记以来的变化**。时间取自两次统计读数，可能早于点击时间。
3. 例如开始时输入 300、输出 120，后来输入 400、输出 160，变化就是输入 `+100`、输出 `+40`、合计 `+140`。按 **Ctrl+C** 还会复制这段比较、起止时间和适用范围。
4. 要从当前数字重新计量，点**重新标记**。点**清除**会停止比较并恢复普通复制。隐藏、切换语言或主题都会保留标记。本地日期变化或退出程序后清除。

变化涵盖本机纳入统计的所有根会话。其他窗口、迟到的日志和对原记录的修订都可能影响结果。数字减少时保留负号并给出提示。任一端统计不完整时会注明比较的是可核验小计。数据未知、过期、读取失败、计数溢出或时间回退时，面板不会给出猜测的差值。当天重新取得可靠读数后，可以继续使用原标记。

标记仅存于当前进程内。另行运行 `--snapshot` 导出的是数值快照，不含窗口中的标记和差值。

## 外观、语言与设置位置

展开“外观与语言 / Appearance and language”。

- 主题：跟随系统 / System、浅色 / Light、深色 / Dark。默认跟随 Windows 的应用主题。
- 语言：跟随系统 / System、简体中文、English。系统 UI 语言以 `zh` 开头时选择简体中文，其他语言选择 English。

选择后应用于当前面板、托盘菜单和复制文字。设置只保存 schema 版本、主题、语言。不保存日志 home、暂停状态或统计数据，不读取 Codex 的私人外观配置。

默认文件是 `%LOCALAPPDATA%\CodexDaily\settings.json`。传入 `--settings-dir <目录>` 后，程序只使用指定目录内的 `settings.json`。即使保存失败，也不会改用默认路径。保存先写临时文件，再在同一目录整体替换。

没有设置文件时使用系统默认值。遇到损坏、无法读取、版本不支持或超过 16 KiB 的文件，会显示提示并使用默认值。保存失败时仍能在本次会话中使用所选主题和语言。手动编辑只接受三个不重复的字段，枚举区分大小写。

```json
{"schemaVersion": 1, "theme": "Dark", "language": "ZhCN"}
```

主题可选 `System`、`Light` 和 `Dark`，语言可选 `System`、`ZhCN` 和 `EnUS`。

普通 demo 和 render 也会读取所选设置，demo 中的外观选择可以保存。`--help`、`--version` 与 snapshot 不加载设置。需要完全隔离的演示或渲染时，也请显式传入 `--settings-dir`。

## 怎样理解状态

活动状态与数据质量分别显示，可以同时出现，例如“已暂停 + 统计不完整”或“正在读取 + 数据已过期”。

| 显示 | 含义 |
| --- | --- |
| 正在读取 / Refreshing、已暂停 / Paused、正在退出 / Exiting | 当前读取与界面操作状态。不等于 token 是否完整 |
| 统计不完整 / Partial | 当前来源存在缺失、冲突或覆盖未知，只显示可核验小计。查看下方原因 |
| 暂无数据 / No data、不可用 / Unavailable、`—` | 没有可靠数值。不自动当作 0 |
| 数据已过期 / Stale | 保留的快照不再代表当前统计，仍显示其原日期与更新时间 |
| 本地 / Local | 当前可见数据没有触发上述质量标记，不证明账号账单完整 |

整轮刷新异常可以保留上一次成功快照，但会标记过期和失败原因。跨越本地日期或快照时间晚于当前时钟，也会标为过期。收到新的 Partial 快照后显示新的可核验小计，不拿旧的较大数字填补缺失。

暂停时保留上次数据及日期，界面仍会检查日期和周额度快照有效期。打开面板或复制时也重新检查。过期快照不显示为当前运行中回合。暂停、退出或活动观察过旧时，运行中回合显示不可用。旧 token、TPS、活动时长可以作为带日期的快照保留，不表示它们还在实时增长。周额度到期、观察时间在未来或整体快照过期时不继续展示为有效周额度。

缺失依据仍影响当前统计时保留 Partial。证据恢复或不再影响当前统计后解除对应提示。其他缺失或冲突仍可使整体保持 Partial。恢复一个文件不一定恢复该回合的时长/TPS 资格。

## 统计范围

- 本机时区的今日请求，来自选定 home 下的 `sessions` 和 `archived_sessions`。路径按显式 `--codex-home <目录>`、非空白的 `CODEX_HOME`、用户目录的 `.codex` 的顺序确定。
- 只汇总根会话，不计子代理、云任务、其他机器以及服务端未落入本机日志的用量。并非账号全部 token 账单。
- 程序优先查找当天更新的日志，包括保存在旧日期目录中、今天继续使用的会话。两个目录合计最多纳入 32 个合格文件。恰好 32 个且完整可读时，数量本身不触发 Partial。发现第 33 个时，面板和复制文字会说明来源上限。文件被锁定、不可读取或格式损坏会另行提示。
- 每个文件最多保留 25,000 个统计事件，所有来源合计最多 50,000 个。单次刷新最多读取 64 MiB，单个读取批次与普通解析单行的上限分别为 4 MiB。这些数字不限制单个日志文件的总大小。程序还会保留有限的历史统计，供修订和跨日回合核对。
- 超过 4 MiB 的 `response_item` / `turn_context` 普通消息行和 `compacted` 上下文压缩记录，会在持续校验完整 JSON、UTF-8、唯一根类型及结构后丢弃正文，不因此误报 token 统计不完整。工具调用与返回的允许时序字段会以有界流式方式提取，即使字段位于大段正文之后也可读取。无法识别的超大工具时序会让相应来源的估算 TPS 不可用。超大的统计行、未知根类型、歧义或损坏行仍标记 Partial，不能静默漏算。
- 只投影统计字段到内存。不保存聊天正文、不读取认证文件、不发起账号查询。日志以只读共享方式打开。统计不会写回 Codex。
- 历史分类、首现、闭合及冲突依据只保留在当前 monitor 实例内。重启后的新实例无法证明启动前已丢失来源的完整性。头部/读取边界探针也不保证发现任意内部改写。证据容量不足或未知尾部可能使统计继续保守地标记 Partial。

## 数值含义

大数可能以 K、M、B、T 或科学计数法缩写。缩写下方显示完整整数。短数字只显示一次。速度以每秒输出 token 数（tok/s）表示。

**总输入 / 总输出（Total input/output）** 为今日按请求身份去重的输入和输出。每个请求按最早有效发生时间归入日期，最后有效修订替换 token 数值。午夜之后收到的修订不会变成另一天的新请求。缓存是输入的一部分，推理是输出的一部分。两者不能再次加到总量中。旧格式 token_count 累计快照不相加。仅有旧格式时不编造今日总量。缺失数值显示 `—`。

已知为零的统计仍显示 `0`。`No data` 不是零用量的证明。缺失依据仍影响当前统计时保留 Partial。依据恢复或不再影响当前统计后解除对应提示。其他缺失或冲突仍可使整体保持 Partial，恢复冲突记录不自动恢复时长/TPS 资格。`Partial=false` 不代表完整账号账单。

同一天混合出现现代请求和旧格式快照时，若无法证明快照已被现代请求覆盖，保留已确认的现代请求小计，并提示“统计不完整：旧格式快照覆盖关系未知，无法还原全部今日用量”。其他会话或回合存在现代请求，不能消除这项提示。已完整对账的镜像快照不会重复累计或触发这项告警。覆盖未知时保留小计与提示。历史合成回归不代表当前完整交付已完成普通 EXE 验收。

**总 token（Total tokens）** 为输入与输出相加，在面板、托盘提示和复制统计中同时提供。缓存和推理不再另加。输入或输出未知、无效或总和超出整数范围时保持未知。统计不完整时托盘提示同时包含“统计不完整 / Partial”状态。

**平均速度 · 估算（Est. avg. speed）** 使用当天合格完成回合的输出 token，除以同一组回合的净处理秒数。每回合先将首 token 等待和工具等待合并，重叠区间只扣一次。不同回合分别累计。

- 首 token 延迟（TTFT）来自完成记录的 `time_to_first_token_ms`。这是整轮等待时间，和界面上看到第一个字的时间可能不同。它也不能还原工具返回后每次模型请求的首字等待。
- 工具等待按调用与返回时间戳配对估算。扣除已知等待后，仍可能包含推理、网络和调度时间，因此不能用来衡量实时解码速度。

运行中、跨日、缺少可靠时长或 TTFT、工具配对有疑问、数据无法对账以及净时间不为正的回合都不计入速度。缺失的等待时间不会按零处理。“明细与统计范围”列出纳入和排除的完成回合数，复制统计还列出合并后扣除的等待总时长。因此当天总输出与估算速度乘以净处理时间的结果可能不同。

开始/结束事件与声明耗时相差超过 1 秒或声明耗时的 5%（取较大值）时，该回合不计速度。回合结束后收到的有效修订，仍按原始发生时间定位。只有最终 token 和回合快照能重新对账时才保留该回合 TPS。缺少真实回合内发生证据时，不臆造开始时间。

同一实例曾观察到的唯一历史开始记录，即使暂时无法再次读取，仍可用于排除同一回合中互相矛盾的耗时声明。程序不会用它补齐缺失的活动区间、TTFT、处理时间或 token。能核实 token 数并不保证能估算速度。

**净处理时间（Net processing time）** 累加纳入估算速度的回合在扣除已知等待后的时长。

**活动时长（Active time）** 先把有效回合区间裁剪到本地今日和当前时刻，再合并重叠区间。此项包含等待。只有根会话中最近、仍未被已知结束或后续记录排除的开始事件，才可在 15 分钟内暂计到当前时刻。超时后，该未完成区间停止贡献时长。没有其他有效区间时显示 `—`。活动时长无法证明后台持续运行或人工工作时长。

**周额度日志快照（Weekly log snapshot）** 读取本机日志中有效的 10080 分钟窗口。进度条表示剩余比例 `100 − usedPercent`，旁边显示观测时间和重置时间。真实用尽显示 `0%`，仍有极少量余额时显示 `<0.1%`。接近全满的非满额读数显示 `>99.9%`。

有重置时间的记录在到期时失效。没有重置时间时，读数超过 15 分钟即失效。能确认唯一有效记录到期时显示“快照已过期”。缺少可靠记录时显示“暂无有效周额度快照”。两种状态都不显示进度条。多个有效额度窗口存在歧义时不合并。程序不查询实时账号额度，也不从 token 总量推算余额。

## 命令行与隔离使用

日志 home 的优先级是显式 `--codex-home`、非空白 `CODEX_HOME`、用户目录下的 `.codex`。路径按启动时的工作目录解析为绝对路径。`--settings-dir` 只选择偏好设置，不改变日志 home。

| 参数 | 行为 |
| --- | --- |
| `--codex-home <目录>` | 明确选择日志 home，读取其中的 `sessions` 与 `archived_sessions` |
| `--settings-dir <目录>` | 明确选择主题/语言设置目录 |
| `--show` | 启动后直接显示面板，支持与 `--demo` 一起使用。不能和 `--snapshot` 或 `--render` 同时使用。 |
| `--demo` | 使用合成演示数值，不读取真实日志。时间标签按当前时间生成 |
| `--render <PNG路径>` | 隐含 demo，按所选设置渲染后退出。输出固定为 144 DPI，主题和语言按设置文件确定 |
| `--snapshot <JSON路径>` | 导出数字快照后退出。可与 `--demo` 组合导出演示快照 |
| `--help` | 输出帮助，不解析 home、读取日志或加载设置 |
| `--version` | 输出构建版本后退出，不读取日志或加载设置 |

选项名区分大小写。超过64个参数、未知选项、缺少值或路径值以 `--` 开头时返回2。重复的带值选项使用最后一次值。

`--help` / `--version` 在上述语法检查通过后直接返回：不解析路径、不读取日志或设置，也不再检查 show、render、snapshot 的互斥关系。两者同时出现时帮助优先。因此有效信息查询可以忽略不适用的路径或输出组合，但不能忽略未知选项和缺值。

执行实际操作时，`--show`、`--render`、`--snapshot` 三项至多选一。无效或空白路径返回 2。路径规范化拒绝设备路径、保留设备名、文件流及不支持的字符等。该检查不证明目标存在或可写。实际读写失败另按执行结果处理。

| 退出码 | 含义 |
| --- | --- |
| `0` | 正常完成/退出，或收到既有普通实例的本地激活协议确认。协议确认不单独证明窗口已可见 |
| `1` | 执行失败，例如输出不可写、启动失败或已有实例无法激活 |
| `2` | 参数或路径无效 |
| `3` | snapshot 已输出，但首次读取及最多 64 轮补读后仍有积压 |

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

没有安装程序、后台服务或开机启动项。移除时先正常退出，再删除不再需要的解压目录。若也要清除偏好，另行处理 `%LOCALAPPDATA%\CodexDaily\settings.json` 或自己指定设置目录内的文件。删除程序目录不会自动清除外部偏好，日志 home 不属于卸载范围。自包含包内的 Microsoft .NET 许可随 `licenses` 目录保留。

## 构建与验证

产品源码固定 .NET SDK `10.0.402`，目标 .NET 10。自包含构建固定 runtime `10.0.13`。原九份 Core 源码和冻结 DLL 保留不变，历史字节核验单独使用 SDK `9.0.318`，不要求新产品 DLL 与旧 DLL 哈希相同。

源码构建脚本 `scripts/build-daily-panel.ps1` 需要干净且已提交的源码和全新的输出目录。默认执行框架依赖 Release、回归和来源校验。生成自包含 ZIP 还需指定 `-Package` 和已核验的 Microsoft 运行时包目录。详见源码仓库中的 `docs/build-v020.md`。开发脚本不随 ZIP 分发。

可用交付目录的 `BUILD-PROVENANCE.json` 和 `--version` 核对源码提交与构建身份。对应的 GitHub Release 和 PR 记录实际验收的附件、时间、环境与限制。合成测试和窗口渲染只覆盖标明的条件，无法代表其他设备、所有缩放值、真实账号或长期稳定性。

历史修复验证期间，SDK 曾自动生成并安装 ASP.NET Core HTTPS 开发证书，未核到撤销或清理记录。运行构建命令前请设置 `DOTNET_GENERATE_ASPNET_CERTIFICATE=false`。现有脚本也设置该变量。移除应用不会处理历史开发证书。

## English quick start

Extract the complete Windows x64 ZIP into a new folder. Run `CodexDaily.exe` and click the blue bar-chart icon in the notification area. You can also launch `CodexDaily.exe --show` to open the panel immediately. A second launch with the same user and log directory asks the existing instance to show its panel on the screen under the pointer. Self-contained builds include the runtime. Framework-dependent builds require .NET 10 Windows Desktop Runtime.

- **Mark usage** saves today's current reading in memory. For example, a total of 420 followed by 560 shows **+140**. The comparison includes other local root sessions, delayed entries and corrections. A decrease keeps its sign. The timestamps are reading times. **Reset mark** starts again, and **Clear** removes the comparison. Leaving the panel hidden keeps the mark until the local date changes or the app exits.
- **Pause** and **Resume** control automatic refresh from either the panel or the tray. An in-flight read can finish. Press **F5** to request one read even while paused. **Ctrl+C** copies exact counts, dates, scope, timing notes, quality and any active comparison. Shortcuts apply while the panel has focus and the pickers are closed.
- **Esc**, clicking outside or the close button hides the panel. Press Esc once to close an open picker. Use **Exit panel** or the power button to quit.
- **Appearance and language** offers System, Light and Dark themes plus System, Simplified Chinese and English. Preferences are stored in `%LOCALAPPDATA%\CodexDaily\settings.json`. Use `--settings-dir` to choose a different location.

**Partial** means only a verifiable subtotal is available. Comparisons keep this qualification if either reading is partial. **Stale** shows an earlier dated reading. Missing counts appear as a dash. Missing, stale or reversed readings cannot produce a new delta.

The panel reads up to 32 eligible log files across `sessions` and `archived_sessions` combined. With 33 or more, the panel and copy include a limit notice. An unreadable or malformed file can trigger a separate warning. Counts cover local root sessions only. Subagents, remote-only tasks and other computers are outside this scope.

The weekly bar shows the remaining balance reported in a local log. Zero, expired and missing balances have different displays. A log snapshot may lag behind actual account usage. For an isolated example, use `CodexDaily.exe --demo --show --settings-dir .\example-settings`. Use `--codex-home` to select a log root. Do not combine `--show`, `--render` or `--snapshot` with one another. The JSON snapshot does not contain the in-memory mark.
