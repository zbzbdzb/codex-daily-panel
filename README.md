# CodexDaily

在 Windows 托盘里看今天的 Codex 用量。在开始一段工作前点一下**记下当前值**，回来就能看到这段时间输入、输出和总 token 各变了多少。

[下载 Windows x64 便携版](https://github.com/zbzbdzb/codex-daily-panel/releases)　·　[使用说明](docs/daily-panel-usage.md)　·　[English quick start](docs/daily-panel-usage.md#english-quick-start)

<p>
  <img src="docs/images/daily-zh.png" width="350" alt="浅色中文面板，显示今日总量、输入输出、速度和周额度">
  <img src="docs/images/change-en.png" width="350" alt="Dark panel showing a change of 140 tokens since the mark">
</p>

*两张图都使用合成数据。左图展示今日概览，右图展示标记后的变化。*

## 开始使用

1. 在 [Releases](https://github.com/zbzbdzb/codex-daily-panel/releases) 的 v0.2.0 发布页选择 `CodexDaily-v0.2.0-win-x64.zip`，把整个 ZIP 解压到新文件夹。自包含版已带运行时。保留同目录的 DLL、说明和许可文件。
2. 双击 `CodexDaily.exe`。在任务栏通知区域点击蓝底白色柱状图。图标可能收在 **∧** 中。再次运行同一日志目录的程序也能打开已有面板。
3. 看一眼日期和状态。无数据时，先在 Codex 完成一轮对话，或用文件夹按钮检查日志目录，按 **F5** 刷新。需要浅色、深色或切换英文时，展开**外观与语言**。

也可以在解压目录的 PowerShell 里直接打开面板。

```powershell
.\CodexDaily.exe --show
```

只想试用界面时，运行 `.\CodexDaily.exe --demo --show` 查看合成数据。要选择自己的日志目录，例如 `D:\CodexHome`，可运行 `.\CodexDaily.exe --show --codex-home "D:\CodexHome"`。

## 日常操作

| 想做什么 | 在面板中操作 |
| --- | --- |
| 看这段时间的变化 | 有读数后点**记下当前值**。如果总量从 420 变为 560，会看到 `+140`，并列出输入和输出的变化。 |
| 重新开始或结束比较 | 点**重新标记**更换起点，或点**清除**回到普通统计。隐藏面板会保留标记，退出或跨越本地午夜会清除。 |
| 复制准确读数 | 点击**复制统计**或按 **Ctrl+C**。包含完整整数、时间、统计范围和数据状态。有标记时还会带上变化和起止读数时间。 |
| 控制刷新 | 在面板或托盘右键菜单暂停、恢复自动刷新。暂停时仍可按 **F5** 单次刷新。暂停只影响本面板。 |
| 收起和退出 | **Esc**、右上角的 **×** 或点击外部可收起面板。底部电源按钮或托盘菜单的**退出面板**会结束程序。 |

## 数字怎么读

- **统计范围**为选定日志目录中的本机根会话。其他窗口的用量、延迟写入和修订也会影响变化值。变化可以为负。任一端统计不完整时，仅比较两次可核验的小计。读取失败、旧日期或读数时间倒退时，面板暂停显示差值。
- **总 token** 等于输入加输出。同一请求按身份去重并处理修订。输入已含缓存，输出已含推理。未知显示 `—`，只有确知为零才显示 `0`。面板最多纳入两个来源目录合计 32 个合格日志文件，达到第 33 个时会显示限制和小计。
- **估算速度**用合格完成回合的输出量除以这组回合的净处理秒数。计算净时间时，首 token 等待和工具等待重叠的部分只扣一次。数值仍会受到推理、网络和调度影响。展开**明细与统计范围**可看计时覆盖、缓存命中率和活动时长。
- **周额度**来自本机日志快照。进度条显示剩余比例。到期或缺少可靠记录时，面板收起进度条并说明状态。程序不查询实时账号额度。

## 日志和偏好

普通模式优先使用 `--codex-home`，其次使用非空的 `CODEX_HOME`，最后使用当前用户目录下的 `.codex`。面板只读其中的 `sessions` 和 `archived_sessions`。子代理、云端未落地数据、其他设备和完整账号账单不在统计范围内。

主题和语言默认保存在 `%LOCALAPPDATA%\CodexDaily\settings.json`。用 `--settings-dir` 可以指定独立配置目录。标记与用量比较仅在进程内保存。复制和导出会按你的操作写入剪贴板或指定文件，分享前请检查内容。

## 构建与验证

目标为 Windows x64。自包含包携带 .NET 10，框架依赖版本需要 .NET 10 Windows Desktop Runtime。构建使用 SDK 10.0.402，并核验运行时 10.0.13。SDK 9.0.318 独立复现历史 Core，九个原始 C# 文件和冻结 DLL 保持原字节。产品使用 .NET 10 从源码编译。

先提交改动并保持工作区干净，使用全新的输出目录。详见[构建说明](docs/build-v020.md)和[第三方许可](THIRD_PARTY_NOTICES.md)。

```powershell
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
pwsh -NoProfile -File scripts/build-daily-panel.ps1 `
  -DotNetExecutable <SDK10-dotnet.exe> `
  -LegacyDotNetExecutable <SDK9-dotnet.exe> `
  -OutputDirectory <new-candidate-directory>
```

默认构建生成框架依赖版及验证证据。自包含交付另加 `-Package -RuntimeFeed <verified-local-feed>`，必须运行测试。构建脚本不上传或发布文件。

用包内的 `BUILD-PROVENANCE.json` 和 `--version` 核对构建来源。对应版本发布页记录受测 ZIP 的校验和、Windows 环境与验收范围。窗口渲染比例和物理显示器 DPI 分开记录。持续运行结果只覆盖实测时段。源码与包在最终验收前冻结，后续结果写入对应 PR 和 Release。PR #1 与 [3a16 历史候选记录](docs/v020-validation-status.md) 只适用于对应的历史版本。

历史 SDK 验证曾自动生成并安装 ASP.NET Core HTTPS 开发证书，未核到撤销或清理记录。后续构建禁用了自动生成。应用的移除流程不处理历史开发证书。
