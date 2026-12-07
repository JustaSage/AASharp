# AA#

AA# 让玩家直接对 AI 说“清一下日常”“所有账号都清一下日常”或“以后基建换班心情调到 35%”。任务由玩家正在看的 MAA 桌面版执行，可以从 GUI 查看进度或手动停止。Agent 不会再开一个 MaaCore。

**当前是预览版，适配 MAA v6.23.3。** 这是独立的社区项目。真实账号轮换仍需在模拟器上验证。建议先查设置、预览计划，再试单号。

AA 取自 MaaArknightsAssistant，`#` 的灵感来自 LeagueSharp（L#）。AA# 的独立原创代码和文档采用 [CC0-1.0](LICENSE)。桌面桥接、上游材料和第三方组件的许可见[按文件划分的许可说明](maa-arknights-assistant/references/licensing.md)。

## 快速开始

**让 AI 代装** · [安装指南](https://init.aasharp.io)。复制下面这一行给能操作本机的 AI 即可。

```text
请按 https://init.aasharp.io 帮我装好 AA#，自动检查并补齐 MAA、模拟器和明日方舟，只在确实需要我时再问，最后验证能用，不刷关、不消耗理智。
```

1. 手动安装当前主线请按[安装指南](INSTALL.md)获取完整 Skill，准备 Python 3.9 或更高版本，从同一份源码构建 Windows 桥接。如果需要早期预览版，可从[发布页](https://github.com/JustaSage/AASharp/releases)下载对应的 ZIP。
2. **Windows** 使用[官方 6.23.3](https://github.com/MaaAssistantArknights/MaaAssistantArknights/releases/tag/v6.23.3) 的 MAA.exe，待原任务完成后退出普通版，将 MAA.exe 拖到 `bridge/windows/Start-MAA.cmd` 上。启动钩子只对这次启动生效。
3. **macOS** 使用完整 Xcode，按[接入说明](maa-arknights-assistant/references/setup.md)把带桥接的应用构建到用户的 `Applications` 目录。按 Apple Silicon、macOS 14 及以上验证。它沿用原应用标识和偏好，试用前请备份原有配置。请勿同时打开两份 MAA。
4. 在 GUI 核对客户端、模拟器、连接地址和日常勾选。把 [SKILL.md](maa-arknights-assistant/SKILL.md) 所在目录交给支持 Agent Skills 的宿主，或用 `python3 scripts/mcp_config.py` 生成 MCP 接入配置。也可以让能运行本地脚本的 Agent 直接调用命令行。无需全局安装。纯云端聊天需要连接玩家电脑上的工具。
5. 先说“检查 MAA 连接，告诉我清日常会做什么，先别执行”。看到正确的设备和任务后再下达执行指令。

### 命令行

**Windows 单文件版**用 C# 实现全部 19 个 CLI 操作。只需复制 `aa#.exe`，无需另装 Python、.NET 运行时或复制脚本和 DLL。官方 MAA 和模拟器仍由玩家独立安装。账号识别使用系统自带的 Windows PowerShell 和 OCR，设备连接使用 MAA 选定的 ADB。

在仓库根目录用 .NET 10 SDK 构建 x64 版本。首次发布需要从 NuGet 还原对应的运行时包。

```powershell
dotnet publish ./maa-arknights-assistant/cli/AASharp.csproj -c Release -r win-x64 -o ./dist/win-x64
& './dist/win-x64/aa#.exe' --bundle-info
& './dist/win-x64/aa#.exe' catalog
& './dist/win-x64/aa#.exe' doctor
```

`--bundle-info` 离线检查内置桥接、识别脚本、手册与许可。`--launch` 连接或启动已登记的 MAA 并跳过本次自动执行。未登记时可先在当前终端设置 `$env:MAA_GUI_EXE` 为官方 `MAA.exe` 绝对路径。首次启动时会把内置桥接按 SHA-256 提取到用户缓存，使用前逐字节核对。单独复制的 EXE 随发布版本更新，替换 EXE 即可升级。源码安装器、macOS 命令行和 MCP 服务仍使用 Python。

安装后运行 `aa# catalog` 查看可用操作，或运行 `aa# doctor` 检查桌面版连接。直接从源码试用时，在仓库根目录运行 `./aa# catalog`（macOS）或 `.\aa#.cmd catalog`（Windows）。开启了 `EXTENDED_GLOB` 的 zsh 请给命令名加引号，例如 `'aa#' doctor`。

接入 AA# 的 MAA 窗口标题以 `MAA with AA#` 开头，Windows 托盘提示以 `with AA#` 结尾。

## 玩家可以怎么说

| 指令 | 执行方式 |
| --- | --- |
| 清一下日常 | 沿用 GUI 已勾选的任务及顺序，本轮跳过其他账号的切换目标。 |
| 所有账号都清一下日常 | 启动指定安卓模拟器，打开游戏，识别历史登录列表，在 GUI 录入可区分的账号，再逐号唤醒和执行。 |
| 按主号、小号各自的官方配置清日常 | Windows 用 `maa_profiles` 读取配置全名，`plan` / `start` 传 `{"scope":"profiles","profiles":["主号","小号"]}`。依次执行各自的唤醒和队列，无需扫描账号。 |
| 只把账号列表录进 MAA | 完整扫描后同步登录名，保留原配置，不开始日常。 |
| 这次刷 1-7 三次，不吃药不碎石 | 为该次作战设置参数，结束后还原临时改动。 |
| 以后换班心情调到 35% | 修改 GUI 的设置并回读。 |
| 看看刚才为什么失败 | 检查 GUI 状态、任务回执和日志，查本地手册。明确的本机连接故障可尝试重连，已消耗的任务不会自动重跑。 |
| MuMu 开了应用保活，能看到游戏画面吗？ | `maa_screenshot` 从空闲、已连接的 Windows MAA 取回当前游戏画面。账号列表识别也使用该引擎截图。要查实际选中的截图方式、游戏显示屏或触控状态，用 `maa_capture`。 |

全账号指当前设备和客户端的已保存登录记录。官服、B 服、繁中、韩服有切号路径。`scope=all` 使用当前 GUI 的同一套计划。Windows 可用 `scope=profiles` 按[各自的官方配置](maa-arknights-assistant/references/manual/03-accounts-daily.md#按官方-profile-轮换)执行。PlayCover 和 Windows 原生 PC 游戏不走安卓账号扫描。游戏版本、语言包、登录页变化可能影响识别。遇到验证码、重复掩码、账号列表不完整或失败回执时会停止。工具不会收集密码或验证码。

## 运行中的异常怎样通知 AI

保持本地 MCP 服务与宿主连接后，服务会观察现有 GUI 和新增的 MaaCore 回调。它可以报告游戏任务失败、工作流失败、需要人工处理、运行中桥接失联，以及肉鸽等任务长期没有可识别进展。默认 10 分钟无进展才提醒一次；有新进展时另发恢复事件。可在启动监视器或工作进程前设置 `MAA_STALL_SECONDS`（30～21600 秒）。截图耗时、一般心跳和重复的相同进度不会直接刷新计时。

支持旧版 MCP 日志通知的宿主默认接收 warning 及以上告警；设置 `logging/setLevel` 为 `info` 可同时接收恢复消息。宿主若不把日志交给模型，或使用请求级协议，通过 `maa_wait_event` 等待。传入前次 `next_cursor` 即可补读，按工作流过滤时使用 `maa_start` 返回的 `id` 和 `event_cursor`。告警携带类型、任务和建议查询的工具，不包含截图或原始日志。最近 512 条保存在本机桥接目录。

CLI 提交的工作流会在后台自行检测。只用 CLI 且要观察从 GUI 手动或定时启动的任务时，可另外常驻运行 `python scripts/maa_monitor.py`（在 Skill 目录下）。Windows 也可加 `--pid` 和当前桥接版 MAA 的进程号，使观察进程随该 GUI 一起退出。没有 MCP 客户端或其他宿主监听时，已记录的告警可稍后读取；监视器本身不会唤醒已关闭的 AI 聊天、停止游戏或重跑任务。

## Skill 和 MAA 的更新

首次安装的 Agent 会把选定的 `MAA.exe` 或桥接版 `.app` 登记到当前用户的 `MAA_SKILL_APP_PATH`。其他 Agent 复用该位置。若连接到另一份 MAA，任务不会发给它。

- **Skill 自动更新。** 按[安装指南](INSTALL.md)接入的宿主共用一份托管安装。MCP 启动时自检，Windows 托管 Skill 在用单文件命令预览新任务前运行 `python scripts/maa_skill_update.py auto`。更新器按 24 小时间隔检查本仓库 `main`，有新版就快进并更新已托管的单文件命令。独立运行 `aa#.exe` 不调用 Python 或自行拉取源码。网络不可用、本地修改或任务仍在运行时保留现有版本。离线查看状态用 `python scripts/maa_skill_update.py status`，需要立即检查才用 `update`。开发检出的源码和普通复制目录不会被自动改写。
- **MAA 本体和资源。** 每次 `maa_start` 提交前，脚本分别读取 MAA 已写入日志的更新结论，随任务返回 `updates.program` 和 `updates.resources`。同一工作流只查一次，本机缓存复用上次读取的位置。证据不足或过期时返回 `unknown`。普通任务不需要 AI 另开网页、反复看日志或调用 `maa_updates`。发现可用版本只报告，日志明确显示更新正在应用时暂不启动任务。这里不会自动升级 MAA 或资源。

已连接的 MCP 宿主会用新代码执行后续任务。若新版新增了 MCP 工具或改动了告警监视器，重新连接 MCP 即可加载。自动更新不重启 MAA。Windows 正在使用的桥接 DLL 若无法替换，会保留当前版本。macOS 若桥接源码改变，安装状态会标明需要重新构建应用。

## 文档与开发

- [双端接入和信任边界](maa-arknights-assistant/references/setup.md) · [任务参数与停止](maa-arknights-assistant/references/tasks.md) · [可检索的 MAA 手册](maa-arknights-assistant/references/manual/00-index.md) · [故障排查](maa-arknights-assistant/references/manual/05-troubleshooting.md)
- [Windows MuMu 12 保活实机回归记录](tests/windows/mumu-keepalive.md)
- 通过本地文件交换限时请求与结果，不监听网络端口。只授权可信的本地进程。不要共享桥接目录、截图、配置或原始日志。GUI 与 Agent 共享状态，模拟器操作串行进行。
- [Python 入口](maa-arknights-assistant/scripts/maa_agent.py) · [MCP 服务](maa-arknights-assistant/scripts/mcp_server.py) · [WPF 钩子](maa-arknights-assistant/bridge/windows/StartupHook.cs) · [Swift 桥接](maa-arknights-assistant/bridge/macos/MaaGUIBridge.swift)
- 基础测试使用 `python3 -B -m unittest discover -s tests -v`。Mac 可设置 `MAA_TEST_VISION=1` 检查合成画面的离线 OCR。执行 `MAA_MAC_INTEGRATION=1 python3 tests/test_macos_bridge.py` 会下载固定版本的源码与运行库、构建隔离的 GUI 模型，使用模拟设备回调。Windows 的 .NET 测试步骤见[可选的 GitHub Actions 示例](tests/check.yml.example)。当前仓库未启用自动工作流。
- Windows 与 macOS 适配的是两套不同的官方 GUI。普通版启动后不能直接附加本项目。上游升级后需要重新核对接口并构建。
- 复用文件请查看[许可范围](maa-arknights-assistant/references/licensing.md)。构建所用的 MAA 版本、源码和第三方依赖列在[版本和源码](maa-arknights-assistant/references/setup.md#版本和源码)。
