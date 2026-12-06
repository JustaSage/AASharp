# MAA 桌面版和 Agent 共用队列

这是基于 MAA v6.23.3 的非官方本地集成。GUI 负责加载 MaaCore、管理连接、保存设置和运行任务。Agent 通过同一用户的本地文件请求和回执操作现有 GUI。无需另装 maa-cli，不监听网络端口。一次只运行一个接入的 GUI。与普通 MAA 同时控制一个模拟器会冲突。首次启用前先让原来正在跑的任务结束。

## Windows 官方桌面版

如果尚未安装 MAA、模拟器或游戏，让 Agent 先按[新电脑和缺件环境配置](environment.md)盘点并补齐，再继续本页。

1. 使用正常可运行的 v6.23.3 Windows WPF 安装目录，保留原配置。宿主目录已指向托管 `skill_path` 时直接复用其中的启动脚本和 DLL。豆包 CLI 的隔离工作区无需另放一份。已连通且版本匹配的实例直接进入第 3 步。
2. 安装验收按[安装指南](https://github.com/JustaSage/AASharp/blob/main/INSTALL.md)跳过本次启动时的自动任务。平时手动启动时，可在普通版空闲并正常退出后，将 `MAA.exe` 拖到 Skill 的 `bridge/windows/Start-MAA.cmd` 上。启动脚本仅在这一进程设置 .NET 启动钩子，不改系统环境，不替换官方文件。以后直接双击原来的 MAA.exe 会运行无桥接的普通版。
3. 打开 GUI 的连接和启动设置，核对客户端、ADB、明确的设备地址、模拟器程序路径及多开参数。多账号请固定实例，关闭每次自动检测。首次连接若开启单次检测且缺少 ADB 路径或地址，工具会调用 GUI 自带的设备检测。多开时注意 GUI 的选择窗口，检测目标与原地址不同时会暂停。只启用需要的日常，检查脚本和结束后动作。执行 doctor，确认返回 platform 为 windows 以及当前 GUI 的实际配置。

早期预览 ZIP 提供了对应版本的预编译 DLL。确需从源码构建时，用 .NET 10 SDK 执行 `dotnet build bridge/windows/MaaGuiBridge.csproj -c Release`，再把本次生成的 `bridge/windows/bin/Release/net10.0/MaaGuiBridge.dll` 复制到同一份 Skill 的 `bridge/windows/`。组件依赖 WPF 对象公开成员，升级后应重新验证。只在可信的 MAA 目录内使用自己核对过的桥接文件。它不是官方内置插件。

需要退出旧桥接时，先从 `status` 读取 `gui.pid`，确认 GUI 和工作流均空闲。如果当前加载的 DLL 支持 `shutdown`，用该 PID 请求正常退出，并确认返回 `exited`。普通版或旧版桥接可在任务空闲后正常关闭 MAA 窗口。MuMu 可以保持运行。托管更新成功后直接使用安装器生成的 DLL。遇到占用或超时，保留 Python 进程、锁文件和请求目录。权限被拒绝时如实报告受阻的步骤，不改权限或绕过限制。

核验截图接口时，在游戏已打开、MAA 已连接且空闲时调用 `maa_screenshot`，或运行 `aa# screenshot` 并查看返回路径中的 PNG。MCP 会把图片返回给调用方。仅需验证账号列表时用 `accounts`，省略 `sync`，不会写入 GUI 或启动日常。

加载新版 DLL 后，Windows 主窗口标题以 `MAA with AA#` 开头，保留原有的版本、配置和设备信息。托盘提示在原文后追加 `with AA#`。可在 `status.gui.injected_label` 查看两处的实际状态。标识只作用于本次进程，不修改标题偏好，也不会强制显示已禁用或折叠的托盘图标。

## macOS 原生版

Apple Silicon、macOS 14 及以上可使用下方构建脚本生成本地开发测试版，直接运行生成的 .app，无需复制进“应用程序”。已有单独的本地测试包时，解压后可运行其中的 MAA.app。公开的 Skill 包不包含完整桌面应用。它基于官方 MaaMacGui 源码加入桥接，没有 Apple 公证或 Developer ID 分发签名。若系统不接受外来的测试包，使用下面的本地构建流程，不要关闭系统保护。接入版沿用原应用的标识和偏好，首次试用前备份原 GUI 配置，勿同时运行两个版本。普通版更新可能移除桥接。

接入版的主窗口标题为 `MAA with AA#`。当前适配的 Mac 版没有菜单栏托盘图标。

有完整 Xcode 的 Mac 可从 Skill 根目录执行下方命令。脚本下载并校验固定源码、头文件与运行包，在临时目录按本机架构构建。目标必须尚不存在。已有对应源码时也能用 `bridge/macos/apply.py <源码目录> --check` 做只读核对，再对临时副本应用。

```sh
mkdir -p "$HOME/Applications"
python3 bridge/macos/build.py --output "$HOME/Applications/MAA-Bridge.app"
```

安卓模拟器使用 GUI 配置的地址和应用内 ADB。若无法判断要开哪一个模拟器，在启动 GUI 的环境中设置 MAA_EMULATOR 为指定模拟器 .app 的绝对路径。账号识别优先使用包内 arm64 的 MAAVision 和系统 Vision，缺少可执行文件时才使用本机 Swift 工具链。可用 `python3 bridge/macos/build_vision.py` 从 scripts/accounts.py 的内嵌源码重建。PlayCover 可使用 GUI 现有日常，但不走安卓 ADB 全账号采集。详情见 [原生版说明](manual/06-macos.md)。

## 接入任意有本地能力的 Agent

支持 Agent Skills 的宿主可以读取整个目录的 SKILL.md。也可只在项目对话中指定此文件，无需全局注册。不支持 Skill 但能运行本地命令的 Agent 可以调用 `aa#`。需要 Python 3.9 或更高版本。先用文档和状态命令完成无消耗检查。

```sh
aa# docs '{"query":"所有账号 清日常"}'
aa# doctor
aa# settings
aa# plan '{"scope":"current"}'
```

在 Windows PowerShell 5.1 或使用源码的 `aa#.cmd` 时，建议通过标准输入传 JSON，以保留双引号和中文。以下设置只影响当前 PowerShell 会话。

```powershell
$OutputEncoding = [Text.UTF8Encoding]::new($false)
'{"query":"所有账号 清日常"}' | aa# docs -
```

支持 MCP 的宿主可使用下方 stdio 配置，在各自配置中替换两个绝对路径。也可运行 `python3 scripts/mcp_config.py` 输出本机配置，不写入任何 Agent。通过 `tools/list` 查看当前版本支持的工具。没有本机执行能力和 MCP 连接的远程聊天模型无法控制这台电脑。

```json
{"mcpServers":{"maa-gui":{"command":"/absolute/path/to/python3","args":["/absolute/path/to/maa-arknights-assistant/scripts/mcp_server.py"]}}}
```

首次安装按[安装指南](https://github.com/JustaSage/AASharp/blob/main/INSTALL.md)登记当前用户的 `MAA_SKILL_APP_PATH`。已打开的宿主也会重新读取登记。旧配置 `MAA_GUI_EXE` 只在尚未登记时作为启动备选。普通版已打开时先处理现有实例，不重复开。设置 MAA_BRIDGE_DIR 时两边必须一致，Mac 沙盒还必须可访问该目录。Windows 默认目录为用户主目录下的 .maa-gui-bridge，Mac 默认为 ~/Library/Containers/com.hguandl.MeoAsstMac/Data/.maa-gui-bridge。使用当前用户私有目录，不放在共享盘、同步盘或网络文件夹。该目录允许同一用户进程控制游戏，可能含本地截图和回执，只接入可信 Agent。

上游资料见 [Windows 桌面版源码](https://github.com/MaaAssistantArknights/MaaAssistantArknights/tree/v6.23.3/src/MaaWpfGui)、[Mac GUI 源码](https://github.com/MaaAssistantArknights/MaaMacGui/tree/55ebcaf0f32be2df64b28405eed1bb4f6218fa34) 和 [官方远控协议](https://docs.maa.plus/zh-cn/protocol/remote-control-schema.html)。本项目没有把远控 SUCCESS 当成真实任务结果。

## 读取更新状态

托管 Skill 的 `maa_skill_update.py status` 给出当前提交和上一次检查结果，无需联网。`dirty` 表示保留了本地修改，`offline` 表示这次没有连上仓库。在玩家要立即获取新版时使用 `update`，不要执行强制重置或删除旧安装。

Windows 上复制文件可能把文本换行从 LF 改成 CRLF。更新器会用 Git 核对内容，只有换行变化时可以正常快进。已暂存的修改、未忽略的新文件、二进制改动或正文编辑都会阻止更新。如果旧版一直误报 `dirty`，可以从单独下载的官方新版源码目录运行 `python maa-arknights-assistant/scripts/maa_skill_update.py update`，它会检查并更新原托管目录，无需再次覆盖复制。

MAA 的两个字段分别对应程序和资源。`available` 表示日志明确提到了可用更新，`latest` 表示 MAA 明确报告已经最新，`applied` 表示有更新已应用的记录。`failed` 指 MAA 自身的更新流程报告失败。`in_progress` 暂缓提交，`unknown` 指缺少近期明确结论。单独的 HTTP 成功响应不会被当成“已经最新”。

## 版本和源码

AA# 源文件、桌面桥接和本机构建产物的授权范围见[按文件划分的许可说明](licensing.md)。

本地开发测试包使用 [MAA v6.23.3](https://github.com/MaaAssistantArknights/MaaAssistantArknights/tree/v6.23.3) 的运行库、资源与配套的 [MaaMacGui 源码](https://github.com/MaaAssistantArknights/MaaMacGui/tree/55ebcaf0f32be2df64b28405eed1bb4f6218fa34)，版权归各自贡献者。本项目对 Mac GUI 的改动包括请求处理、任务启动和回调接入，全部列在 bridge/macos/apply.py 与 MaaGUIBridge.swift。build.py 记录原始文件来源、版本、校验值和构建步骤。Windows 启动钩子源码与 DLL 同目录。MAA 许可文本见 [AGPL-3.0](notices/MAA-AGPL-3.0.txt)。Swift 依赖见 [JBird](notices/JBird.txt)、[Sparkle](notices/Sparkle.txt)、[ZIPFoundation](notices/ZIPFoundation.txt)。包含上游运行库的完整 Mac 开发测试版未向外发布。
