# AA#

AA# 让玩家直接对 AI 说“清一下日常”“所有账号都清一下日常”或“以后基建换班心情调到 35%”。Windows 任务由 AA# 专用的 MAA 桌面版执行，可以从 GUI 查看进度或手动停止。Agent 不会再开一个 MaaCore。

**当前是预览版，适配 MAA v6.23.3。** 这是独立的社区项目。真实账号轮换仍需在模拟器上验证。建议先查设置、预览计划，再试单号。

AA 取自 MaaArknightsAssistant，`#` 的灵感来自 LeagueSharp（L#）。AA# 的独立原创代码和文档采用 [CC0-1.0](LICENSE)。桌面桥接、上游材料和第三方组件的许可见[按文件划分的许可说明](maa-arknights-assistant/references/licensing.md)。

## Windows 0.3 预览版

**0.3.0-preview.3** 只使用 `%LOCALAPPDATA%\Programs\AASharp\MAA\MAA.exe`，桥接和任务状态写入 `%LOCALAPPDATA%\AASharp\state`。AA# 不接管电脑上已有的 MAA，也不复制其配置或 Profile。可以继续使用原有模拟器、游戏包和游戏内登录记录。Windows 安装包、CLI 和 MCP 均无需 Python。

卸载时会清理可核验的专用 MAA 程序文件。个人配置、已修改的文件和任务记录保存在 `%LOCALAPPDATA%\Programs\AASharp\backups`，重新安装时不会自动导入。

把下面这句话发给豆包等能操作本机的助手。可直接查看[安装指南](https://init.aasharp.io)或[下载 Windows 安装包](https://github.com/JustaSage/AASharp/releases/tag/v0.3.0-preview.3)。

> 请按照 `https://init.aasharp.io` 的说明安装 AA#

### 手动安装

1. 双击 `AASharp-Setup-win-x64.exe` 安装。以后可从开始菜单打开 AA#，或在 Windows「已安装的应用」里卸载。
2. 从开始菜单打开 AA#，按提示安装并启动专用 MAA，跳过本次自动执行。主页「设置」右边的第五个标签是 **AA#**。点「准备环境」补齐组件，按提示完成登录后点「继续准备」。首次使用时在专用 MAA 中单独设置所需的任务和账号。
3. 在 **AA#** 页点「复制接入配置」，导入本机助手。通过 AA# 启动时，默认允许同一用户会话内匹配的本机程序通过 [MCP](maa-arknights-assistant/references/native-mcp.md) 控制 MAA，可在该页关闭。对话结束后，任务继续在 MAA 进程内执行。
4. 用 `maa_desktop_status` 核对 `host=MAA`、`private_maa=true` 和测试版本，再用 `maa_verify` 验收。先让 AI 预览任务。提交后随时在 MAA 查看进度或停止。执行期间请保留 MAA。切换官方 Profile 时由新 MAA 进程接续，意外退出时不自动重跑。

已安装 0.3 预览版时，任务结束并正常退出 MAA 和旧助手后，双击新版安装程序即可升级。从旧版托管命令迁移时，可在 PowerShell 运行 `& './AASharp-Setup-win-x64.exe' install --migrate`。安装器会核对原命令和记录，把旧文件备份到 `~/.maa-skill/backups/`，再接管原入口。未知的同名命令会保留。迁移仅针对 AA# 命令，不导入玩家原 MAA 的设置。升级后从 AA# 页重新复制 MCP 配置并重连。

确认终端中的 `aa#` 指向本次安装的版本后，执行 `aa# status` 查进度，`aa# stop` 停止，`aa# help` 查看常用命令。普通命令默认输出简短英文，包括重定向输出。旧脚本读取结构化结果时改用 `aa# status --json`。MCP 与诊断元数据仍使用独立的机器格式。

### 从源码构建 Windows 单文件版

使用 .NET 10 SDK，首次发布需要还原对应架构的运行时包。

```powershell
dotnet publish ./maa-arknights-assistant/cli/AASharp.csproj -c Release -r win-x64 -o ./dist/win-x64
Copy-Item -LiteralPath './dist/win-x64/aa#.exe' -Destination './dist/win-x64/AASharp-Setup-win-x64.exe'
& './dist/win-x64/aa#.exe' help
```

程序包含 C# CLI、MCP、MAA 内嵌页面、任务执行模块和识别资源。启动器在 MAA 就绪后退出，无需常驻第二个托盘。可选的[健康监测服务](maa-arknights-assistant/bridge/service/README.md)单独部署，日常使用不需要安装该服务。Windows 安装请以同一提交的 [INSTALL.md](INSTALL.md) 为准。macOS 用户参阅[接入说明](maa-arknights-assistant/references/setup.md)。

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

AA# 在后台跟踪已接收的任务。连接 MCP 时，宿主还能接收新告警。它可以报告游戏任务失败、工作流失败、需要人工处理、运行中桥接失联，以及肉鸽等任务长期没有可识别进展。默认 10 分钟无进展才提醒一次；有新进展时另发恢复事件。可在启动监视器或工作进程前设置 `MAA_STALL_SECONDS`（30～21600 秒）。截图耗时、一般心跳和重复的相同进度不会直接刷新计时。

支持旧版 MCP 日志通知的宿主默认接收 warning 及以上告警；设置 `logging/setLevel` 为 `info` 可同时接收恢复消息。宿主若不把日志交给模型，或使用请求级协议，通过 `maa_wait_event` 等待。传入前次 `next_cursor` 即可补读，按工作流过滤时使用 `maa_start` 返回的 `id` 和 `event_cursor`。告警携带类型、任务和建议查询的工具，不包含截图或原始日志。最近 512 条保存在本机桥接目录。

CLI 提交的工作流会在后台自行检测。以下额外监测步骤适用于旧版源码部署。只用 CLI 且要观察从 GUI 手动或定时启动的任务时，可另外常驻运行 `python scripts/maa_monitor.py`（在 Skill 目录下）。Windows 也可加 `--pid` 和当前桥接版 MAA 的进程号，使观察进程随该 GUI 一起退出。没有 MCP 客户端或其他宿主监听时，已记录的告警可稍后读取；监视器本身不会唤醒已关闭的 AI 聊天、停止游戏或重跑任务。

## Skill 和 MAA 的更新

Windows preview.3 通过新版安装包升级。专用 MAA 和桥接目录独立于旧版的 `MAA_SKILL_APP_PATH` 登记及用户主目录下的 `.maa-gui-bridge`。不要把其他 MAA 的目录或配置复制进来。

- **旧版源码安装的 Skill 自动更新。** 仅适用于历史 Python 部署。MCP 启动时自检，Windows 托管 Skill 在用单文件命令预览新任务前运行 `python scripts/maa_skill_update.py auto`。更新器按 24 小时间隔检查本仓库 `main`，有新版就快进并更新已托管的单文件命令。独立运行 `aa#.exe` 不调用 Python 或自行拉取源码。网络不可用、本地修改或任务仍在运行时保留现有版本。离线查看状态用 `python scripts/maa_skill_update.py status`，需要立即检查才用 `update`。开发检出的源码和普通复制目录不会被自动改写。
- **MAA 本体和资源。** 每次 `maa_start` 提交前，脚本分别读取 MAA 已写入日志的更新结论，随任务返回 `updates.program` 和 `updates.resources`。同一工作流只查一次，本机缓存复用上次读取的位置。证据不足或过期时返回 `unknown`。普通任务不需要 AI 另开网页、反复看日志或调用 `maa_updates`。发现可用版本只报告，日志明确显示更新正在应用时暂不启动任务。这里不会自动升级 MAA 或资源。

旧版源码安装更新后，已连接的 MCP 宿主会用新代码执行后续任务。若新版新增了 MCP 工具或改动了告警监视器，重新连接 MCP 即可加载。自动更新不重启 MAA。Windows 正在使用的桥接 DLL 若无法替换，会保留当前版本。macOS 若桥接源码改变，安装状态会标明需要重新构建应用。

## 文档与开发

- [双端接入和信任边界](maa-arknights-assistant/references/setup.md) · [任务参数与停止](maa-arknights-assistant/references/tasks.md) · [可检索的 MAA 手册](maa-arknights-assistant/references/manual/00-index.md) · [故障排查](maa-arknights-assistant/references/manual/05-troubleshooting.md)
- [Windows MuMu 12 保活实机回归记录](tests/windows/mumu-keepalive.md)
- 通过本地文件交换限时请求与结果，不监听网络端口。只授权可信的本地进程。不要共享桥接目录、截图、配置或原始日志。GUI 与 Agent 共享状态，模拟器操作串行进行。
- [Windows C# 入口](maa-arknights-assistant/cli/Program.cs) · [原生 MCP](maa-arknights-assistant/cli/Mcp.cs) · [旧版 Python 入口](maa-arknights-assistant/scripts/maa_agent.py) · [旧版 MCP 服务](maa-arknights-assistant/scripts/mcp_server.py) · [WPF 钩子](maa-arknights-assistant/bridge/windows/StartupHook.cs) · [Swift 桥接](maa-arknights-assistant/bridge/macos/MaaGUIBridge.swift)
- 基础测试使用 `python3 -B -m unittest discover -s tests -v`。Mac 可设置 `MAA_TEST_VISION=1` 检查合成画面的离线 OCR。执行 `MAA_MAC_INTEGRATION=1 python3 tests/test_macos_bridge.py` 会下载固定版本的源码与运行库、构建隔离的 GUI 模型，使用模拟设备回调。Windows 的 .NET 测试步骤见[可选的 GitHub Actions 示例](tests/check.yml.example)。当前仓库未启用自动工作流。
- Windows 与 macOS 适配的是两套不同的官方 GUI。普通版启动后不能直接附加本项目。上游升级后需要重新核对接口并构建。
- 复用文件请查看[许可范围](maa-arknights-assistant/references/licensing.md)。构建所用的 MAA 版本、源码和第三方依赖列在[版本和源码](maa-arknights-assistant/references/setup.md#版本和源码)。
