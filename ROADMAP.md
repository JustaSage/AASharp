# AA# 改进计划

以 Windows 上的 MAA 为宿主。每次发布前同时检查首页、安装脚本、MCP 接入说明和实机行为。改动优先复用 MAA 已有功能，避免让模型承担点击、轮询或进程管理。

## preview.10 开发记录

今后的原创功能、工具、文档和测试在权利清晰时默认使用 CC0-1.0。逐项记录用户问题、验证结果、复用入口和下一步。独立示例的运行与导出方式见 [BUILDING.md](BUILDING.md)。上游适配层及合并程序保留[原有许可](maa-arknights-assistant/references/licensing.md)。

### 第 1 轮 · 开跑前看清每份配置

- **问题**　旧版两份配置只显示数量，出错时只报第一份。在合成队列里开了库存保持的药剂和源石，旧预览仍返回空授权清单。
- **改进**　终端、AA# 标签页和 MCP 共享[运行预览](maa-arknights-assistant/references/tasks.md#运行预览)。每份配置单列任务、关卡、上限、所需授权和冲突。库存保持按总开关及每条计划复核，无法核对时不提交。保护仓库扩展到当前号和多配置，按目标队列计算临时设置。
- **验证**　[隔离队列测试](tests/windows/check_plan.py)和[宿主测试](tests/windows/check_maa_host.py)复现上述问题，确认两份配置都报告所需授权，拒绝未经授权的提交，并验证任务不同的配置各执行一次、恢复原配置。MAA 6.23.3 的[独立启动测试](tests/windows/check_managed_startup.ps1)核对了保护预览与 MCP，没有创建工作流。未使用真实账号或消耗游戏资源。
- **复用**　[QueueReview.cs](maa-arknights-assistant/cli/QueueReview.cs) 是纯 .NET 的 CC0 源码，可单独检查重叠匹配、资源权限及连战限制。[模拟输入和断言](tests/standalone/Program.cs)可以独立编译。读取 MAA 内部任务的适配代码仍按 AGPL 提供。
- **下一步**　核对原生定时的实际队列和跨日切换，显示可能被跳过的任务，避免用户把 AA# 的临时限制误当成 MAA 定时的永久设置。

### 第 2 轮 · 未来 24 小时

- **问题**　旧版只按当前配置判断是否切换。主号 00:05、小号 00:06 的模拟定时漏掉了 00:04 先切到小号的风险，后来切回主号的时刻也可能被省略。
- **改进**　[原生定时明细](maa-arknights-assistant/references/manual/06-schedule.md#未来-24-小时)按时间和槽位优先级推演配置变化。CLI、AA# 页与 MCP 共用结果。只显示可能的消耗和切号状态。读取不到配置时保留原有时间和唤醒检查。
- **验证**　[槽位回归](tests/windows/cli-flow/ScheduleCases.cs)覆盖跨年、相邻配置、两种抢占方向、重复和无效时间、临时勾选及强制模式。独立用例还覆盖次日的提前检查占用今晚最后一分钟。未改变 Windows 定时任务，未做真实休眠唤醒。
- **复用**　[DailyTimeline.cs](maa-arknights-assistant/cli/DailyTimeline.cs) 按 CC0 提供。它只接收本地时间、配置和日程值，不需要 MAA、Windows 服务或系统时钟。
- **下一步**　让中断后的用户能辨认哪些队列有成功回执，哪些队列尚未运行，避免整批重跑。

### 第 3 轮 · 安装超时后不重复提交

- **问题**　隔离测试遇到 Windows 在程序进入主函数前停住。旧脚本会一直等，单次查询安装进度也要冷启动两次。
- **改进**　[安装脚本](packaging/install.ps1)把创建进程和执行命令都计入限时。只读查询只启动一次程序，仍核对文件哈希和安装记录。写入结果未知时标记 `RECEIPT_UNKNOWN`，引导先查进度，保留收到的失败回执。
- **验证**　[进程测试](tests/windows/check_bootstrap_process.ps1)在 PowerShell 7 验证特殊字符路径、非零返回、超时及延迟完成一次。用已安装的 preview.9 只读核对 `-Check` 和 `-Status`，安装指针不变。本机 Windows PowerShell 5.1 仅做语法检查，执行策略拒绝脚本文件。
- **复用**　新增脚本函数和测试按 CC0 提供。`Invoke-AASharpProcess` 的普通参数调用可独立取用，`-Queue` 分支和[结果约定](maa-arknights-assistant/references/setup.md#安装回执)针对 AA#。
- **下一步**　把任务中断也区分为已核对完成、执行结果待确认和尚未开始，防止重新执行已消耗资源的队列。

### 第 4 轮 · 从尚未开始的配置继续

- **问题**　第一份已完成，第二份仅切号时，回执数量不能说明剩余任务。整批重跑可能重复消耗资源。
- **改进**　AA# 页、`aa# status` 和 `maa_status` 按项展示进度。仅在两份配置之间明确中断时才提供[预览剩余配置](maa-arknights-assistant/references/tasks.md#中断后只继续剩余配置)。继续时复核整批配置、设备和执行顺序，启动须重新提交完整的剩余配置清单及本次授权。没有后台重试。
- **验证**　[模拟队列](tests/windows/check_plan.py)覆盖切号成功但后续未确认、缺少回执、重复编号、旧 ID、授权及保护仓库。[多进程测试](tests/windows/check_hosted_flow.py)在两次宿主交接之间中断，再启动新宿主只执行剩下的一份。[WPF 布局测试](tests/windows/check_host_page.ps1)覆盖三种宽度下的展开和收起。以上均未使用真实账号。
- **复用**　[RunProgress.cs](maa-arknights-assistant/cli/RunProgress.cs) 只处理顺序批次、操作和回执，独立按 CC0 提供，见[无依赖示例](tests/standalone/README.md)。工作流映射和 MAA 操作分别保留在 `RunReport.cs` 与 `RemainingProfiles.cs` 中。
- **下一步**　减少模型在读取安装及执行状态时需要猜测的信息，尤其是进程启动受阻、宿主重启及旧版客户端混用。

### 第 5 轮 · 分清宿主在线和验收通过

- **问题**　旧失败回执没有请求 ID 时，即使后来已在 MAA 内通过验收，脚本也可能一直要求安装 MuMu。MAA 正常关闭后，旧提示还可能建议重装。
- **改进**　安装脚本和 `maa_desktop_status.readiness` 共同判断结果。用请求 ID 和更新时间核对顺序，保留同一请求最后一次验收的失败。关闭宿主后不沿用过去的成功记录。`aa# desktop-status` 显示下一步，见[进度说明](maa-arknights-assistant/references/native-mcp.md#查看安装进度)。
- **验证**　[安装进度用例](tests/windows/cli-flow/BootstrapCases.cs)在旧逻辑上复现了 `VERIFIED` 被 `MUMU_SETUP_REQUIRED` 覆盖。修复后通过，另覆盖启动期间查询、旧 ID、版本混用、未授权、迟到的回执和无有效画面。没有启动游戏或重装用户的 AA#。
- **复用**　[Bootstrap.cs](maa-arknights-assistant/cli/Bootstrap.cs) 中的 `ResolveBootstrap` 和本轮测试为 CC0。它们使用 AA# 的 JSON 约定和公共辅助函数，需配合 CLI 源码。宿主适配与合并发行物的许可不变。
- **下一步**　让普通用户在 AA# 里直接核对并继续剩余配置，不用复制 JSON 或重开助手对话。

### 第 6 轮 · 在 AA# 页直接继续

- **问题**　轮换中断后，即使可以确认尚未执行的清单，用户还要重新连接助手或手工提交参数。
- **改进**　点「预览剩余配置」，核对清单并勾选确认后可直接继续。保护仓库状态始终来自原计划。普通预览、任务不明确、需要额外授权或有冲突时没有提交入口。离开页面即撤销确认。AA# 页的「检查连接」也会更新最近验收记录。
- **验证**　[WPF 控件测试](tests/windows/check_host_page.ps1)在三种宽度测量页面并触发真实取消事件。原生规划器生成的剩余清单通过[表单条件核对](tests/windows/check_plan.py)，需要授权时被拒绝。[独立测试](tests/standalone/Program.cs)并发取用同一确认 12 次，仅一次取得快照。
- **复用**　[RemainingReview.cs](maa-arknights-assistant/bridge/windows/RemainingReview.cs) 可独立用于读取 AA# 计划 JSON。文件采用 CC0，只依赖基础类库，不连接宿主、不提交任务。提交时仍由 AA# 重新核对实际队列。
- **下一步**　核对开发版与当前公开安装包在全新安装、已有配置和不同模型接入时的差异，确保用户能看出自己正在使用哪一版。

### 第 7 轮 · 从程序直接提取 CC0 示例

- **问题**　只有安装包的用户还得先找仓库和 Python 才能导出独立示例。旧版和开发版的功能也容易混淆。
- **改进**　preview.10 起用 `aa# examples` 查看七个模块，`aa# examples --export` 离线保存 ZIP。`--json` 可读构建版本、文件路径和 SHA-256。命令只读取程序内明确列出的资源，不访问账号或游戏。仓库当前的[安装指南](INSTALL.md)仍对应公开发布版。
- **验证**　[单文件测试](tests/windows/check_cli_bundle.py)在无 SDK、无 MAA 的工作目录检查完整文件列表、重复导出、同名拒绝覆盖、中文路径和每份原文件的字节。比对发现两份许可副本换行不同，已改用与源码导出相同的原文件。[发行检查](tests/windows/check_distribution.ps1)对照 MSBuild 清单，确认桥接不含导出器和示例副本。
- **复用**　[导出器](maa-arknights-assistant/cli/Examples.cs)、[示例元数据](tests/standalone/Export.toml)和相关新测试为 CC0。含七个模块的示例项目可脱离 MAA 运行，保留历史双授权及许可正文。完整程序与桥接继续按 AGPL 分发。
- **下一步**　跟进不同宿主对 `readiness` 和 `workflow.progress` 的显示效果，优先处理真实使用中会引起重复执行或错误判断的问题。

### 第 8 轮 · 助手提前退出也能拿到回执

- **问题**　同一个 PowerShell 窗口内的超时测试通过了，但在短时宿主中，调用者退出会导致测试命令被中断。另一次复现中，调用者 2.5 秒就退出，外层却等了近 8 秒才收到输出结束。
- **改进**　[安装脚本](packaging/install.ps1)为本次命令单独接收输出，保留失败代码，避免把宿主的输出管道一起交给后续命令。未确认的写操作继续返回 `RECEIPT_UNKNOWN`，不会自动重提。
- **验证**　[跨进程测试](tests/windows/check_bootstrap_eof.py)设置 2.5 秒等候时间。PowerShell 7 的默认与兼容路径均在约 3 秒内结束输出，7 秒的模拟操作随后完成一次。覆盖带空格、引号、反斜杠及空参数的调用。未修改执行策略，也不保证宿主强制终止进程后的结果。
- **复用**　测试和安装脚本为 CC0，普通进程调用只依赖 Windows 及 PowerShell。发布前注意[旧运行时兼容性](packaging/RELEASE.md#一行安装脚本)。
- **下一步**　在允许本地脚本文件的 Windows PowerShell 5.1 环境复测完整流程，并按不同宿主的实际日志继续排查部署问题。

### 第 9 轮 · 只运行确认过的计划

- **问题**　模拟队列预览为最多 1 次，提交前改成 30 次，原实现接受了 30 次。短时客户端还可能在收不到回执时重复启动。
- **改进**　MCP 返回可直接提交的 `start_request`。AA# 复核有效队列、配置登录名、设备、上次工作流及用户选定的范围。旧预览失效，重复提交返回原任务信息。预期登录名单只保存校验值，资源授权每次单独确认。手动 `aa# start` 保留原用法。
- **验证**　[模拟队列](tests/windows/check_plan.py)确认次数更改后提交数为 0，名单不符时不切号，同一预览至多入队一次。[WPF 宿主测试](tests/windows/check_maa_host.py)覆盖不同客户端提交、跨配置重启查重和中断后继续。测试使用合成账号和任务。
- **复用**　[ReviewWindow.cs](maa-arknights-assistant/cli/ReviewWindow.cs) 是独立的 CC0 模块，可测试过期、容量和并发领取。`aa# examples --export` 包含本模块。[ReviewedPlan.cs](maa-arknights-assistant/cli/ReviewedPlan.cs) 同样按 CC0 提供，依赖 AA# 任务格式。合并程序沿用 AGPL。
- **下一步**　核对旧版用户升级后的技能说明，防止使用新工具时仍按旧参数提交。

### 第 10 轮 · 程序升级时同步助手说明

- **问题**　用 preview.9 安装脚本锁定的源码生成测试程序。升级返回 `updated`，豆包、Codex、WorkBuddy 三份官方说明却全部保留在旧版，助手仍可能按旧参数提交任务。
- **改进**　本地安装器核实已登记的每份官方说明，报告更新、保留和缺失数量。用户修改的说明不进入回退记录。安装记录提交失败时恢复原文件，版本回退时复核内容后再恢复。详情见[升级与回退](maa-arknights-assistant/references/setup.md#升级与回退)。
- **验证**　[跨版本测试](tests/windows/check_skill_upgrade.py)在临时目录用两代 Windows 单文件测试程序执行三次升级和两次回退，覆盖三种宿主、CRLF、删除、改写和相邻文件。[安装器回归](tests/windows/install-native/Fixture.cs)还模拟了升级或回退中途写入失败、回退内容损坏。
- **复用**　[InstallationGuides.cs](maa-arknights-assistant/cli/InstallationGuides.cs) 和跨版本测试按 CC0 提供。迁移代码依赖 AA# 的安装记录及官方内容校验，未作为独立示例导出。安装包整体许可保持不变。
- **下一步**　让一行安装命令也向短时客户端返回说明同步情况。

### 第 11 轮 · 一行命令保留升级和依赖安装结果

- **问题**　脚本返回最后一条环境准备回执，助手无法得知升级时哪些说明已经更新。脚本进程结束后，用户又可能修改说明文件。
- **改进**　安装器的说明同步数量随 `skill_sync` 传出。`-Status -Json` 和 `maa_desktop_status` 用 `guide_health` 报告查询时的文件状态。检查不会传出目录或说明全文，不影响 `ready` 判定。[字段说明](maa-arknights-assistant/references/setup.md#安装回执)
- **验证**　[端到端脚本测试](tests/windows/check_installer_receipt.ps1)让旧版升级成功、保留手写说明、依赖包校验失败，再独立查询并识别新变化。使用[官方 MAA 6.23.3](tests/windows/check_managed_startup.ps1)的完整包时，脚本返回已安装，MCP 读到了相同的说明状态。无真实玩家账号或游戏操作。
- **复用**　[安装脚本](packaging/install.ps1)的 `Get-AASharpSkillSync`、[安装器核对代码](maa-arknights-assistant/cli/InstallationGuides.cs)和端到端测试按 CC0 提供，使用 AA# 的安装回执格式。
- **下一步**　继续检查短时客户端面对宿主版本差异或连接中断时的提示，减少错误的重试。

### 第 12 轮 · 旧 MCP 入口能识别版本切换

- **问题**　回退后，原 MCP 命令仍然生成自己的路径，助手只收到打开桌面程序的提示。重开桌面程序无法修正宿主导入的路径。
- **改进**　[客户端](maa-arknights-assistant/cli/Mcp.cs)在发起业务请求前核对当前安装，检测到入口变化时给出 `MCP_CLIENT_CHANGED` 并提示[更新接入配置](maa-arknights-assistant/references/native-mcp.md#升级后仍连接旧版)。终端与 AA# 页从同一处生成配置。保留停止操作和离线手册入口。
- **验证**　[跨版本测试](tests/windows/check_skill_upgrade.py)让一个 MCP 连接跨越回退。旧入口能识别切换，生成当前命令且无工作流或 MAA 启动。安装记录哈希错误时不导出命令。测试用独立用户目录，未改动任何真实宿主配置。
- **复用**　[入口核对和配置生成](maa-arknights-assistant/cli/Installation.cs)以及验收测试按 CC0 提供，依赖本项目的安装记录。WPF 页面保留既有许可。此前发布的客户端仍需手动重连。
- **下一步**　把已经预览过的保护仓库设置提供给直接使用 AA# 的玩家，减少重新填写参数的需要。

### 第 13 轮 · 在 AA# 页直接按保护预览运行

- **问题**　玩家勾选「保护仓库」能看到效果，回到 MAA 主界面直接开始却使用原配置，需要另找助手或重新填参。
- **改进**　在[保护预览](maa-arknights-assistant/references/tasks.md#保护仓库)下方核对范围、任务和消耗，再单独点击运行。范围限当前账号或全部已登录账号。页面与 MCP 的预览不能互用，切换范围或离开页面会撤销确认。主页和原生定时设置不变。
- **验证**　[页面测试](tests/windows/check_host_page.ps1)覆盖三种窗口宽度、勾选和撤销。[队列测试](tests/windows/check_plan.py)使用合成账号验证受保护的队列、参数变化与重复请求。官方 MAA 的自动化检查只确认和取消，不点击启动。
- **复用**　[预览核对](maa-arknights-assistant/cli/ReviewedPlan.cs)和新增测试逻辑可按 CC0 复用。独立计时与领取逻辑在 [ReviewWindow.cs](maa-arknights-assistant/cli/ReviewWindow.cs)。WPF 适配和合并发行物保留原有授权。
- **下一步**　继续核对原生定时任务和手动运行同时到达时的反馈，避免把原生任务当成本次提交。

### 第 14 轮 · 只停止刚才那一轮

- **问题**　模拟 AA# 已完成、MAA 又开始忙碌的场景，原来的无编号停止请求仍会发给当前 GUI，可能影响定时任务。终端也难以区分上次的进度和现在的操作。
- **改进**　AA# 页停止按钮绑定显示的工作流，MCP 回执提供 `stop_request`。执行端按本轮回执核对 MAA 目标。`maa_status.activity` 区分当前工作与历史记录。手动无参命令仍可停止当前任务。[用法和范围](maa-arknights-assistant/references/tasks.md#只停止指定的一轮)
- **验证**　[队列测试](tests/windows/check_plan.py)确认旧编号被拒绝且没有发送停止指令。[工作流测试](tests/windows/check_cli_flow.py)和[宿主交接测试](tests/windows/check_hosted_flow.py)覆盖运行中取消、错误编号、切换配置时取消和旧编号再次使用。
- **复用**　[RunProgress.Observe](maa-arknights-assistant/cli/RunProgress.cs) 及[独立示例](tests/standalone/Program.cs)按 CC0 提供。接入 AA# 的映射见 [RunReport.cs](maa-arknights-assistant/cli/RunReport.cs)，不依赖猜测原生任务的启动来源。
- **下一步**　继续核对人工介入或定时执行后的交接体验，尤其是客户端重连时对历史与当前任务的解释。

### 第 15 轮 · 发现两次查询之间跑完的 MAA 队列

- **问题**　用户核对计划时，定时或手动作业可能已经执行完毕。两次查询都显示空闲，设置和 AA# 的任务编号也未变化，旧预览仍能进入授权检查。
- **改进**　接入 MAA 6.23.3 的[运行状态事件](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/States/RunningState.cs#L287-L332)。在进程内记录队列开始次数。MCP、页面保护运行及接续剩余配置都复核预览后的变化。接入情况见 `review.native_run_tracking`。
- **验证**　[模拟 WPF 宿主](tests/windows/check_maa_host.py)在两次空闲查询之间完成一轮模拟任务，旧请求返回 `PLAN_CHANGED`。单独连接检查不使预览失效。[模拟任务](tests/windows/check_plan.py)还检查保护运行及中断接续。官方程序仅检查能否订阅事件、预览和取消，不运行日常。
- **复用**　[ReviewedPlan.cs](maa-arknights-assistant/cli/ReviewedPlan.cs) 的检查逻辑和增补的测试按 CC0 提供或可选 CC0。直接绑定 MAA 内部事件的 [MaaGuiAdapter.cs](maa-arknights-assistant/bridge/windows/MaaGuiAdapter.cs) 按原有 AGPL-3.0-only 分发。
- **下一步**　结合实际使用反馈检查已完成任务的摘要，继续区分能验证的完成情况与未知消耗。

### 第 16 轮 · 任务记录短暂被占用时仍能查看进度

- **问题**　一次名单变化回归测试在查询状态时遇到 `workflow.json` 拒绝访问。用独占句柄和字节锁都能复现相同错误，无法据此确定当时持锁的是哪个进程。
- **改进**　C# 客户端、宿主和旧版 Python 观察器遇到 Windows 共享或锁冲突时，只重新读取这份记录。四次等待合计 150 毫秒，不重复向 MAA 发命令。首次查询没有文件仍表示尚无记录。持续占用、争用后文件消失、记录损坏或状态无法识别都返回错误。
- **验证**　[原生测试](tests/native-diagnostics/Program.cs)使用真实独占句柄，[兼容脚本测试](tests/test_tools.py)使用 Windows 字节锁。两边都覆盖释放后恢复、重读次数和异常退出。[观察器](tests/test_maa_monitor.py)验证复读仅限原工作目录，未连接 GUI。明确的 Win32 拒绝访问不会触发重读。
- **复用**　[Bridge.cs](maa-arknights-assistant/cli/Bridge.cs) 中的 `ReadWorkflow`、[maa_agent.py](maa-arknights-assistant/scripts/maa_agent.py) 中的 `read_workflow` 和本轮测试均适用 CC0-1.0。合并应用仍按 AGPL-3.0-only 分发。
- **下一步**　继续检查执行后的摘要能否区分已完成、待核对和未开始的账号。

### 第 17 轮 · 每个账号完成了什么

- **问题**　两份配置都已完成，用户仍要从原始回执里找出各自跑过的任务。当前界面可能已经还原到另一份配置。
- **改进**　[AA# 页、终端和 MCP](maa-arknights-assistant/references/tasks.md#查看各账号的完成清单)按本轮序号或配置名列出已完成的任务类型。只有提交顺序、任务类型、完成状态和所需切号证明都能核对时才给明细。保留队列结果，不根据计划推算作战次数、掉落或实际消耗。
- **验证**　[多配置回归](tests/windows/check_plan.py)模拟两份不同的保护队列、回到原配置、勾选项变化和回执缺失、错序或损坏。[宿主测试](tests/windows/check_maa_host.py)检查聊天断开、进程交接后的清单。模拟执行不使用真实游戏账号。
- **复用**　[RunReport.cs](maa-arknights-assistant/cli/RunReport.cs) 的清单生成与显示使用 AA# 回执格式，适用 CC0-1.0。通用批次核对仍可从 [RunProgress.cs](maa-arknights-assistant/cli/RunProgress.cs) 独立提取。第三方适配及合并程序沿用原许可。
- **下一步**　验证跨零点的定时执行结果能否和手动执行清楚区分，避免把上一轮的完成记录算到今天。

### 第 18 轮 · 再次打开安装包

- **问题**　两份 preview.10 安装包版本相同、文件不同。命令行只让用户重开 MAA，安装窗口提示检查目录权限，无法解释为什么没有更新。
- **改进**　同一份安装包可直接打开已安装的 AA#。打开前再次核对安装记录。旧版、同版不同文件和无法比较的版本各有中英文提示。安装脚本只对明确较新或缺少新字段的旧版回执调用升级，仍由程序在写入前复核版本和文件。
- **验证**　[安装测试](tests/windows/install-native/Fixture.cs)覆盖相同文件、同版不同文件、新旧版本、正式版与预览版、无法识别的版本、运行中的 MAA 和注册记录保留。[双语提示](tests/native-diagnostics/Program.cs)及[安装脚本](tests/windows/check_bootstrap_process.ps1)分别检查桌面、终端和脚本行为。
- **复用**　[版本检查](maa-arknights-assistant/cli/InstallationUpgrade.cs)、[安装脚本](packaging/install.ps1)和新增测试可按 CC0-1.0 复用。版本比较仅面向本项目的三段数字和 `-preview.N` 版本。合并程序许可保持不变。
- **下一步**　继续核对跨零点的定时任务与手动执行记录，防止把上次的完成结果误判为今天的进度。

### 第 19 轮 · 逐号核对跨日回执

- **问题**　昨晚提交的两份配置可能分别在零点前后完成。旧记录只给整轮最后更新时间，不能确认各自的完成日期。
- **改进**　AA# 页、`aa# status` 和 `maa_status` 区分提交时间、最后更新和每项确认时间。只采用已核对完成的最后一张回执，显示本地日期。时间异常不影响队列结果和原有授权。
- **验证**　[模拟双号](tests/windows/check_plan.py)分别在 23:59、次日 00:01 确认，覆盖旧记录、错误顺序、未来时间、半途停止和空值。[独立测试](tests/standalone/Program.cs)还检查跨年、时区差异和夏令时回拨。
- **复用**　[RunTimeline.cs](maa-arknights-assistant/cli/RunTimeline.cs) 按 CC0-1.0 提供，接受有时区偏移的事件和指定日历时区。`aa# examples --export` 可独立导出。AA# 回执字段映射在 [RunReport.cs](maa-arknights-assistant/cli/RunReport.cs)。
- **下一步**　把 MAA 原生定时触发、实际进入队列与任务完成区分开，避免用上次 AA# 回执代替原生定时结果。

### 第 20 轮 · 昨晚的定时到底有没有跑

- **问题**　原生定时可能在触发后被取消或跳过。同一分钟的手动任务、AA# 的旧回执、Windows 唤醒记录都不能证明该定时已完成。
- **改进**　AA# 页分别显示「过去 24 小时」和「未来 24 小时」。[终端和 MCP](maa-arknights-assistant/references/manual/06-schedule.md#过去-24-小时)保留触发、跳过和实际队列结果的区别。只观察可证明来源的队列，不按时间猜测，不自动补跑。
- **验证**　[模拟 WPF 宿主](tests/windows/check_maa_host.py)在同一队列触发手动和定时两条路径，检查完成、部分跳过、错误、停止、进程切换和离线读取。[本地日志测试](tests/native-diagnostics/Program.cs)检查跨日、轮换、残行、敏感字段过滤及数量上限。官方 MAA 只验证观察入口和切换界面，未在真实游戏上运行定时任务。
- **复用**　[ScheduleHistory.cs](maa-arknights-assistant/cli/ScheduleHistory.cs) 和日志测试按 CC0 提供，依赖 AA# 本地记录格式。通用时间核对仍在独立模块 [RunTimeline.cs](maa-arknights-assistant/cli/RunTimeline.cs)。[原生绑定](maa-arknights-assistant/bridge/windows/Schedule.cs)和合并发行物保留 AGPL。
- **下一步**　核对休眠、跨时区和系统调时后显示的下一次计划，特别留意本地时间不存在或出现两次的情况。

### 第 21 轮 · 已经装到哪一步

- **问题**　隔离升级时 AA# 已完成安装并更新指南，接下来准备 MAA 时 Windows 拒绝访问。原回执缺少下一步提示。查询时也可能误报成准备失败。
- **改进**　[安装回执](maa-arknights-assistant/references/setup.md#安装回执)分别标出升级、复核安装记录、准备和只读查询。拒绝后明确停止，保留已确认的安装状态与指南数量。读不到文件时不推断未安装。未取得可信的写入回执时提示先核对状态。
- **验证**　[PowerShell 回归](tests/windows/check_bootstrap_process.ps1)在内存中模拟六个受限阶段，核对每次调用顺序和次数、原生旧回执、损坏回执以及隐私字段。[C# 回归](tests/windows/cli-flow/BootstrapCases.cs)核对旧版拒绝记录、过时成功回执和当前桌面状态。没有更改系统权限。
- **复用**　[脚本](packaging/install.ps1)中的权限分类、停止提示和对应测试按 CC0 提供。原生适配沿用各文件许可，合并程序继续按 AGPL 分发。
- **下一步**　继续核对跨时区与系统调时对原生定时的影响，让下一次计划和上一次执行证据分开呈现。

### 第 22 轮 · 调时后看清下一次定时

- **问题**　MAA 已记录的本地分钟仍会显示在「下一项」。夏令时跳时还可能让切换配置的时刻消失，开始时用错配置。
- **改进**　[定时预览](maa-arknights-assistant/references/manual/06-schedule.md#调时或唤醒后怎样看下一次)区分当前进程已记录、时钟回拨、缺失和重复的分钟。保留原槽位，只把时钟仍可能匹配的开始列为下一项。受阻的切换不改变后续配置，Windows 唤醒独立检查。
- **验证**　[独立示例](tests/standalone/Program.cs)通过自定义时区重现跳时和回拨。[终端与结构化结果](tests/windows/cli-flow/ScheduleCases.cs)覆盖跨日回拨、重复分钟、失效字段、切换失败及唤醒时间。[官方宿主测试](tests/windows/check_managed_startup.ps1)在全部定时关闭时读取真实计时回调并检查运行记录仍为空。没有修改系统时区或触发游戏任务。
- **复用**　[DailyTimeline.cs](maa-arknights-assistant/cli/DailyTimeline.cs)与独立用例按 CC0 提供。旧的四参数调用保留，可选传入时区和调度器上次检查的分钟。MAA 内部字段的读取留在 [AGPL 适配层](maa-arknights-assistant/bridge/windows/Schedule.cs)。
- **下一步**　把任务中断后的核对结果与下一次原生定时放在一起，帮助用户决定是否继续，防止误把原生定时当成有仓库保护的 AA# 轮换。

### 第 23 轮 · 手动接续前看见下一次原生定时

- **问题**　模拟接续只剩小号，计划开始前两分钟 MAA 将切换配置，原预览却没有提醒。仅看定时的开始时间可能来不及处理。
- **改进**　[运行预览](maa-arknights-assistant/references/tasks.md#开始前核对原生定时)从同一次状态快照中找出最早匹配的切换或开始，提示强制定时、普通定时和仓库保护的区别。未选配置省略名称。提醒不进入启动请求，不增加授权或后台动作。
- **验证**　[原先漏报的用例](tests/windows/cli-flow/ScheduleCases.cs)检查切换时间、配置隐私、空定时与读取失败。[双号接续测试](tests/windows/check_plan.py)核对仅读取一次状态和一次配置清单，保留原有接续范围与权限。[独立用例](tests/standalone/Program.cs)覆盖跨日、临时定时、跳时、已检查分钟和同分钟优先顺序。
- **复用**　[DailyTimeline.cs](maa-arknights-assistant/cli/DailyTimeline.cs)中的 `PendingAction` 和示例按 CC0 提供。输入时段与当前配置即可获得下一个可能动作，无需安装 MAA。读取 MAA 快照的桥接层仍按 AGPL 提供。
- **下一步**　核对定时接管与 AA# 中断回执的先后关系，防止一次旧的接续建议造成重复执行。

### 第 24 轮 · 中断后还有谁执行过这份配置

- **问题**　AA# 在两份配置之间停下后，MAA 原生定时可能独立运行第二份。原接续预览只显示 AA# 未开始，容易被理解成该配置没有执行过。
- **改进**　[接续预览](maa-arknights-assistant/references/tasks.md#中断后只继续剩余配置)对照上次中断时刻、同名配置的原生队列和重合的已完成任务类型。独立显示证据，不更改 AA# 完成数、账号、接续范围或权限。
- **验证**　[双号模拟](tests/windows/check_plan.py)复现旧预览漏报，检查跨中断时刻、重复记录、残缺记录、错误配置、未来时间与过期回执。[模拟宿主](tests/windows/check_maa_host.py)在中断后插入原生定时，检查旧确认失效、新预览提示，核对未重跑第一份配置。未使用真实游戏账号。
- **复用**　[RunTimeline.CompareActivity](maa-arknights-assistant/cli/RunTimeline.cs) 和[独立测试](tests/standalone/Program.cs)为 CC0。只传入带时差的时间即可比较时段先后和交叠，不需要设备、账号或日志。MAA 专用观察入口保留上游许可。
- **下一步**　核对从不同宿主读取同一回执时的字段和提示，特别是资料缺失与离线场景。

### 第 25 轮 · 一眼看完进度

- **问题**　只问「两个号跑完了吗」时，完整状态还会传输界面设置、诊断和逐条回执。短会话容易把以前的结果误认为正在执行的任务。
- **改进**　[精简查询](maa-arknights-assistant/references/native-mcp.md#只查任务进度)用 `maa_status {"view":"brief"}` 或 `aa# status --brief`，原有无参数调用不变。保留实时性、逐项证据、停止参数和接续条件。离线时标明只读到保存的结果，取消接续建议。
- **验证**　[双号中断样例](tests/windows/check_plan.py)固定在同一次停止后，紧凑 UTF-8 JSON 从 2,839 字节降到 855 字节，任务活动和进度逐项相同。实际大小随任务和名称变化。[MCP 测试](tests/windows/check_cli_mcp.py)检查无效参数和离线结果。[宿主测试](tests/windows/check_maa_host.py)核对运行中的停止参数与中断后的进度。
- **复用**　[状态摘要](maa-arknights-assistant/cli/RunReport.cs)、[终端显示](maa-arknights-assistant/cli/Human.cs)及测试按 CC0 提供。独立示例中的 [RunProgress](maa-arknights-assistant/cli/RunProgress.cs) 可用于其他分步任务。读取宿主活动的适配代码遵循 AGPL。
- **下一步**　继续以不同宿主收到的实际回执检验离线、切换和意外中断的处理。

### 第 26 轮 · 用同一个校验值复核 CC0 示例

- **问题**　同一提交的两份示例解压后全部相同，ZIP 却有 32 个字节不同。文件属性、换行与压缩实现都会影响结果。
- **改进**　[Windows 单文件程序和开发工具](BUILDING.md)统一使用固定元数据、LF 和无压缩存储。`aa# examples --verify 文件名.zip` 逐字节比对，不解压、不改动输入。文件更大，但能直接复核同版本的发布校验值。
- **验证**　[许可测试](tests/test_licenses.py)比较 LF 和 CRLF 检出副本。[单文件测试](tests/windows/check_cli_bundle.py)比对两条导出路径，验证空包、截断、尾部追加、单字节变化和不存在的文件。独立示例增加 `--check-clocks`，可复跑 5,000 个本地日的逐分钟定时测试。
- **复用**　[SourceZip.cs](maa-arknights-assistant/cli/SourceZip.cs) 是第 10 个可独立复用的 CC0 模块，不依赖桌面桥接。示例包保留三份双授权源码及许可文本。合并发行物仍按 AGPL 提供。
- **下一步**　继续用不同的真实安装与宿主反馈核对无需开发工具的部署和升级路径。

### 第 27 轮 · 让安装后的技能示例整段可用

- **问题**　缺少原生 MCP 连接器时，模型会整段复制技能中的 PowerShell。开发版把两条说明混进代码块，复制后出现四处语法错误，工具根本没收到请求。
- **改进**　[技能](maa-arknights-assistant/SKILL.md#连接)只需替换末行的工具名和 JSON，局部设置不会影响调用者。模板按流校验文件，失败时保留结构化回执。升级识别前一版原文，保留用户的修改。
- **验证**　Windows PowerShell 5.1 和 PowerShell 7 解析四份文档的六段示例。[隔离升级测试](tests/windows/check_skill_upgrade.py)核对三个宿主目录，用 PowerShell 7 运行已安装的模板，验证离线、中文命中、错误参数和四种损坏记录。没有连接真实宿主或启动 MAA。
- **复用**　[整段示例校验](tests/windows/check_skill_client.ps1)按 CC0 提供，Markdown 提取和语法解析可独立使用。安装目录、工具和预期结果针对 AA#。
- **下一步**　核对导出的 MCP 命令能否真正完成握手，并单独报告 MAA 是否在线。

### 第 28 轮 · 验证本机 MCP 和实际控制权限

- **问题**　复制配置只能证明 AA# 生成了命令。助手连不上时，用户很难判断是入口已过期、MAA 没有响应还是控制开关已关闭。实测还发现，通过辅助功能切换复选框时，WPF 只发出状态变化，旧版只听点击事件，导致开关和权限不一致。
- **改进**　[`aa# mcp --check`](maa-arknights-assistant/references/native-mcp.md#接入自检)实际启动已核对的本机 MCP 命令，比较两种握手的完整工具定义，查询一次桌面状态并检查退出。它不改设置，不推测第三方连接状态。控制和接续确认都跟随勾选状态，关闭立即生效，开启需先保存。
- **验证**　[跨版本测试](tests/windows/check_skill_upgrade.py)覆盖离线、旧入口和损坏记录。[WPF 测试](tests/windows/check_host_page.ps1)用自动化接口切换开关并锁住设置文件，核对保存失败时的权限。[官方 MAA 测试](tests/windows/check_managed_startup.ps1)核对在线、关闭、重新读取偏好和重启后的界面。
- **复用**　[JsonLineRpc.cs](maa-arknights-assistant/cli/JsonLineRpc.cs) 是第 11 个独立 CC0 模块，提供有长度限制的单行 JSON-RPC 请求和回复核对。[示例](tests/standalone/Program.cs)覆盖分段 UTF-8、通知、错误编号、重复键和截断。AA# 专用握手逻辑见 [McpCheck.cs](maa-arknights-assistant/cli/McpCheck.cs)。桥接适配保留原许可。
- **下一步**　把同一项检查放到 MAA 的「AA#」页，方便不使用终端的用户。

### 第 29 轮 · 在 AA# 页对照助手回执

- **问题**　终端能连接本机服务，无法说明用户正在对话的助手收到过当前窗口的回复。旧会话、多个客户端和缓存结果容易混淆。
- **改进**　[「检查连接」与「复制验证提示」](maa-arknights-assistant/references/native-mcp.md#接入自检)把核对放到同一页。第二步生成临时窗口标记，提示中不含答案。用户可将窗口标记与一次只读状态回复对照。标记不参与权限判断，不记录助手身份。
- **验证**　[页面测试](tests/windows/check_host_page.ps1)检查三种宽度、失效时清空结果和提示原文。[官方 MAA 测试](tests/windows/check_managed_startup.ps1)通过另一个 MCP 客户端读取两次不同标记，核对关掉控制后的状态。测试程序将复制内容截留在内存里。
- **复用**　终端和桌面共用 [McpCheck.cs](maa-arknights-assistant/cli/McpCheck.cs)。[JsonLineRpc.cs](maa-arknights-assistant/cli/JsonLineRpc.cs) 和 [ReviewWindow.cs](maa-arknights-assistant/cli/ReviewWindow.cs) 作为 CC0 独立模块，分别提供通信核对和基于单调时钟的过期逻辑。WPF 适配沿用原许可。
- **下一步**　继续检查安装和版本切换时不同宿主会看到哪些回执，避免把一次成功的连接误认为游戏已经就绪。

### 第 30 轮 · 安装脚本按时交还控制

- **问题**　启动程序本身可能停住。用延迟测试复现时，脚本约 2.4 秒生成超时回执，但调用它的短时 PowerShell 约 8.6 秒才退出。静默的后台任务也可能一直占着外层输出管道。
- **改进**　只把进程启动交给 .NET 任务，使用单调计时核对剩余等待时间。普通调用和后台准备都使用独立输入输出。提前收到的准备结果直接返回，超时不重放写操作，权限拒绝保持停止。未改发布版本或包校验值。
- **验证**　[短时客户端测试](tests/windows/check_bootstrap_eof.py)分别模拟两次 9.5 秒的启动阻塞，在总计约 4 秒后读到两份回执。两种兼容路径还验证延迟任务仅完成一次。[进程测试](tests/windows/check_bootstrap_process.ps1)核对快速拒绝、损坏回执、后台准备及升级信息。[安装验收](tests/windows/check_installer_receipt.ps1)分开报告安装和后续查询的结果。
- **复用**　[Invoke-AASharpProcess](packaging/install.ps1) 和上述进程测试按 CC0 提供。通用调用仅依赖 Windows PowerShell 或 PowerShell，后台准备参数属于 AA#。见[开发说明](BUILDING.md)。
- **下一步**　继续用真实宿主核对短时调用、原生连接器和用户自行修改的说明，优先消除会导致重复请求的反馈。

### 第 31 轮 · 启动成功后再交给工具

- **问题**　安装脚本的等待时限管不到直接启动 EXE 的技能客户端。隔离测试见过外层 PowerShell 等待数分钟，助手也就难以区分请求未发出和发出后缺少结果。
- **改进**　[完整调用模板](maa-arknights-assistant/SKILL.md#连接)最多等待 30 秒启动本机客户端，确认启动成功后才发送参数。没有发送与回执未知分别处理，等待启动的上限不限制真实工具的执行时间。前一版原文可自动升级，保留本地修改。
- **验证**　[安装后实测](tests/windows/check_skill_client.ps1)检查 UTF-8、迟到、拒绝、启动失败、损坏回执与释放。迟到和拒绝时写入 0 字节，发送后缺少回执也只尝试一次。[单文件 MCP 测试](tests/windows/check_cli_mcp.py)核对空输入不会变成默认请求。
- **复用**　[模板](maa-arknights-assistant/SKILL.md#连接)和[测试替身](tests/windows/check_skill_client.ps1)均按 CC0 提供。等待与输入流验证可复用，安装路径、工具名和回执语义属于 AA#。
- **下一步**　继续跟踪真实宿主在冷启动和权限受限时的表现，优先核对接入成功率和每次任务的实际提交次数。

### 第 32 轮 · 接续之后仍能看见今天的回执

- **问题**　早班完成，晚班在新一轮接续后，最近一次进度只显示晚班。玩家很难判断先前跑过哪些任务。
- **改进**　「AA# → 当前任务 → [今日回执](maa-arknights-assistant/references/tasks.md#今天跑过哪些任务)」、`aa# status --today` 和 `maa_status {"view":"today"}` 按每份队列的本地确认日期展示。历史摘要与新一轮任务一同保存，不复制登录名和原始设置。不改变接续、授权或停止逻辑。
- **验证**　[两轮接续](tests/windows/check_plan.py)和[模拟宿主](tests/windows/check_maa_host.py)覆盖跨配置重启、客户端退出、错误宿主与原生定时隔离。[记录测试](tests/native-diagnostics/ReceiptChecks.cs)检查 128 份上限、跨日、过期、损坏与只读查询。未用真实账号执行。
- **复用**　[ReceiptBook.cs](maa-arknights-assistant/cli/ReceiptBook.cs) 是第 12 个独立的 CC0 模块，可按批次和序号去重、检查冲突并按本地日期或时长筛选。[RunHistory.cs](maa-arknights-assistant/cli/RunHistory.cs) 处理 AA# 数据。MAA 适配与合并发行物保留原许可。
- **下一步**　在开始前的预览里就提醒同名配置今天完成过的任务，保留原计划，由玩家决定如何处理。

### 第 33 轮 · 开始前看见同类任务的回执

- **问题**　一份配置可能早上经 AA# 执行，中午又由 MAA 定时启动。晚上预览时，用户要逐条翻记录才能知道任务有没有重复。
- **改进**　[预览官方配置](maa-arknights-assistant/references/tasks.md#今天有同类任务吗)会按来源标注同名配置今天完成的同类任务、回执数和最近时间。只比较本次有效任务，不把唤醒算作重复。接续时保留中断后的定时观察范围。提醒不改变执行顺序、任务和授权。
- **验证**　[模拟宿主](tests/windows/check_maa_host.py)核对跨重启后的两个来源，保护仓库时过滤库存任务。[预览测试](tests/windows/check_plan.py)核对不同配置、重复回执、仅唤醒、失败定时、损坏记录和两份配置各自的资源授权。
- **复用**　CC0 [ReceiptBook.Compare](maa-arknights-assistant/cli/ReceiptBook.cs) 比较已核实的操作与计划，支持自定义比较规则。来源、时区、范围和展示留给调用方，见[独立示例](tests/standalone/Program.cs)。
- **下一步**　让桌面用户在 AA# 页点选本轮的配置和顺序，单独预览，确认后按保护仓库的规则运行。

### 第 34 轮 · 在 AA# 页按勾选顺序轮换配置

- **问题**　桌面上能查看所有配置，却不能指定本轮只跑哪几份。未配置好的默认项也会影响整批检查。
- **改进**　[按顺序选配置](maa-arknights-assistant/references/tasks.md#按顺序选配置)默认不选任何配置，按勾选顺序编号。打开保护仓库并通过预览，确认后才能运行。重排、清空、重读或离开页面会撤销确认。原来的所有配置入口仍只读。
- **验证**　[WPF 测试](tests/windows/check_host_page.ps1)覆盖改序、不可显示的名称、窄窗口和长名单。[官方 MAA 测试](tests/windows/check_managed_startup.ps1)使用隔离的默认项与两份虚构配置，只检查预览和确认。[模拟宿主](tests/windows/check_plan.py)执行单选、反序、过期配置与重复请求。首次切号过程中若日志已轮转，且没有初始文件可供核对，后续任务保持停止。
- **复用**　[SelectionOrder.cs](maa-arknights-assistant/cli/SelectionOrder.cs) 是第 13 个独立 CC0 模块，可用于任意按勾选顺序编号的列表。它不依赖 WPF 或 MAA。读取 MAA 配置的 [Profiles.cs](maa-arknights-assistant/bridge/windows/Profiles.cs) 沿用 AGPL。
- **下一步**　区分切号未确认、后续任务结果未知等中断情况，告诉用户该核对什么。

### 第 35 轮 · 结果待核对时指出中断步骤

- **问题**　反序轮换测试暴露了两个容易混淆的情况。切号结果不明要先核对账号，已切号但后续队列没有可靠结果则要检查任务和实际消耗。以前二者都只显示「待核对」。
- **改进**　[当前任务与精简状态](maa-arknights-assistant/references/tasks.md#中断后该核对哪一步)说明还缺哪一步的证据。助手从 `review_step.next_action` 判断该看账号还是队列。未确认的任务仍不计入完成数，也不能自动重试或接续。
- **验证**　[记录测试](tests/native-diagnostics/ReceiptChecks.cs)覆盖提交不明、结果不明、步骤之间、最终登记和无效证据。[模拟运行](tests/windows/check_plan.py)与[宿主交接](tests/windows/check_hosted_flow.py)核对切号失败、后续队列中断和未确认的请求。另有[单项停止与全账号轮换](tests/windows/check_cli_flow.py)测试。
- **复用**　[RunProgress.cs](maa-arknights-assistant/cli/RunProgress.cs) 和[独立测试](tests/standalone/Program.cs)按 CC0 提供。通用核对只依赖步骤顺序和回执，AA# 另行解释账号与任务含义。
- **下一步**　让持续打开的今日回执跟随队列变化，核对跨午夜、切换标签页和旧查询迟到时的显示。

### 第 36 轮 · 让今日回执跟随进度和本地日期

- **问题**　打开回执后，如果下一份配置跑完或电脑跨过午夜，旧列表会一直留到手动刷新。
- **改进**　[今日回执](maa-arknights-assistant/references/tasks.md#今天跑过哪些任务)展开时沿用页面已有的检查周期。进度与日期没有变化时跳过重复查询。收起或离开页面后，旧查询返回也不会再写入列表。
- **验证**　[面板测试](tests/windows/check_host_page.ps1)模拟同一轮两份配置依次完成、午夜、时区变化、读取恢复和关闭。[官方 MAA 隔离测试](tests/windows/check_managed_startup.ps1)用已结束的虚构记录对照页面和 MCP，移除后应自动回到空列表。两项都不提交游戏任务。
- **复用**　[LatestSnapshot.cs](maa-arknights-assistant/cli/LatestSnapshot.cs) 是第 14 个独立 CC0 模块，适合在一个调度线程上合并频繁的读取请求。见[独立示例](tests/standalone/README.md)。合并发行物沿用 AGPL。
- **下一步**　在豆包的双账号实测中核对休眠唤醒、跨日和切换配置时的提示。单独记录实测结果，不把模拟记录当作游戏完成凭据。

### 第 37 轮 · 跨午夜合看 AA# 和 MAA 定时回执

- **问题**　用一份昨晚 23:59:50 的 AA# 回执和一份今晨的定时记录复现。今天的 AA# 清单是空的，定时详情也看不到昨晚手动交给助手的那份队列。
- **改进**　在回执里点「[合看近 24 小时](maa-arknights-assistant/references/tasks.md#合看近-24-小时)」，或用 `aa# status --recent`、`maa_status {"view":"recent"}`。列表按确认时间倒序，分开标注来源。未确认完成的定时另计，缺少记录不会触发补跑。
- **验证**　同一组虚构记录合看得到两条，切回今天仍为零。[本地记录测试](tests/native-diagnostics/ReceiptChecks.cs)核对毫秒边界、重复与冲突、不可读的定时记录及只读性。[预览测试](tests/windows/check_plan.py)复核配置名和任务明细。[面板测试](tests/windows/check_host_page.ps1)覆盖跨午夜、范围切换与到期。
- **复用**　[ReceiptBook.ConsistentBy](maa-arknights-assistant/cli/ReceiptBook.cs) 和[多来源示例](tests/standalone/Program.cs)按 CC0 提供。调用方定义编号和一致性条件，AA# 另行解析 MAA 的定时记录。合并发行物沿用 AGPL。
- **下一步**　复核不同助手遇到客户端启动延迟和访问被拒绝时的用户提示，并在真实双号验收时对照本机回执与游戏结果。

### 第 38 轮 · 让助手分清未发送和送达未知

- **问题**　单文件测试遇到过 Windows 拒绝启动，复查发现技能模板对启动前的读取错误缺少统一处理。五种模拟异常都会抛出原始错误，其中三种包含路径或测试中的私有文本。
- **改进**　[技能模板](maa-arknights-assistant/SKILL.md#连接)在读取安装记录、核对程序和启动时明确标记未发送。写入后拿不到可信回复则保留送达未知。访问被拒绝时始终停止。见[阶段与处理方法](maa-arknights-assistant/references/native-mcp.md)。
- **验证**　[模板测试](tests/windows/check_skill_client.ps1)在独立目录检查缺失、损坏、占用和拒绝读取，以及空对象和无效返回值。发送前受阻的测试写入零字节，发送后失败的测试只写一次。安装与回滚继续保留玩家改动。
- **复用**　模板和测试按 CC0 提供。可复用带阶段标记的错误处理、只在确认启动后写入和一次性回执检查。安装路径、命令与 MCP 字段属于 AA#。
- **下一步**　用豆包的真实安装过程核对不同宿主展示的提示，继续区分本机检查、助手实际连接与游戏验收。

### 第 39 轮 · 在终端直接查到能用的命令

- **问题**　在发布格式的单文件程序中，`aa# help status`、`aa# --text help` 和 `aa# --version --json` 都返回错误。原有状态帮助只显示参数名 `view`，无法据此找到近 24 小时的入口。
- **改进**　[总览与分项帮助](maa-arknights-assistant/cli/Human.cs)共用命令说明。`aa# help status` 直接列出四种用法。`aa# help plan` 展示指定配置顺序和只预览剩余配置的方法。脚本可用 `aa# --version --json` 查询本程序版本。
- **验证**　[单文件测试](tests/windows/check_cli_bundle.py)在空目录核对帮助、选项和版本格式。[MCP 测试](tests/windows/check_cli_mcp.py)比对六个命令的工具定义。帮助查询不执行任务。
- **复用**　命令清单、文字排版和参数测试均可按 CC0 复用，双授权文件保留原有选项，见 [Human.cs](maa-arknights-assistant/cli/Human.cs) 与 [Program.cs](maa-arknights-assistant/cli/Program.cs)。命令按英文展示，安装器语言和桌面设置不受影响。
- **下一步**　继续根据真实安装和双账号使用反馈核对提示能否指导下一步操作。

### 第 40 轮 · 同时启动时先等锁

- **问题**　完整回归中，旧版 Python 客户端偶发在首次打开 `launch.lock` 时收到权限错误。让一个调用方先锁住空文件的首字节便可稳定复现。后来的调用方在等待前尝试写入，写入本身就会失败。
- **改进**　[旧版入口](maa-arknights-assistant/scripts/maa_agent.py)直接申请首字节锁，不写占位符。空文件也能锁定该范围，见 [Python 文件锁说明](https://docs.python.org/3/library/msvcrt.html#msvcrt.locking)和 [Microsoft 运行库说明](https://learn.microsoft.com/en-us/cpp/c-runtime-library/reference/locking?view=msvc-170)。Windows 单文件程序原本就直接申请锁，安装和运行仍不需要 Python。
- **验证**　[并发测试](tests/test_tools.py)覆盖空文件、旧版已有内容、真正的打开失败和另一个持有者先进入。40 组双调用模拟中，每组只发起一次启动。另在同一个空文件上用 .NET 与 Python 互相核对占用和释放，没有启动真实模拟器。
- **复用**　`file_lock` 及上述测试按 CC0 提供，适用于 Windows 上使用同一文件和同一字节范围协调的进程。
- **下一步**　让旧客户端并发场景继续参与回归。真实助手安装、双号日常与设备睡眠唤醒仍需分别验收。

### 第 41 轮 · 下载 MAA 中断后保留进度

- **问题**　首次安装的 MAA 完整包接近 300 MB。原来一次网络中断就会丢失已经下载的部分。
- **改进**　[安装流程](maa-arknights-assistant/cli/ProvisionMaa.cs)只接续与固定版本和架构匹配的[本机缓存](maa-arknights-assistant/cli/InstallationDownload.cs)，解压前重新核对整包。拒绝错位响应，兼容忽略范围请求的下载源。保留无关文件，安装与卸载不会并发处理同一个包。
- **验证**　[独立测试](tests/standalone/Program.cs)涵盖中断、取消、损坏、分段与完整响应切换。[Windows 测试](tests/windows/install-native/TransferChecks.cs)涵盖连续中断、硬链接、替换和权限失败。用已核验的官方 x64 ZIP 预置前 295,470,762 字节，从官方源补齐最后 65,536 字节，整包验证、解压、登记、卸载通过。
- **复用**　[VerifiedTransfer.cs](maa-arknights-assistant/cli/VerifiedTransfer.cs) 是第 15 个可独立提取的 CC0 模块，只需 .NET 基础库，调用方负责选择临时文件和可信摘要。见[示例](tests/standalone/README.md)。合并发行物沿用 AGPL。
- **下一步**　在安装窗口显示真实进度，让从中途接手的助手也能核对当前步骤。

### 第 42 轮 · 看清 MAA 下载进度，随时暂停

- **问题**　首次安装只显示循环进度条。用户不知道下载到了哪里，也没有安全暂停的入口。
- **改进**　[双语安装窗口](maa-arknights-assistant/cli/DesktopUi.cs)显示下载量、总量、百分比和沿用的字节数。有可用缓存时能暂停下载，下次打开 AA# 会询问是否继续。下载结束后分开显示校验、解压和完成安装，期间禁用暂停。
- **验证**　[窗口控件测试](tests/native-diagnostics/Program.cs)在中英文下检查 75% 进度、复用量、暂停和解压阶段。[安装测试](tests/windows/install-native/TransferChecks.cs)用模拟响应连续暂停两次，逐次检查下次请求的起点、已保存字节、安装锁释放以及 MAA 未被启动。
- **复用**　[进度状态与格式化](maa-arknights-assistant/cli/InstallationDownload.cs)、窗口和测试按 CC0 提供。Windows 窗口依赖项目内安装流程，通用下载与取消逻辑可单独提取。合并发行物沿用 AGPL。
- **下一步**　让命令行和 MCP 也能看见正在安装的步骤和可以继续的下载。

### 第 43 轮 · 助手重新连接后也能说明安装进度

- **问题**　MAA 尚未启动时，另一个助手只看到宿主离线，容易再次提交安装。用户已从窗口安装成功时，早先的下载失败也可能盖住当前状态。
- **改进**　[进度发布](maa-arknights-assistant/cli/InstallationDownload.cs)限当前 Windows 会话，只提供阶段和计数。`aa# desktop-status`、`bootstrap --status` 与 [MCP](maa-arknights-assistant/references/native-mcp.md#查看安装进度)区分进行中、已保存和已就绪。已确认的同版宿主可结束旧的下载错误，权限拒绝与无法核对的任务回执仍须单独处理。
- **验证**　[跨进程测试](tests/windows/cli-flow/BootstrapCases.cs)独立启动 CLI 和 MCP 读取同一进度，核对下载与已保存状态、提示、重复提交、无效记录和过期错误。没有写入任务、加载真实 MAA 或触发下载。
- **复用**　[进度窗口与缓存](maa-arknights-assistant/cli/InstallationDownload.cs)、[状态合并](maa-arknights-assistant/cli/Bootstrap.cs)和测试按 CC0 提供，依赖 Windows 和 AA# 的安装记录。独立传输模块仍不依赖宿主。合并发行物沿用 AGPL。
- **下一步**　让网络受限的用户也能从窗口选用已有的官方 ZIP。

### 第 44 轮 · 从安装窗口选择官方完整包

- **问题**　网络受限或手边已有官方 ZIP 时，用户需要翻命令行参数。误选安装包后也缺少直接重选的入口。
- **改进**　[中英文安装窗口](maa-arknights-assistant/cli/DesktopUi.cs)按本机架构显示文件名和大小。下载中断或文件不匹配时可直接重选。选择离线文件后绝不自行改为下载。[CLI 帮助](maa-arknights-assistant/cli/Human.cs)同步说明 `--maa-zip`。MCP 仍不接收任意本地文件。
- **验证**　[控件测试](tests/native-diagnostics/Program.cs)检查两种语言、空缓存、部分缓存和完整缓存下的三个按钮。[离线测试](tests/windows/install-native/TransferChecks.cs)验证无效路径、名称正确但内容错误的 ZIP 不会改变原文件、丢失已有下载或触发 HTTP。官方 x64 完整包在隔离目录完成校验、安装与卸载。原 ZIP 的 SHA-256 未改变。
- **复用**　[选择与校验流程](maa-arknights-assistant/cli/ProvisionMaa.cs)、双语控件和测试按 CC0 提供，依赖 AA# 项目与 Windows 桌面。官方 ZIP 和合并程序保留各自的许可。
- **下一步**　核对慢速下载和耗时解压时是否能明确看出进度。

### 第 45 轮 · 下载到 100% 后，显示解压和核对进度

- **问题**　官方 x64 包下载完后，解压和逐个核对文件还要数十秒。进度停在 100% 容易被误认为已经装好。
- **改进**　[安装器](maa-arknights-assistant/cli/ProvisionMaa.cs)在首次写入前预检全包路径，按实际完成的文件数报告解压进度。[登记流程](maa-arknights-assistant/cli/ProvisionPrivateMaa.cs)另行报告已核对文件数。窗口、终端和 MCP 都显示当前阶段，不传送文件名。
- **验证**　[官方包验收](tests/windows/install-native/TransferChecks.cs)逐次检查两个阶段从 0 到 10,311 的每个计数，跳过 68 个目录。另测保留空目录、拒绝覆盖、路径异常时不落盘。[跨进程测试](tests/windows/cli-flow/BootstrapCases.cs)核对下载 100% 和解压 76% 的区分。
- **复用**　上述流程和测试按 CC0 提供。单个文件解压使用 [.NET ExtractToFile](https://learn.microsoft.com/en-us/dotnet/api/system.io.compression.zipfileextensions.extracttofile?view=net-10.0)，运行需要 Windows 和 AA# 安装逻辑。合并发行物沿用 AGPL。
- **下一步**　把固定的下载总时限改为识别真正没有进展的连接。

### 第 46 轮 · 慢速下载继续，停滞下载及时提示

- **问题**　原有 10 分钟总时限会在慢速连接持续收到内容时打断安装。完全停滞又可能要等很久才有反馈。
- **改进**　下载 MAA 时使用 90 秒无进展时限，连接与每次写入进度都会重新计时，整包本地校验阶段停表。用户暂停单独处理。脚本自身等待时限和 AA# 程序更新流程保持不变。
- **验证**　[纯内存示例](tests/standalone/Program.cs)通过模拟时钟每 45 秒传入一字节，持续超过 10 分钟，随后完成校验。另测中途停滞 91 秒、从第 5 字节继续以及手动取消。未更改系统时间。
- **复用**　[VerifiedTransfer.cs](maa-arknights-assistant/cli/VerifiedTransfer.cs) 的可选超时重载和时钟示例按 CC0 提供。依赖 .NET 基础库，使用 [CancelAfter](https://learn.microsoft.com/en-us/dotnet/api/system.threading.cancellationtokensource.cancelafter?view=net-10.0) 重新计时，不依赖 AA# 和 Windows。合并发行物沿用 AGPL。
- **下一步**　继续核对不同助手的进程生命周期，在真实部署时区分下载中断与客户端失去回复。

### 第 47 轮 · 准备 MAA 时，同一条 MCP 连接仍能查进度

- **问题**　同一连接上，`maa_setup` 会挡住后面的心跳、取消和进度查询。用临时安装锁可稳定复现心跳在准备请求之后返回。
- **改进**　[MCP 输入循环](maa-arknights-assistant/cli/Mcp.cs)可在一项准备进行时继续接收查询，按 ID 返回。重复准备和冲突动作不会加入等待队列。正常 EOF 与明确取消分开处理。[宿主交接](maa-arknights-assistant/cli/Desktop.cs)在提交前检查取消，不重放已交接的操作。
- **验证**　[隔离客户端测试](tests/windows/cli-flow/SetupConnectionCases.cs)先扣住模拟宿主的回复，直到客户端收到心跳和进度。检查协议的两种调用形式、数字与字符串 ID、重复 ID、第二次准备、关闭 MAA、进度暂缺、正常 EOF 与明确取消。无须真实设备。
- **复用**　MCP 接入与测试按 CC0 提供，依赖 AA# 的授权、安装和状态逻辑，交接代码保留原文件的许可。[使用说明](maa-arknights-assistant/references/native-mcp.md#查看安装进度)列出取消边界。合并发行物沿用 AGPL。
- **下一步**　核对一次只能发出一项工具请求的助手是否也能收到进度。

### 第 48 轮 · 主动向等待中的 MCP 客户端报告安装进度

- **问题**　有的助手需要等工具返回，无法在同一连接里再发一次查询。首次下载和解压因此像是卡住了。
- **改进**　客户端在 `maa_setup` 请求的 `_meta` 中提供 `progressToken` 时，AA# 按 [MCP 规范](https://modelcontextprotocol.io/specification/2025-11-25/basic/utilities/progress)发送进度。通知使用原令牌，正文只包含步骤和计数。默认不发送，实际返回状态仍以请求回执为准。[接入说明](maa-arknights-assistant/references/native-mcp.md#查看安装进度)区分通知序号和阶段百分比。
- **验证**　[独立测试](tests/standalone/Program.cs)让接收端暂停，同时提交一百次更新，最近八条留在队列中。检查字符串和数字令牌、递增序号、限频、取消和完成。[协议测试](tests/windows/cli-flow/SetupConnectionCases.cs)使用官方 x64 ZIP 填充完整缓存，收到校验、解压和核对通知，同一连接可查询文件数。在交接前明确取消，没有启动 MAA 或创建任务。
- **复用**　[McpProgress.cs](maa-arknights-assistant/cli/McpProgress.cs) 为第 16 个独立 CC0 模块，依赖 .NET 基础库。接收端由调用方提供，通知模块不编入桥接。合并发行物沿用 AGPL。
- **下一步**　由实际接入的助手在获准的测试环境里核对进度通知、意外断线和重连，保留不支持通知时的只读查询入口。

### 第 49 轮 · 回执窗口关闭验收等待实际结果

- **问题**　在官方 MAA 的界面回归里，刚点击收起回执就检查文字，偶发把仍在处理中的操作判为失败。重复开合时第 24 次首次读取仍为「收起回执」，196 毫秒后已恢复「今日回执」且内容清空。没有创建工作流。
- **改进**　[官方宿主验收](tests/windows/check_managed_startup.ps1)按 [Windows UI 自动化的异步调用约定](https://learn.microsoft.com/en-us/dotnet/api/system.windows.automation.provider.iinvokeprovider.invoke?view=windowsdesktop-10.0)等待按钮恢复和旧内容消失，最多 5 秒。每次检查都核对任务文件，不会补点。未更改生产程序的交互逻辑。
- **验证**　模拟延迟恢复、一直没有关闭、旧内容残留及等待期间出现工作流。只有第一种通过，其余三种分别报告故障。
- **复用**　验收函数沿用所在脚本的 CC0 或 AGPL 双重许可，依赖 Windows UI 自动化。合并程序沿用 AGPL。
- **下一步**　继续用真实安装和不同助手核对用户可见的回执、取消与重连体验。

### 第 50 轮 · 从上次游戏刷新起核对两种回执

- **问题**　凌晨查本地「今日」会漏掉昨晚的回执，查近 24 小时又可能带入刷新前的旧队列。两者都难以直接回答这个游戏日跑过什么。
- **改进**　[游戏日查询](maa-arknights-assistant/references/tasks.md#游戏刷新后完成了什么)支持 `aa# status --game-day` 和 `maa_status {"view":"game_day"}`。按当前配置或指定参考服的 04:00 换日，标明本地刷新时间，合看 AA# 与原生定时的完成回执。只按时间筛选，不推断玩家或服务器身份，不改变旧查询。
- **验证**　六个客户端、跨年午夜、刷新前一毫秒与正点、同一时刻的独立来源、不同显示时区、无效参考服及离线只读查询。模拟两个队列在 04:00 同时完成，新游戏日记两份，之前的回执均不带入。
- **复用**　[ServiceDay.cs](maa-arknights-assistant/cli/ServiceDay.cs) 以 CC0 独立导出，只需 .NET 基础库。支持自选固定 UTC 偏移和每日刷新时刻。客户端对应关系放在 [GameClock.cs](maa-arknights-assistant/cli/GameClock.cs)。合并程序仍为 AGPL。
- **下一步**　让 AA# 页的回执面板能切换到游戏日，并在跨刷新点或更换参考服时主动更新。

### 第 51 轮 · 在 AA# 页直接按游戏日看

- **问题**　核对刷新后的任务还要打开终端。面板保持打开时，跨过 04:00 或切换客户端都可能改变该显示的回执。
- **改进**　在「今日回执」增加「按游戏日看」。面板标出参考服和下次刷新时间，失去参考服时清除旧结果。随时可切换到近 24 小时，收起后重开默认回到本地今日。
- **验证**　[WPF 测试](tests/windows/check_host_page.ps1)检查 720、872 和 1152 宽度，覆盖跨午夜、原地跨刷新点、同分钟切换时区、过期答复、未知服及恢复。全程用测试记录，没有提交任务。
- **复用**　界面控制器与 XAML 沿用 CC0 或 AGPL 双重许可，布局测试采用 CC0。读取 MAA 配置和绑定按钮的上游适配代码保留 AGPL。独立程序可直接复用 CC0 的 [LatestSnapshot](maa-arknights-assistant/cli/LatestSnapshot.cs) 与 [ServiceDay](maa-arknights-assistant/cli/ServiceDay.cs)。
- **下一步**　让多配置运行预览按每份配置的游戏日提示重复任务，避免用户手工对照昨晚的回执。

### 第 52 轮 · 每份配置分别核对刷新后的同类任务

- **问题**　跨午夜预览时，两个服的回执可能属于不同的游戏日。只看今天容易漏掉昨晚的任务，也会把刷新前的作战算到新的一天。
- **改进**　[运行预览](maa-arknights-assistant/references/tasks.md#今天有同类任务吗)用同一批回执和同一时刻，逐份配置计算游戏日。相同参考服共用一行刷新提示，混服分开列。保留 `review.today`，新增 `review.game_day` 和每项 `game_day.sources`。仍只提示，同名配置不视为同一账号。
- **验证**　北京时间 03:10 对照两份 02:59 的定时回执，按本地今天匹配两份，按游戏日只匹配官服。覆盖缺失明细、仅唤醒、未识别参考服、受保护轮换和中断接续。接续时定时记录仍单独按中断时刻对照。
- **复用**　[PlanPreview.cs](maa-arknights-assistant/cli/PlanPreview.cs) 与 [ReviewText.cs](maa-arknights-assistant/cli/ReviewText.cs) 采用 CC0，依赖 AA# 里的计划结构。可单独取用 CC0 的 `ReceiptBook.Compare` 和 `ServiceDay.At`。合并程序仍为 AGPL。
- **下一步**　防止在服务器换日后使用上一游戏日的预览确认新任务。

### 第 53 轮 · 避免换日后沿用旧确认

- **问题**　03:59 预览的同类任务到了 04:00 可能属于上一游戏日。多服轮换还会先后经过不同的刷新点，原本只检查 15 分钟有效期和设置变化。
- **改进**　[预览确认](maa-arknights-assistant/references/tasks.md#按确认过的计划启动)取所选配置当前游戏日的交集。提前提示即将刷新，跨界后清除旧回执与确认。收到提交时和写入工作流前分别复核。只影响带游戏日对照、尚未提交的预览。已登记提交优先返回原任务，已启动队列继续运行。
- **验证**　模拟混服的最早刷新、回拨至前一天、临界时刻、提交复核中换日、重复提交和重新确认。WPF 在刷新前最后一刻保留按钮，到点清除编号、接续操作和勾选。测试没有更改 Windows 时间或运行游戏。
- **复用**　[ServiceDay.CommonWindow](maa-arknights-assistant/cli/ServiceDay.cs) 以 CC0 导出，用于多个固定偏移服务，空集合和无交集返回空值。合并程序沿用 AGPL。
- **下一步**　核对原生定时的开始时刻与服务器刷新窗口，提前说明可能中断的队列。

### 第 54 轮 · 定时开始遇到游戏闪断时提前提醒

- **问题**　原生定时按 Windows 本机时间执行，服务器刷新却使用自己的时区。普通定时错过切换配置时，还可能运行另一份队列。
- **改进**　[定时预告](maa-arknights-assistant/references/manual/06-schedule.md#定时遇到游戏刷新)按推演的活动配置列出服务器时间和游戏日。依据 [MAA 手册](https://docs.maa.plus/zh-cn/manual/introduction/others.html)，对服务器时间 04:00 至 04:10 含边界分钟的开始给出本机时间建议。只读提醒，不改动定时或强制执行选项。
- **验证**　[时间推演用例](tests/windows/cli-flow/ScheduleCases.cs)覆盖刷新前后、韩服和美服、只切配置、切换错过、强制跳过、同分钟抢占、客户端缺失和本地时钟跳过与重复。区分定时触发和实际完成。
- **复用**　[GameClock.cs](maa-arknights-assistant/cli/GameClock.cs) 和定时预演为 CC0，依赖 AA# 的计划数据结构。独立模块 `ServiceDay` 与 `DailyTimeline` 可单独导出。读取 MAA 的适配文件沿用 AGPL。
- **下一步**　核对定时实际结果和预计游戏日的差异，重点检查执行中跨刷新点的队列。

### 第 55 轮 · 标明跨刷新点完成的定时队列

- **问题**　定时 03:55 开始、04:05 完成时，回执属于新游戏日，但仅凭整队完成时间无法判定每项任务在哪天执行。
- **改进**　[游戏日回执](maa-arknights-assistant/references/tasks.md#游戏刷新后完成了什么)给跨刷新的 MAA 定时标出起止时间。多配置预览只提示与计划匹配的跨刷新任务。仍按队列完成时间计一次，不从旧摘要反推未记录的开始时间。
- **验证**　同一份回执用不同参考服核对，覆盖刷新前一毫秒开始、正点完成、正点才开始、同一条重复保存、只唤醒、失败及继续剩余配置。跨刷新计数不会增加完成总数。
- **复用**　[ServiceDay.CompletedAcrossReset](maa-arknights-assistant/cli/ServiceDay.cs) 可按 CC0 独立使用。游戏和定时记录的解释保留在 AA# 里，合并发行物沿用 AGPL。
- **下一步**　复核面板、终端和 MCP 对相同回执的显示，检查发版前试用包与独立源码的一致性。

### 第 56 轮 · 输错参考服时直接说明可选项

- **问题**　用隔离的单文件终端输入 `aa# status --game-day official`，旧校验会报连接故障。实际只是客户端名称的大小写与 MAA 内部代码不一致。
- **改进**　终端参数接受六种客户端名的大小写变化。拼错时直接列出用法与可选项，不连接 MAA 或改选当前配置。`aa# status --game-day --help` 打开查询帮助。MCP 保留严格枚举，离线未指定时返回 `clients` 与 `choose_client`。
- **验证**　[终端测试](tests/windows/check_plan.py)核对六种大小写输入和错误拼写，空回执时没有额外请求。另用独立时区计算对照六个客户端的 CLI 与 MCP，跨刷新计数和起止边界一致。[MCP 测试](tests/windows/check_cli_mcp.py)验证大小写错误仍被拒绝。
- **复用**　[GameClock.cs](maa-arknights-assistant/cli/GameClock.cs) 的客户端表和命令行解析采用 CC0，依赖 AA# 的请求结构。单文件程序仍按 AGPL 分发。
- **下一步**　复查离线查询已有回执时等待宿主响应的开销，保留在线核对能力。

### 第 57 轮 · MAA 已退出时直接读取历史

- **问题**　离线核对一条有配置标识的旧回执时，客户端仍等了约两秒才放弃查询名称。退出后保留的 `windows.lock` 不能说明 MAA 还在运行。
- **改进**　只在只读历史查询中，若能确认当前会话没有对应程序进程，直接返回已保存的记录。无法判断时仍尝试原核验。不会缓存离线状态，不从其他副本取名，MCP 的宿主访问检查保持不变。
- **验证**　[模拟宿主](tests/windows/check_maa_host.py)在旧版观察到离线查询向桥接发请求。修复后四种离线查询均无请求，重新打开可读参考服、名称和定时。六组本机单次查询中，终端约 2.3 秒降到 0.22 至 0.23 秒，MCP 约 3 秒降到 0.94 至 0.97 秒。这是现场测试耗时。
- **复用**　[RunHistory.cs](maa-arknights-assistant/cli/RunHistory.cs) 的离线判断采用 CC0，依赖 Windows 进程与 AA# 的安装信息。仅需合并回执时可独立使用 CC0 的 [ReceiptBook.cs](maa-arknights-assistant/cli/ReceiptBook.cs)。原桥接许可和合并程序的 AGPL 不变。
- **下一步**　继续用实际部署和双账号反馈验证回执，区分宿主切换间隙和确实已退出，留意离线记录的可读性。

### 第 58 轮 · 接续后也看得见整次进度

- **问题**　早班已完成，接续只跑晚班。看到「1 / 1」，玩家和刚重新连接的助手很难判断两份配置是否都跑完了。
- **改进**　AA# 页、终端和 MCP 同时给出本轮和整次计数。只关联明确接续的剩余配置，按完整顺序核对历史回执。不把同名任务、定时或 MAA 重启当成接续。证据不足时只报本轮。执行范围和授权保持原样。
- **验证**　[五份配置分三轮](tests/native-diagnostics/RotationChecks.cs)跨午夜完成。调换顺序、缺回执、历史过期或本轮结果待查都不会误报完成。[模拟宿主接续](tests/windows/check_hosted_flow.py)只运行剩下的一份，[终端和 MCP](tests/windows/check_plan.py)核实 2 / 2 与 1 / 1 同时成立。
- **复用**　[BatchSequence.cs](maa-arknights-assistant/cli/BatchSequence.cs) 与[独立测试](tests/standalone/Program.cs)采用 CC0。只依赖 .NET，可独立核对分批任务。调用者提供已核实的前后轮关系及稳定标识。[RotationHistory.cs](maa-arknights-assistant/cli/RotationHistory.cs) 负责 AA# 记录的核对。合并程序仍按 AGPL 分发。
- **下一步**　同一张清单显示之前完成的配置、任务和时间，让用户不用在今日回执里另找早班。

### 第 59 轮 · 按原顺序核对接续前后的回执

- **问题**　想知道早班完成了哪些任务，还得翻回执。跨午夜或中间又跑过同名配置时，很容易认错。
- **改进**　AA# 页、终端和完整 MCP 查询合看同一次轮换，逐份保留任务、确认时间和原序号。取不到配置名时仍可看序号。精简查询保留整次计数，不为历史名称增加宿主请求。
- **验证**　[跨客户端接续](tests/windows/check_maa_host.py)核对了前一份的任务和时间。[长清单测试](tests/native-diagnostics/RotationChecks.cs)确认第 23 份结果待核对时仍可见。[模拟实例变更](tests/windows/check_plan.py)不显示旧名称。[WPF](tests/windows/check_host_page.ps1)覆盖 720、872、1152 三种宽度。
- **复用**　[RotationHistory.cs](maa-arknights-assistant/cli/RotationHistory.cs)、[RunReport.cs](maa-arknights-assistant/cli/RunReport.cs) 和 [RunHistory.cs](maa-arknights-assistant/cli/RunHistory.cs) 采用 CC0，依赖 AA# 的工作流与显示逻辑。可单独取用的批次核对仍在 [BatchSequence.cs](maa-arknights-assistant/cli/BatchSequence.cs)。桥接和合并发行物许可不变。
- **下一步**　预览剩余配置时先说明哪些已经完成，明确划分接下来将执行的范围。

### 第 60 轮 · 继续之前先看哪些配置不会再跑

- **问题**　预览只有「1. 晚班」，容易让人以为顺序变了，或误把早班重新加回去。
- **改进**　先列已完成、本次不再执行的配置，再按原序号展示本次队列、消耗与授权。使用已核对的名单，不额外读取配置。旧回执只供核对，保持提交内容和授权检查不变。
- **验证**　[第二次接续](tests/native-diagnostics/RotationChecks.cs)的预览保留前三份，待执行项从第 4 份开始。改序或丢失历史时不显示错误序号。[终端](tests/windows/check_plan.py)、[MCP](tests/windows/check_maa_host.py) 和 [AA# 页](tests/windows/check_host_page.ps1)核对了已完成区、待执行区和实际请求。
- **复用**　[RemainingProfiles.cs](maa-arknights-assistant/cli/RemainingProfiles.cs) 和 [ReviewText.cs](maa-arknights-assistant/cli/ReviewText.cs) 采用 CC0，依赖 AA#。独立的[一次性确认](maa-arknights-assistant/bridge/windows/RemainingReview.cs)和[批次核对](maa-arknights-assistant/cli/BatchSequence.cs)也可通过 `aa# examples --export` 取用。合并程序仍为 AGPL。
- **下一步**　让重新连接的助手分清「切换下一份配置」「还原初始配置」和「需要核对的中断」。

### 第 61 轮 · 看懂 MAA 重启期间的进度

- **问题**　旧 MAA 接受切换后仍会显示忙碌。重启间隙查状态又可能提示重新打开 AA#。队列都已完成时，玩家也不清楚还在等什么。
- **改进**　区分等待下一份配置、等待恢复本轮初始配置和停止待确认。显示截止时间。切换记录与实时状态分开。原进程确认重启后仍禁止新任务。其他进程忙碌或记录矛盾时要求核对。
- **验证**　[模拟 MAA 宿主](tests/windows/check_maa_host.py)复现了重启中误报忙碌，修复后完整与精简查询一致，停止阻止了下一项。[跨进程测试](tests/windows/check_hosted_flow.py)覆盖暂时离线、恢复初始配置、停止和不确定的提交。[边界测试](tests/native-diagnostics/RotationChecks.cs)核对精确到期、调换顺序及无关进程。
- **复用**　独立模块 [RunProgress.cs](maa-arknights-assistant/cli/RunProgress.cs) 的 `HasOpenStep` 与[示例](tests/standalone/Program.cs)采用 CC0。[HandoffReport.cs](maa-arknights-assistant/cli/HandoffReport.cs) 同为 CC0，依赖 AA#。MAA 桥接适配文件 [Profiles.cs](maa-arknights-assistant/bridge/windows/Profiles.cs) 与 [MaaGuiAdapter.cs](maa-arknights-assistant/bridge/windows/MaaGuiAdapter.cs) 及合并程序保留 AGPL。
- **下一步**　切换结束后保留可核对的结果，让后来连接的助手也能区分恢复失败和任务失败。

### 第 62 轮 · 队列完成和配置还原分开报告

- **问题**　最后一次重启落到错误配置时，助手容易把「需要核对」解释为刚刚执行的任务失败。
- **改进**　结束后按已保存的起始、结束配置和完整回执核对结果。恢复无法确认时明确提示不用重跑，提醒不再指向成功的回执。核对基于本次提交，不读取玩家后来切换的配置。
- **验证**　[重启故障测试](tests/windows/check_hosted_flow.py)模拟最后一次进入错误配置。1 / 1 队列仍完成，仅发核对配置的提醒，拒绝再次接续。[模拟 MAA 的 MCP 测试](tests/windows/check_maa_host.py)核对跨进程正常恢复。[记录测试](tests/native-diagnostics/RotationChecks.cs)覆盖客户端、设备和进程变化。
- **复用**　[HandoffReport.cs](maa-arknights-assistant/cli/HandoffReport.cs) 和[结果测试](tests/native-diagnostics/RotationChecks.cs)采用 CC0，依赖 AA# 的记录格式。独立的 [RunProgress.cs](maa-arknights-assistant/cli/RunProgress.cs) 只负责核对队列。原有事件适配和合并程序的授权保持不变。
- **下一步**　检查助手自带的操作说明，消除旧参数和重复提交示例，让刚接入的客户端也能完成预览、提交和重连核对。

### 第 63 轮 · 助手在 MCP 内查询当前工具用法

- **问题**　有的宿主只显示工具名，有的会截短参数说明。过去助手需要从长模板和命令行帮助里找用法，容易拿旧示例当成本版参数。
- **改进**　`maa_catalog` 无参列出工具，传完整工具名获取实装版本的定义。仅提供只读示例，启动和停止只指出参数来源。安装、预览和恢复指引移到技能说明前部，保留原来的 PowerShell 模板供缺少连接器时使用。
- **验证**　[独立客户端](tests/windows/check_cli_mcp.py)与 MCP `tools/list` 逐项核对 28 个定义，覆盖文本回复、结构化回复、未知名称和未启动 MAA 的场景。模板内容逐字未变，Windows PowerShell 5.1 与 PowerShell 7 解析通过。CRLF 版说明由 16,239 字节降至 14,426 字节。
- **复用**　[Mcp.cs](maa-arknights-assistant/cli/Mcp.cs)、[工具定义](maa-arknights-assistant/cli/McpTools.json)与[使用指南](maa-arknights-assistant/SKILL.md)可按 CC0 复用。工具查询依赖 AA# 客户端。本机调用仍受宿主策略和用户授权约束，合并程序保留 AGPL。
- **下一步**　参数写错时指出具体字段和允许的格式，避免重复试调用，也能在不执行目标工具的情况下核对参数。

### 第 64 轮 · 参数错误直接定位到字段

- **问题**　助手把编号、查询范围或配置名单填错时，经常只看到「操作失败」，无法判断请求是否已经发出。
- **改进**　参数格式错误在调用前返回 `submitted=false`、字段位置、违反的限制和可选值。错误仅包含工具定义里的名称和约束。`maa_stop` 也公布工作流编号格式，避免多带换行时才从任务层报错。
- **验证**　[独立测试](tests/standalone/Program.cs)核对重复字符串、缺字段、边界、整数溢出、空值和不修改原定义。[MCP 测试](tests/windows/check_cli_mcp.py)覆盖配置数组的位置、资源选项、停止编号和协议确认字段，不回显测试输入，未提交任务。
- **复用**　第 19 个独立模块 [ToolArguments.cs](maa-arknights-assistant/cli/ToolArguments.cs) 及[用例](tests/standalone/README.md)采用 CC0，依赖 .NET 基础库。只检查已支持的参数格式。合并程序及 MAA 适配层保留原有许可。
- **下一步**　让宿主在不联系 MAA 的情况下，把拟调用的参数与同一套工具定义对照。

### 第 65 轮 · 接入新宿主时可以只检查参数

- **问题**　客户端刚接入时，测试格式不应该真的触发安装、停止任务或提交一份日常。
- **改进**　`maa_catalog` 同时收到 `tool` 和 `arguments` 时只核对本版的 `inputSchema`。成功和失败都返回 `submitted=false`。不接触执行逻辑，不回显参数，不替代玩家确认或实际预览。
- **验证**　[独立客户端](tests/windows/check_cli_mcp.py)在未启动 MAA 的目录里检查七种模拟请求。九组格式错误与实际调用前的检查一致，没有工作流、请求文件或取消标记。安装后的[技能模板](tests/windows/check_skill_client.ps1)也覆盖此入口。
- **复用**　[Mcp.cs](maa-arknights-assistant/cli/Mcp.cs) 与 [McpTools.json](maa-arknights-assistant/cli/McpTools.json) 可按 CC0 复用。独立检查可直接使用 [ToolArguments.cs](maa-arknights-assistant/cli/ToolArguments.cs)。桥接和合并程序继续按 AGPL 分发。
- **下一步**　用隔离安装和用户授权的实际客户端反馈检查接续轮换与参数提示，优先解决仍需玩家手工解释的步骤。

### 第 66 轮 · 新安装使用 MAA 6.23.4，继续识别已有版本

- **问题**　上游发布新版后，隔离测试中的全新 6.23.3 进程在首次启动数秒后退出。未加载 AA# 的对照进程也在 7 秒后以退出码 1 结束。仅凭下载更新的日志无法判定退出原因。
- **改进**　新安装固定使用 [MAA v6.23.4](https://github.com/MaaAssistantArknights/MaaAssistantArknights/releases/tag/v6.23.4) 的官方完整包。保留原来登记的 v6.23.3 完整安装，读取时报告实际核对的版本。未改变玩家的更新源和已有配置。
- **验证**　核对 x64、ARM64 包的长度和 SHA-256。[安装测试](tests/windows/install-native/Fixture.cs)覆盖新旧版本、错误版本与摘要组合、组件改动和原配置保护。[官方 x64 WPF 测试](tests/windows/check_managed_startup.ps1)在新装和重启各检查一次资源，无重复下载。只运行界面和预览，未提交游戏任务。
- **复用**　[ProvisionMaa.cs](maa-arknights-assistant/cli/ProvisionMaa.cs)、[归属核对](maa-arknights-assistant/cli/ProvisionPrivateMaa.cs) 及[安装测试](tests/windows/install-native/Fixture.cs)采用 CC0，使用 AA# 的本地安装逻辑。未把官方程序或资源装入 CC0 示例包。
- **下一步**　支持 MAA 自己完成的已知版本更新，仍要保护混装、缺件和用户改动的文件。

### 第 67 轮 · MAA 自行升级后仍能识别原来的安装

- **问题**　MAA 自行更新会改变原安装清单里的组件摘要。验证只认首次安装内容，会将正常更新误报成目录被占用。
- **改进**　对原本由 AA# 登记的 v6.23.3 核对两个官方版本的整组程序文件、启动配置和必要任务表。只有匹配时才识别为 v6.23.4。原登记不变，卸载仅在内存中叠加更新清单，保留个人文件与后来改动的资源。
- **验证**　离线核对四份官方完整 ZIP。x64 和 ARM64 均有 7 个程序文件和 39 个资源文件变动。用 x64 实际文件在临时目录[模拟升级和卸载](tests/windows/install-native/UpgradeChecks.cs)。分别验证完整更新、混装、缺件、改动启动配置、原始记录不变和个人数据保留。
- **复用**　[比较工具](tools/check_maa_packages.py)、[版本摘要表](maa-arknights-assistant/cli/MaaUpgrade.json)、[归属核对](maa-arknights-assistant/cli/ProvisionPrivateMaa.cs)和测试采用 CC0。工具仅依赖 Python 标准库，输入为本地完整包和仓库中的版本声明。摘要不含上游文件内容。
- **下一步**　用实际增量包检查升级后的桌面、MCP 接入和旧版重新安装路径。

### 第 68 轮 · 在回退前检查旧版能否继续接入 MAA

- **问题**　只装过旧版 AA#，升级后才首次安装 MAA，磁盘上可能没有旧桥接。若 MAA 后来自己更新，旧版也可能不再识别它。前者实测只返回笼统的操作失败，后者存在回退后失去连接的风险。
- **改进**　`aa# self-update --check-rollback` 和 `maa_self_update {"view":"rollback"}` 共用本机只读检查。区分 MAA 版本不兼容、缺少旧组件、文件变动、安装中和宿主运行中。执行留在用户的 `aa# self-update --rollback`，在安装锁内再次核对。保持现有 MAA 和个人配置。
- **验证**　[安装测试](tests/windows/install-native/UpgradeChecks.cs)覆盖检查后替换文件等情况。[双版本测试](tests/windows/check_skill_upgrade.py)用两个单文件构建交叉核对 CLI 与 MCP 结果、验证模型不能回退，并在未安装 MAA 的临时目录中成功完成两次本地回退。三份隔离安装分别识别出 v6.23.3 缺件及 v6.23.4 新装、原生更新的兼容性问题。
- **复用**　[回退检查](maa-arknights-assistant/cli/InstallationUpdates.cs)、[版本解析](maa-arknights-assistant/cli/InstallationUpgrade.cs)和相关测试采用 CC0，依赖 AA# 安装记录。未分发 MAA 字节。
- **下一步**　处理原生更新后首次打开更新说明导致的宿主提前退出，复核自动重启和本机 MCP。

### 第 69 轮 · 更新说明保留原文，启动时只用缓存头像

- **问题**　隔离安装中的 6.23.3 在发现新版后、6.23.4 在首次展示更新说明时均出现过进程提前退出。对照测试中，关闭首次展示或仅移除测试说明中的头像请求触发条件后可以持续运行。尚未确定系统层的退出原因。
- **改进**　保留原生版本窗口、作者链接和显示偏好。仅在已核对的两个版本启动时，借用 MAA 的去重集合，临时占用说明里对应的头像请求键。保留已有下载，检查结束或原生窗口读取内容后释放新占用的键。异常启动另有超时释放。
- **验证**　[真实 x64 更新流程](tests/windows/check_maa_ota.ps1)从 preview.9 的测试安装升级 AA#，由 6.23.3 下载增量包并重载游戏资源，正常退出再打开。MAA 自行更新至 6.23.4 并重启。比对全部 46 个更新文件，说明原文与头像缓存保持不变。原生公告和版本窗口仍可见，MCP 自检通过，未提交游戏任务。
- **复用**　[KeyReservation.cs](maa-arknights-assistant/bridge/windows/KeyReservation.cs) 使用 CC0，单独处理共享集合的临时占用，不需要 MAA、WPF 或网络。[独立示例](tests/standalone/Program.cs)检查重复、并发、异常与多次释放。使用 MAA 内部状态的 [StartupUpdates.cs](maa-arknights-assistant/bridge/windows/StartupUpdates.cs) 仍按 AGPL 分发。
- **下一步**　核对程序版本更新后首次启动、更新记录和用户看到的状态能否互相印证。未来 MAA 版本需要重新核对文件与启动行为。

### 第 70 轮 · 切换配置前看清哪些更新在等重启

- **问题**　游戏资源可立即重新加载，程序更新需要重启。旧版只看日志容易把下载完成和更新生效混在一起，恰好切换配置时还可能遇到程序重启。
- **改进**　AA# 页、`aa# updates` 和 `maa_updates` 显示正在运行的程序版本和待更新目标。只在涉及切换的轮换预览里提示重启风险。提交前若待更新状态或版本发生变化，旧预览失效，原任务和授权保持不变。
- **验证**　[诊断测试](tests/native-diagnostics/ResourceChecks.cs)覆盖缺件、空文件、异常名称、后续版本和隐私字段。[预览测试](tests/windows/check_plan.py)检查新增、改变、移除更新及旧请求失效。[真实更新测试](tests/windows/check_maa_ota.ps1)分别在下载完成与 MAA 自动重启后核对状态。
- **复用**　[版本核对与展示](maa-arknights-assistant/cli/DiagnosticsUpdates.cs)和[轮换预览](maa-arknights-assistant/cli/PlanPreview.cs)采用 CC0，依赖 AA# 的 JSON 与路径工具。[读取 MAA 配置](maa-arknights-assistant/bridge/windows/ResourceUpdates.cs)仍按 AGPL 分发。
- **下一步**　结合实际助手部署和双号日常反馈，核对接续、重启提示与跨版本的使用体验。切换后的队列执行结果仍须单独确认。

### 第 71 轮 · MAA 关闭后也能查下一次启动的版本

- **问题**　退出 MAA 会保留待安装的程序包。此时只核对现有程序，容易误以为可以退回尚不支持下一版本的 AA#。
- **改进**　`aa# updates` 及 `maa_inventory` 可查看已安装版本和保存的待更新记录。只解析登记目录中的更新名称和包名，主文件缺失时核对备用文件。回退检查和实际切换都核对当前版本与待更新目标，不返回本地包名和配置原文。
- **验证**　[安装测试](tests/windows/install-native/UpgradeChecks.cs)覆盖有效目标、缺件、主配置和备用配置优先级、重复字段、隐私数据和兼容版本。[真实升级测试](tests/windows/check_maa_ota.ps1)在 MAA 已退出、更新尚未生效时分别查询 CLI、MCP 和回退条件，核对程序保持关闭。
- **复用**　[安装位置与版本记录](maa-arknights-assistant/cli/ProvisionLocations.cs)、[回退检查](maa-arknights-assistant/cli/InstallationUpdates.cs)和两份测试均采用 CC0，仍需 AA# 对应的安装逻辑。读取本机记录不会把外部配置及上游资源纳入源码示例。
- **下一步**　等待真实助手的双号日常验收。优先核对计划与最终回执一致、原配置恢复和跨版本接续。

### 第 72 轮 · 程序升级后自动补回较新的游戏资源

- **问题**　实测 MAA 6.23.3 已加载 12 月 13 日的游戏资源，升级到 6.23.4 后程序包覆盖成 12 月 9 日的版本。升级后的首次启动走版本说明分支，常规资源检查要等下次启动或定时检查。
- **改进**　启动检查、自动下载都开启时，AA# 等首次启动处理完毕且宿主空闲，调用一次 MAA 原生资源检查。遇到已有检查、待处理更新或已加载新资源就让原流程继续。AA# 页、CLI 和 MCP 都能区分检查、下载和加载。
- **验证**　[真实升级测试](tests/windows/check_maa_ota.ps1)核对官方增量包 46 个文件。升级后检查一次、下载一次，内存及磁盘都恢复为 [12 月 13 日 14:41:35 UTC 的资源](https://github.com/MaaAssistantArknights/MaaResource/commit/e4b068b0c87e0d34a1a8aaa2543ff6e4e6a793d0)。另用空白配置验证关闭检查、关闭自动下载及隐藏版本说明。[离线测试](tests/native-diagnostics/ResourceChecks.cs)覆盖等待空闲、提前完成、手动检查和未知资源时间。
- **复用**　[ResourceWatch.cs](maa-arknights-assistant/bridge/windows/ResourceWatch.cs)可按 CC0 独立提取。[示例](tests/standalone/Program.cs)演示一次检查如何交接给延迟下载。[MAA 启动判断与资源调用](maa-arknights-assistant/bridge/windows/ResourceUpdates.cs)及其[接入点](maa-arknights-assistant/bridge/windows/StartupUpdates.cs)沿用 AGPL。
- **下一步**　继续核对真实助手使用时更新、配置切换和任务回执的先后顺序。新版 MAA 若调整升级路径，需要重新确认是否已自行补查资源。

## preview.9 · 游戏资源自动更新

- 用 AA# 的启动钩子在主窗口加载前接入 MAA。保持原更新源和自动下载开关。复用 MAA 的启动检查、定时检查和资源更新入口。检测到新资源后，在没有 CDK 的情况下也能完成更新。
- MAA 正在下载或有游戏任务时让原任务先完成。下载失败后延迟再试，只有 MAA 已加载的资源时间向前推进才报告成功。
- AA# 标签页和 `maa_updates` 显示同一份状态。关掉聊天窗口也能完成更新。

### 本轮验收

| 场景 | 验证结果 |
| --- | --- |
| Windows x64，MAA 6.23.3，GitHub 无凭据 | 从 #1202 更新并加载到 #1209，重新启动没有重复下载。 |
| Mirror 酱未填 CDK | 启动时没有创建 CDK 警告框。原生程序检查和资源检查各执行一次，配置里的更新源没有改变。 |
| 自动下载关闭 | 检测到可用资源后仍保留旧版本，没有下载。 |
| 正在执行任务、网络故障、有效凭据、重复通知 | 用离线测试验证让行、重试、更新源和去重。未使用真实付费 CDK。 |

复测方法见 [Windows 构建及测试](BUILDING.md)。ARM64 尚未做真机运行测试。

## 接下来的验证顺序

1. **安装可靠性**。分别测试全新安装、原地升级、断网恢复和宿主中断。先用本机安装回执恢复现场，避免重复下载或覆盖正在工作的 MAA。
2. **定时任务**。复查唤醒、跨天、配置切换和队列交接，保证任务只执行一次。区分参数模拟、Windows 登记和真实睡眠唤醒。
3. **版本兼容**。上游 MAA 变更后，先检查界面绑定和更新流程，再放开新的支持版本。任何一个可选功能失效时，其他任务和原生 MAA 仍可用。
4. **模型接入**。使用不同桌面助手复测同一句安装提示，记录具体失败阶段和可恢复动作。保持工具结果简短，不向模型暴露凭据或要求它自行管理模拟器。

每一项以能复现问题的测试开头，以修复前后结果和未验证范围收尾。未经实机验证的环境在发布说明中单列。
