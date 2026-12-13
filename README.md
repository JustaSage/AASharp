# AA#

用一句话安排《明日方舟》日常。AI 助手通过本机 MCP 把任务交给 MAA。提交成功后可以关闭聊天，让 MAA 和模拟器继续运行。你可以随时在 MAA 的「AA#」页查看进度或停止任务。

[官网](https://aasharp.io/) · [Windows 安装包与校验值](https://github.com/JustaSage/AASharp/releases/tag/v0.3.0-preview.9) · [安装指南](https://init.aasharp.io) · [常见问题](https://aasharp.io/#faq)

## 快速安装

当前仅支持 Windows。**0.3.0-preview.9** 提供 x64 和 ARM64 安装包，适配官方 MAA v6.23.3。使用支持本机工具的助手时，把下面这句话发给它。豆包桌面版请选择「工作任务 → 本地电脑」。

> 请按照 `https://init.aasharp.io` 的说明安装 AA#

也可以直接在 **Windows PowerShell 5.1 或 PowerShell 7** 粘贴以下命令。使用当前用户权限，脚本会选架构、校验安装包，再交给 AA# 准备和验证环境。首次可能需要几分钟。

```powershell
& ([scriptblock]::Create((Invoke-RestMethod 'https://init.aasharp.io/install.ps1')))
```

[查看脚本](https://init.aasharp.io/install.ps1) · [安装进度与返回结果](INSTALL.md)。仅安装并打开 MAA 可在末尾加 `-InstallOnly`，只下载校验可加 `-Check`。升级也可使用同一条命令。遇到登录或授权请按提示处理。

手动安装可选 [Intel / AMD x64](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.9/AASharp-Setup-win-x64.exe) 或 [Windows ARM64](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.9/AASharp-Setup-win-arm64.exe)。按[校验文件](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.9/SHA256SUMS.txt)核对 SHA-256 后双击安装。安装界面支持中文和英文。按提示下载所需依赖（MAA），等待 MAA 打开。运行时和桥接已打包，安装时请跳过开发工具检查和源码构建。

开发版 preview.10 全新安装使用 [MAA v6.23.4](https://github.com/MaaAssistantArknights/MaaAssistantArknights/releases/tag/v6.23.4)。安装窗口会显示下载量、百分比和本次续传用到的内容。点 **暂停下载** 可以稍后再打开 AA# [继续安装](maa-arknights-assistant/references/setup.md#依赖下载中断)。手边有窗口所列的官方完整包时，选 **选择本地 ZIP** 即可。

由 AA# 安装的 MAA 从 6.23.3 自行更新到 6.23.4 时，开发版会[核对新版本](maa-arknights-assistant/references/setup.md#升级与回退)，保留已有配置。若已开启「启动时检查更新」和「自动下载更新包」，升级后首次启动会在空闲时补查游戏资源。程序包里的资源较旧时，无需再重启一次就能更新。

想知道更新是否已经生效，可以运行 `aa# updates`。如果 MAA 已排队等待重启，开发版会分别显示当前版本和目标版本。MAA 关闭时也能查看已安装版本和待更新记录。切换配置可能触发重启，轮换预览也会提醒你。

1. 安装器会为已检测到的豆包桌面版添加 AA# 技能，保留自定义说明。支持原生 MCP 的助手也可以从 MAA「设置」右边的「AA#」页复制接入配置，导入后重连。
2. 让助手准备环境，或自己点击「准备环境」。AA# 连接模拟器并核对截图和触控。处理协议后会完成首次向导，回到「一键长草」。
3. AA# 会尝试唤醒当前或唯一的已保存账号。不能确定账号时按提示选择。遇到身份验证请在游戏内完成，再继续准备。助手会核对游戏主页，安装期间不刷关。

**首次使用协议**可在 MAA「使用指引」里查看。助手询问时，你可以在聊天中明确授权它本次代为接受，或自己在 MAA 里处理。

**已有 MAA 的用户**可以继续使用原来的模拟器和游戏登录记录。AA# 不改动或导入原有 MAA 的配置、账号方案和定时任务。请避免两份 MAA 同时操作同一个模拟器。

## 打开 MAA 和定时执行

开始菜单的 **AA#** 和 `%LOCALAPPDATA%\Programs\AASharp\MAA\MAA.exe` 都能打开带第五个标签页的 MAA。直接打开 MAA 会遵循其「启动后自动运行」设置。通过 AA# 打开会跳过这次自动运行。MCP 开关重启后仍然生效。

- **定时**。MAA 在托盘时继续工作。完全退出后，要在 MAA 中启用「定时唤醒」才能让 Windows 尝试提前 5 分钟打开它。用户需要保持登录。电源策略和硬件也会影响唤醒。用 `aa# schedule` 或 `maa_schedule` 检查下一次时间、配置冲突和 Windows 登记。[查看细节](maa-arknights-assistant/references/manual/06-schedule.md)
- **定时结果**。开发版 preview.10 可在「AA# → MAA 定时执行 → 过去 24 小时」或 `aa# schedule --recent` 查看哪些定时队列启动过、哪些回报完成、哪些需要核对。即使 MAA 已退出，也能从终端查看保存的记录。[如何核对](maa-arknights-assistant/references/manual/06-schedule.md#过去-24-小时)
- **公告**。勾选「不再显示」后，更新公告也不会在启动时弹出。需要查看或恢复自动显示时，打开 AA# 页。此设置不影响用户协议。
- **版本说明**。开发版在 MAA 6.23.3 和 6.23.4 启动时只使用缓存中的作者头像。更新说明和作者链接仍由 MAA 展示，未缓存的头像使用占位图。是否显示版本说明沿用 MAA 设置。
- **游戏资源**。开启 MAA「自动下载更新包」后，启动检查或定时检查发现新资源，AA# 会在空闲时调用 MAA 完成更新。无 CDK 也能使用 MAA 内置的 GitHub 下载。已有的有效 Mirror 酱配置继续生效。未填 CDK 时，启动提醒显示在 AA# 页，无需点确认。可用 `aa# updates` 查看更新进度和重试时间。MAA 程序更新设置保持原样。

[查看项目改进计划和验证范围](ROADMAP.md)

## 玩家可以怎么说

| 指令 | 执行方式 |
| --- | --- |
| 下次定时是几点？退出 MAA 还能启动吗？ | 只读检查原生定时和 Windows 唤醒任务，不新增计划。 |
| 先看看今天会跑哪些任务，别开始 | 预览任务清单和资源设置，不启动作战。 |
| 清一下日常 | 按当前配置的勾选顺序执行，本轮不切号。 |
| 按「主号」「小号」两份配置依次清日常 | 依次加载两份官方 Profile，各自唤醒成功后执行该号的任务。 |
| 所有账号都清一下日常 | 识别当前安卓客户端的历史登录列表，逐号执行同一套任务。 |
| 这次刷 1-7 三次，不吃药不碎石 | 临时设置关卡、次数和补给限制，结束后恢复设置。 |
| 以后基建换班心情调到 35% | 修改当前配置并回读结果，不启动日常。 |
| MuMu 开着应用保活，帮我检查截图和触控 | 从空闲、已连接的 MAA 通过 MaaCore 读取画面，分别检查游戏显示屏、截图方式和触控状态。 |
| 看看刚才为什么失败，先别重试 | 核对任务回执、状态和日志，不自动重跑。 |

### 多账号怎么选

- **每个账号各用一份配置**。在 MAA 里为每个账号建立一份 [官方 Profile](maa-arknights-assistant/references/manual/03-accounts-daily.md#按官方-profile-轮换)，固定设备连接，勾选「开始唤醒」，开启账号切换并填写能唯一匹配的登录名。告诉助手配置全名和执行顺序即可，无需扫描登录列表。切换时 MAA 会重启并接续任务。全部完成后恢复起始配置，游戏仍停在最后一个账号。
- **所有账号共用一套任务**。Windows 会按实际名单逐号唤醒，执行已勾选的作战、基建、公招、商店、领奖，跳过集成战略和仓库识别。也可只运行其中一项。官服、B 服、繁中和韩服支持这条切号路径。无法区分的历史登录名、缺失的记录或未核实的切号结果会阻止后续执行。Windows 原生游戏客户端不使用这条路径。

Windows x64 已在开启应用保活的 MuMu 上，由豆包发起全账号日常，实测两个官服账号依次唤醒、作战、公招检查、信用和领奖。保护仓库时会跳过可能消耗库存交付订单的基建。官方 Profile 轮换已通过模拟宿主测试。建议先预览计划。遇到登录验证，请本人处理并核对上次任务结果。

开发版 preview.10 可从「AA# → 运行预览」或 `aa# plan --profiles` 检查所有官方配置。加上 `--protect` 比较保护仓库后的任务变化。助手用 `maa_plan` 获取同一份[逐项预览](maa-arknights-assistant/references/tasks.md#运行预览)。预览不扫描账号、不保存设置，也不会启动任务。在「MAA 定时执行」点[未来 24 小时](maa-arknights-assistant/references/manual/06-schedule.md#未来-24-小时)，可核对各时段的队列、消耗和配置冲突。遇到[本地时钟回拨或跳时](maa-arknights-assistant/references/manual/06-schedule.md#调时或唤醒后怎样看下一次)，页面会提示哪次开始或切换配置可能被跳过。

**定时会赶上游戏刷新吗？** 「未来 24 小时」同时列出本机时间和预计执行服的游戏日。若开始时间可能碰上[游戏闪断](maa-arknights-assistant/references/manual/06-schedule.md#定时遇到游戏刷新)，页面会给出本机时间建议。AA# 不会替你改定时。

**再跑一次，会不会重复？** 预览官方配置时，AA# 会逐份检查[游戏刷新后完成过的同类任务](maa-arknights-assistant/references/tasks.md#今天有同类任务吗)，标明 AA# 和 MAA 定时各自的回执。不同服分别换日，昨晚完成的任务在凌晨仍能看到。确认前若有配置换日，请按新回执重新预览。已经启动的任务会继续。配置可能换过账号，作战也可能换了关卡，是否继续由你决定。

想从桌面跑两份配置，进入「AA# → 运行预览 → [按顺序选配置](maa-arknights-assistant/references/tasks.md#按顺序选配置)」。先勾「晚班」再勾「早班」，上方就会显示「晚班 → 早班」。勾选[保护仓库](maa-arknights-assistant/references/tasks.md#保护仓库)，点「查看预览」，核对账号范围、任务和理智消耗，再确认运行。也可直接选择当前账号或全部已登录账号。**MAA 主页与定时任务仍用原设置。**

开发版助手[按确认过的计划启动](maa-arknights-assistant/references/tasks.md#按确认过的计划启动)。例如预览写着最多 1 次，开始前有人改成了 30 次，AA# 会停下来请你重新确认。助手重复发送同一份请求也不会再排一次队。若预览期间 MAA 已经跑过另一轮任务，即便设置没变、现在又空闲了，也会提示先核对结果。

## 任务进度与停止

开发版 preview.10 可用 `aa# desktop-status` 查看[安装进度](maa-arknights-assistant/references/native-mcp.md#查看安装进度)。模型调用 `maa_desktop_status` 时可通过 `readiness` 区分等待准备、需要操作、宿主已打开和上次验收通过。

开发版 preview.10 的「AA# → 停止任务」只取消页面显示的那一轮。对助手说「只停刚才这一轮」时，助手也可以[按编号取消](maa-arknights-assistant/references/tasks.md#只停止指定的一轮)。若该轮已结束，不会误停后来启动的任务。手动 `aa# stop` 仍会请求停止当前任务，可能包括 MAA 自己启动的队列。关闭聊天或断开 MCP 不会停止已提交的任务。若 MAA 意外退出，请重新打开 AA# 并查看上次执行结果，避免重复提交。

开发版 preview.10 用 `aa# status --brief` 看一眼完成数量。AA# 页的「当前任务」和 `aa# status` 按账号或配置显示结果。例如「早班 · 已完成 · 唤醒、领奖、作战」「晚班 · 尚未开始」。助手也可用[精简查询](maa-arknights-assistant/references/native-mcp.md#只查任务进度)读取逐项进度。[完成清单](maa-arknights-assistant/references/tasks.md#查看各账号的完成清单)来自 MAA 回执，之后改动勾选项不会改写记录。跨零点时会标明哪天提交、每个账号哪天收到完成回执。仅凭「作战已完成」无法知道刷了几次或消耗了多少理智。

**今天跑过哪些任务？** 展开「AA# → 当前任务 → [今日回执](maa-arknights-assistant/references/tasks.md#今天跑过哪些任务)」，或用 `aa# status --today`。上午跑完「早班」，晚上接着跑「晚班」，两轮都能看到。面板打开时会随完成进度和本地日期自动刷新。

**游戏刷新后跑过什么？** 点「今日回执 → 按游戏日看」，或用 [`aa# status --game-day`](maa-arknights-assistant/references/tasks.md#游戏刷新后完成了什么) 合看 AA# 和 MAA 定时。凌晨 00:10 仍能查到前一晚的队列，服务器时间 04:00 起算新一天。离线可指定参考服，例如 `aa# status --game-day Official`。只按完成时间筛选，可能包含其他服。

**昨晚到现在呢？** 在回执里点「[合看近 24 小时](maa-arknights-assistant/references/tasks.md#合看近-24-小时)」，或用 `aa# status --recent`。昨晚 AA# 领奖、凌晨 MAA 定时作战，会按各自的完成时间列出。配置名和账号序号只用于核对。要看定时是否跳过或中断，另查 `aa# schedule --recent`。

看到「结果待核对」时，先按[中断提示](maa-arknights-assistant/references/tasks.md#中断后该核对哪一步)检查。切号未确认时，先看游戏里登录的是谁。切号已确认但作战结果未知时，再看 MAA 日志和实际消耗。

两份配置之间中断时，点「预览剩余配置」或运行 `aa# plan --remaining`。如果中断期间 MAA 定时跑过同名配置，预览会标出记录中已完成的同类任务，同时提示下一次可能切换配置或启动的时刻。无需额外资源授权时，核对后可直接继续。也可以让助手[只继续剩余配置](maa-arknights-assistant/references/tasks.md#中断后只继续剩余配置)。

**两个号都跑完了吗？** 早班已完成，晚班接续后也完成，AA# 页会显示整次轮换完成 2 / 2 份，本次接续完成 1 / 1 份。终端用 `aa# status --brief` 看 `Rotation` 和 `This run`，用 `aa# status` 按最初的顺序核对两份配置各自的任务和完成时间。接续记录不全时，只报告本轮结果。

**为什么显示已完成，还在等 MAA？** 切换配置时 MAA 会重启。最后一份队列完成后，AA# 还会尝试恢复本轮开始时的配置。看到[等待恢复](maa-arknights-assistant/references/tasks.md#切换配置时-maa-暂时离线)时稍后再查即可，无需重跑队列。

支持本机 MCP 的助手可以通过 `maa_status` 查询进度，通过 `maa_wait_event` 补读告警。默认连续 10 分钟没有可识别进展时提醒一次，提醒不会自动停止任务。最近 512 条事件保存在本机。能否主动显示通知取决于助手的 MCP 支持。详见[任务参数与停止](maa-arknights-assistant/references/tasks.md)和[故障排查](maa-arknights-assistant/references/manual/05-troubleshooting.md)。

## 升级与卸载

等任务结束，退出旧版后运行新版安装包。升级后从「AA#」页重新复制接入配置，替换原有的 `maa-gui` 条目并重连。旧版托管命令需迁移时，在核对安装包后运行 `& './AASharp-Setup-win-x64.exe' install --migrate`，ARM64 用户替换对应文件名。迁移只接管经核验的命令入口。手动导入和替换旧版 MCP 的步骤见[原生 MCP 接入说明](maa-arknights-assistant/references/native-mcp.md)。

开发版 preview.10 会先检查安装包。重复打开同一个包时可以直接打开 AA#。安装包更旧或同一版本的文件不同，现有安装都会保留，无需退出 MAA。

升级时，安装器会同步已登记宿主的官方 `SKILL.md`。手动修改过的说明和同目录的其他文件都保留。你删除的已登记说明不会重新安装。详见[升级与回退](maa-arknights-assistant/references/setup.md#升级与回退)。

想退回上一版时，先运行 `aa# self-update --check-rollback`。开发版会检查上一版程序、MAA 兼容性和本机组件。也能让助手帮你检查，实际回退由你在本机执行。

| Windows 目录 | 用途 |
| --- | --- |
| `%LOCALAPPDATA%\Programs\AASharp\MAA` | MAA 程序和配置 |
| `%LOCALAPPDATA%\AASharp\state` | 桥接、任务记录和设备绑定 |
| `%LOCALAPPDATA%\Programs\AASharp\backups` | 卸载时保留的个人配置、任务记录和已修改文件，重装不会自动导入 |

从 Windows「已安装的应用」卸载 AA#，卸载程序只清理确认由 AA# 安装的文件。原有 MAA、模拟器和游戏都会保留。

## 命令行与开发

直接运行 `aa#` 打开带 AA# 页的 MAA，`aa# plan` 预览任务，`aa# status` 查看进度，`aa# stop` 请求停止。默认显示英文摘要，脚本可加 `--json`。AI 助手通过 [MCP](maa-arknights-assistant/references/native-mcp.md) 调用功能，模拟器管理和任务执行由 AA# 负责。

开发版 preview.10 支持让助手用 `maa_catalog` 查询本版工具参数。接入新客户端时，还能[只检查参数格式](maa-arknights-assistant/references/native-mcp.md#只检查参数格式)，无需启动 MAA 或试跑日常。

开发版可用 `aa# help status` 查看进度和历史查询，用 `aa# help plan` 查多配置预览示例。这些帮助在 MAA 关闭时也能看。脚本可用 `aa# --version --json` 获取当前程序版本，或用 `aa# status --help --json` 查看对应的 MCP 工具定义。

**开发版 preview.10** 如果助手说找不到工具，在 MAA 的「AA#」页点 **检查连接**。本机连通后点 **复制验证提示**，把那句话发给助手。两分钟内对照助手回复与窗口上的标记，就能判断读到的是不是这次的状态。也可以用 `aa# mcp --check` 只检查本机。两种方式都不会启动日常。[接入自检说明](maa-arknights-assistant/references/native-mcp.md#接入自检)

Windows 安装包内含 C# CLI、MCP、MAA 内嵌页面、任务执行模块和识别资源。MAA 就绪后启动器退出。MCP 通过标准输入输出接入，客户端通过本机命名管道与 MAA 宿主通信，部分桥接操作使用本机文件。不监听网络端口。请勿共享桥接目录、截图、配置或原始日志。

- [安装与验收](INSTALL.md) · [环境要求](maa-arknights-assistant/references/environment.md) · [MAA 手册](maa-arknights-assistant/references/manual/00-index.md) · [MuMu 保活回归记录](tests/windows/mumu-keepalive.md)
- [Windows 入口](maa-arknights-assistant/cli/Program.cs) · [原生 MCP](maa-arknights-assistant/cli/Mcp.cs) · [MAA 宿主](maa-arknights-assistant/bridge/windows/MaaHost.cs)
- [开发者构建、测试与历史版本维护](BUILDING.md)

## 关于

AA 取自 MaaArknightsAssistant，`#` 的灵感来自 LeagueSharp（L#）。AA# 是独立社区项目，与 MAA 及《明日方舟》官方无隶属关系。

## 许可与复用

**开发版 preview.10** 内置 20 个独立 C# 模块，包括[共享集合的临时占用与释放](maa-arknights-assistant/bridge/windows/KeyReservation.cs)、[不回显输入的 JSON 参数检查](maa-arknights-assistant/cli/ToolArguments.cs)、[分批任务接续核对](maa-arknights-assistant/cli/BatchSequence.cs)、[固定时区的每日刷新](maa-arknights-assistant/cli/ServiceDay.cs)、[MCP 进度通知](maa-arknights-assistant/cli/McpProgress.cs)、[大文件断点续传与整包校验](maa-arknights-assistant/cli/VerifiedTransfer.cs)、[只显示最新查询结果](maa-arknights-assistant/cli/LatestSnapshot.cs)、[按勾选顺序编号](maa-arknights-assistant/cli/SelectionOrder.cs)、[按本地日期合并回执](maa-arknights-assistant/cli/ReceiptBook.cs)、跨日时间核对、定时冲突推演、资源检查、中断接续、JSON-RPC 通信与源码打包。用 `aa# examples` 看清单，用 `aa# examples --export` 将源码、测试和许可保存到当前目录。也可以指定新文件名。

已有示例包时，可以和本机 AA# 内嵌的示例逐字节比对。核对无需 SDK，不解压也不执行文件。不同版本或重新打包的 ZIP 可能不同。此操作只核对内容，不能证明下载来源。

```powershell
aa# examples --export .\AA-examples.zip
aa# examples --verify .\AA-examples.zip
```

导出无需联网或安装开发工具，不会启动 MAA 或读取玩家数据。解压后按[示例说明](tests/standalone/README.md)运行。仍在使用 preview.9 时，可从本仓库 `main` 分支使用[源码导出工具](BUILDING.md)取得示例。

AA# 权利人将可单独授权的原创代码、文档、脚本、测试和资源按 [CC0-1.0](LICENSE) 提供。查看[逐文件清单](REUSE.toml)或直接运行[独立源码示例](tests/standalone/README.md)。标有 `CC0-1.0 OR AGPL-3.0-only` 的文件可任选其一，既有授权继续有效。

**Windows 安装包、单文件 CLI 和桥接 DLL 整体按 AGPL-3.0-only 分发。** 账号任务表、MAA 适配层、第三方声明和官网品牌图形的范围见[许可说明](maa-arknights-assistant/references/licensing.md)与[审计记录](docs/licensing-audit.md)。可按[版本与源码](maa-arknights-assistant/references/setup.md#版本和源码)查找所装版本的完整源码。
