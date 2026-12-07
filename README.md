# AA#

用一句话安排《明日方舟》日常。AI 助手通过本机 MCP 把任务交给 **AA# 专用的 MAA**。提交成功后可以关闭聊天，保留 MAA 和模拟器运行。你可以随时在 MAA 的「AA#」页查看进度或停止任务。

[官网](https://aasharp.io/) · [Windows 安装包与校验值](https://github.com/JustaSage/AASharp/releases/tag/v0.3.0-preview.3) · [安装指南](https://init.aasharp.io) · [常见问题](https://aasharp.io/#faq)

## 快速安装

Windows **0.3.0-preview.3** 提供 x64 和 ARM64 安装包，适配官方 MAA v6.23.3。使用支持本机 MCP 的助手时，把下面这句话发给它。豆包桌面版请选择「工作任务 → 本地电脑」。

> 请按照 `https://init.aasharp.io` 的说明安装 AA#

手动安装可选 [Intel / AMD x64](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.3/AASharp-Setup-win-x64.exe) 或 [Windows ARM64](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.3/AASharp-Setup-win-arm64.exe)。按[校验文件](https://github.com/JustaSage/AASharp/releases/download/v0.3.0-preview.3/SHA256SUMS.txt)核对 SHA-256 后双击安装。首次启动时，按提示下载专用 MAA。无需另装 Python、Git 或 .NET SDK。

1. **打开 AA# 页**。在专用 MAA 窗口中，点击「设置」右边的第五个标签「AA#」。
2. **接入助手**。点击「复制接入配置」，在助手的 MCP 设置中导入 `maa-gui` 并重连。只接入可信的本机助手。可在该页关闭 MCP 控制，已提交的任务会继续执行。
3. **准备环境**。点击「准备环境」，让 AA# 检查 MuMu、游戏和连接。若助手已经开始准备，等它完成即可。需要登录时请在游戏内操作，再按提示继续。
4. **验证连接**。在游戏主界面点「检查连接」，或让助手检查游戏画面。此步骤不刷关。第一次执行前，先确认专用 MAA 中勾选的任务和资源设置。

**已有 MAA 的用户**可以继续使用原来的模拟器和游戏登录记录。AA# 使用独立目录，不导入原 MAA 的配置、账号方案或定时任务。请避免两份 MAA 同时操作同一个模拟器。

**macOS** 需在 Apple Silicon、macOS 14 或更高版本上按[原生版说明](maa-arknights-assistant/references/setup.md#macos-原生版)单独构建。本次 Release 仅提供 Windows 安装包。

## 玩家可以怎么说

| 指令 | 执行方式 |
| --- | --- |
| 先看看今天会跑哪些任务，别开始 | 预览任务清单和资源设置，不启动作战。 |
| 清一下日常 | 按当前配置的勾选顺序执行，本轮不切号。 |
| 按「主号」「小号」两份配置依次清日常 | 依次加载两份官方 Profile，各自唤醒成功后执行该号的任务。 |
| 所有账号都清一下日常 | 识别当前安卓客户端的历史登录列表，逐号执行同一套任务。 |
| 这次刷 1-7 三次，不吃药不碎石 | 临时设置关卡、次数和补给限制，结束后恢复设置。 |
| 以后基建换班心情调到 35% | 修改当前配置并回读结果，不启动日常。 |
| MuMu 开着应用保活，帮我检查截图和触控 | 从空闲、已连接的 MAA 通过 MaaCore 读取画面，分别检查游戏显示屏、截图方式和触控状态。 |
| 看看刚才为什么失败，先别重试 | 核对任务回执、状态和日志，不自动重跑。 |

### 多账号怎么选

- **每个账号各用一份配置**。在专用 MAA 里为每个账号建立一份 [官方 Profile](maa-arknights-assistant/references/manual/03-accounts-daily.md#按官方-profile-轮换)，固定设备连接，勾选「开始唤醒」，开启账号切换并填写能唯一匹配的登录名。告诉助手配置全名和执行顺序即可，无需扫描登录列表。切换时 MAA 会重启并接续任务。全部完成后恢复起始配置，游戏仍停在最后一个账号。
- **所有账号共用一套任务**。在已绑定的安卓设备上读取历史登录列表。官服、B 服、繁中和韩服支持这条切号路径。无法区分的历史登录名、缺失的记录或未核实的切号结果会阻止后续执行。PlayCover 和 Windows 原生游戏客户端不使用这条路径。

多账号接力已通过模拟宿主测试，真实账号轮换仍需实机验证。建议先预览计划，再测试单号。遇到登录验证，请本人处理并核对上次任务结果。

## 任务进度与停止

在「AA#」页点「停止任务」或对助手说「停止当前任务」，然后核对状态。关闭聊天或断开 MCP 不会停止已提交的任务。若 MAA 意外退出，请重新打开 AA# 并查看上次执行结果，避免重复提交。

支持本机 MCP 的助手可以通过 `maa_status` 查询进度，通过 `maa_wait_event` 补读告警。默认连续 10 分钟没有可识别进展时提醒一次，提醒不会自动停止任务。最近 512 条事件保存在本机。能否主动显示通知取决于助手的 MCP 支持。详见[任务参数与停止](maa-arknights-assistant/references/tasks.md)和[故障排查](maa-arknights-assistant/references/manual/05-troubleshooting.md)。

## 升级与卸载

等任务结束，退出旧版后运行新版安装包。升级后从「AA#」页重新复制接入配置，替换原有的 `maa-gui` 条目并重连。旧版托管命令需迁移时，在核对安装包后运行 `& './AASharp-Setup-win-x64.exe' install --migrate`，ARM64 用户替换对应文件名。迁移只接管经核验的命令入口。手动导入和替换旧版 MCP 的步骤见[原生 MCP 接入说明](maa-arknights-assistant/references/native-mcp.md)。

| Windows 目录 | 用途 |
| --- | --- |
| `%LOCALAPPDATA%\Programs\AASharp\MAA` | 专用 MAA 和独立配置 |
| `%LOCALAPPDATA%\AASharp\state` | 桥接、任务记录和设备绑定 |
| `%LOCALAPPDATA%\Programs\AASharp\backups` | 卸载时保留的个人配置、任务记录和已修改文件，重装不会自动导入 |

从 Windows「已安装的应用」卸载 AA#，卸载程序会清理可核验的专用 MAA 文件。原有独立 MAA、模拟器和游戏保留。

## 命令行与开发

直接运行 `aa#` 打开带 AA# 页的 MAA，`aa# plan` 预览任务，`aa# status` 查看进度，`aa# stop` 请求停止。默认显示英文摘要，脚本可加 `--json`。AI 助手通过 [MCP](maa-arknights-assistant/references/native-mcp.md) 调用功能，模拟器管理和任务执行由 AA# 负责。

### 从源码构建 Windows 单文件版

使用 .NET 10 SDK，首次发布需要还原对应架构的运行时包。

```powershell
dotnet publish ./maa-arknights-assistant/cli/AASharp.csproj -c Release -r win-x64 -o ./dist/win-x64
Copy-Item -LiteralPath './dist/win-x64/aa#.exe' -Destination './dist/win-x64/AASharp-Setup-win-x64.exe'
& './dist/win-x64/aa#.exe' help
```

Windows 安装包内含 C# CLI、MCP、MAA 内嵌页面、任务执行模块和识别资源。MAA 就绪后启动器退出。MCP 通过标准输入输出接入，客户端通过本机命名管道与 MAA 宿主通信，部分桥接操作使用本机文件。不监听网络端口。请勿共享桥接目录、截图、配置或原始日志。

- [安装与验收](INSTALL.md) · [环境要求](maa-arknights-assistant/references/environment.md) · [MAA 手册](maa-arknights-assistant/references/manual/00-index.md) · [MuMu 保活回归记录](tests/windows/mumu-keepalive.md)
- [Windows 入口](maa-arknights-assistant/cli/Program.cs) · [原生 MCP](maa-arknights-assistant/cli/Mcp.cs) · [MAA 宿主](maa-arknights-assistant/bridge/windows/MaaHost.cs) · [Swift 桥接](maa-arknights-assistant/bridge/macos/MaaGUIBridge.swift)
- [旧版 Python 部署与更新说明](https://github.com/JustaSage/AASharp/blob/2160fe3f88ed34e944dbb21a1faa9a4d34012605/README.md#skill-和-maa-的更新)仅供维护历史安装时参考。
- 基础测试使用 `python3 -B -m unittest discover -s tests -v`。Mac 可设置 `MAA_TEST_VISION=1` 检查合成画面的离线 OCR。执行 `MAA_MAC_INTEGRATION=1 python3 tests/test_macos_bridge.py` 会下载固定版本的源码与运行库、构建隔离的 GUI 模型，使用模拟设备回调。Windows 的 .NET 测试步骤见[可选的 GitHub Actions 示例](tests/check.yml.example)。当前仓库未启用自动工作流。

## 关于

AA 取自 MaaArknightsAssistant，`#` 的灵感来自 LeagueSharp（L#）。AA# 是独立社区项目，与 MAA 及《明日方舟》官方无隶属关系。独立原创代码和文档采用 [CC0-1.0](LICENSE)。桌面桥接、上游材料和第三方组件见[许可说明](maa-arknights-assistant/references/licensing.md)和[版本与源码](maa-arknights-assistant/references/setup.md#版本和源码)。
