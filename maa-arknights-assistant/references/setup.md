# MAA 桌面版和 Agent 共用队列

这是基于 MAA v6.23.3 的非官方本地集成。GUI 负责加载 MaaCore、管理连接、保存设置和运行任务。Agent 通过同一用户的本地文件请求和回执操作接入的 GUI。无需另装 maa-cli，不监听网络端口。一次只运行一个接入的 GUI。与普通 MAA 同时控制一个模拟器会冲突。首次启用前先让原来正在跑的任务结束。

## Windows 专用桌面版

Windows AA# 0.3.0-preview.4 使用独立的官方 MAA 安装。按[Windows 安装指南](../../INSTALL.md)核对本次版本，从开始菜单启动 **AA#**，再按[原生 MCP 接入说明](native-mcp.md)连接宿主。运行安装包、CLI 和 MCP 都不需要 Python，也无需手工构建或更换 DLL。

- 专用程序只位于 `%LOCALAPPDATA%\Programs\AASharp\MAA\MAA.exe`。AA# 不启动已有的普通版或便携版 MAA，不复制原配置、定时任务和 Profile。旧版 `MAA_SKILL_APP_PATH`、`MAA_GUI_EXE` 和 `Start-MAA.cmd` 不用于此流程。
- 独立桥接目录为 `%LOCALAPPDATA%\AASharp\state`。里面可能有截图、任务及回执。只授权可信的本机助手，不把目录设为共享盘、网络盘或同步目录。
- 在「设置」右侧的 AA# 页复制接入配置，重连后用 `maa_desktop_status` 核对版本、`host=MAA`、`private_maa=true`、`tab_ready=true` 和 `authorized=true`。旧版也可能显示 `MAA with AA#` 标题和 `with AA#` 托盘提示，不能用这些标识代替专用版检查。
- 按[环境配置](environment.md)确认模拟器和游戏。多账号使用固定实例，按需在专用 MAA 中设置各自的官方 Profile 和「开始唤醒」。先核对勾选任务、脚本和结束动作。安装验收只用 `maa_doctor` 和 `maa_verify` 检查，不切号、不跑任务。

## macOS 原生版

Apple Silicon、macOS 14 及以上可使用下方构建脚本生成本地开发测试版，直接运行生成的 .app，无需复制进“应用程序”。已有单独的本地测试包时，解压后可运行其中的 MAA.app。公开的 Skill 包不包含完整桌面应用。它基于官方 MaaMacGui 源码加入桥接，没有 Apple 公证或 Developer ID 分发签名。若系统不接受外来的测试包，使用下面的本地构建流程，不要关闭系统保护。接入版沿用原应用的标识和偏好，首次试用前备份原 GUI 配置，勿同时运行两个版本。普通版更新可能移除桥接。

接入版的主窗口标题为 `MAA with AA#`。当前适配的 Mac 版没有菜单栏托盘图标。

有完整 Xcode 的 Mac 可从 Skill 根目录执行下方命令。脚本下载并校验固定源码、头文件与运行包，在临时目录按本机架构构建。目标必须尚不存在。已有对应源码时也能用 `bridge/macos/apply.py <源码目录> --check` 做只读核对，再对临时副本应用。

```sh
mkdir -p "$HOME/Applications"
python3 bridge/macos/build.py --output "$HOME/Applications/MAA-Bridge.app"
```

安卓模拟器使用 GUI 配置的地址和应用内 ADB。若无法判断要开哪一个模拟器，在启动 GUI 的环境中设置 MAA_EMULATOR 为指定模拟器 .app 的绝对路径。账号识别优先使用包内 arm64 的 MAAVision 和系统 Vision，缺少可执行文件时才使用本机 Swift 工具链。可用 `python3 bridge/macos/build_vision.py` 从 scripts/accounts.py 的内嵌源码重建。PlayCover 可使用 GUI 现有日常，但不走安卓 ADB 全账号采集。详情见 [原生版说明](manual/06-macos.md)。

## macOS 和旧版源码部署的 Agent 接入

以下 Python 命令仅适用于 macOS 和旧版源码部署。Windows preview.4 使用[原生 MCP](native-mcp.md)。支持 Agent Skills 的宿主可以读取整个目录的 SKILL.md。也可只在项目对话中指定此文件，无需全局注册。不支持 Skill 但能运行本地命令的 Agent 可以调用 `aa#`。需要 Python 3.9 或更高版本。先用文档和状态命令完成无消耗检查。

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

macOS 的桥接目录默认为 `~/Library/Containers/com.hguandl.MeoAsstMac/Data/.maa-gui-bridge`。自定义 `MAA_BRIDGE_DIR` 时两边必须一致，Mac 沙盒还必须可以访问。仅使用当前用户私有目录。旧版共享登记流程可查[历史安装说明](https://github.com/JustaSage/AASharp/blob/0162acc09c9f097df1b0226012b85559b40f0286/INSTALL.md)。

上游资料见 [Windows 桌面版源码](https://github.com/MaaAssistantArknights/MaaAssistantArknights/tree/v6.23.3/src/MaaWpfGui)、[Mac GUI 源码](https://github.com/MaaAssistantArknights/MaaMacGui/tree/55ebcaf0f32be2df64b28405eed1bb4f6218fa34) 和 [官方远控协议](https://docs.maa.plus/zh-cn/protocol/remote-control-schema.html)。本项目没有把远控 SUCCESS 当成真实任务结果。

## 读取更新状态

Windows preview.4 使用对应版本的安装包升级，安装后重新生成原生 MCP 配置。以下两个段落仅适用于旧版源码部署。

托管 Skill 的 `maa_skill_update.py status` 给出当前提交和上一次检查结果，无需联网。`dirty` 表示保留了本地修改，`offline` 表示这次没有连上仓库。在玩家要立即获取新版时使用 `update`，不要执行强制重置或删除旧安装。

Windows 上复制文件可能把文本换行从 LF 改成 CRLF。更新器会用 Git 核对内容，只有换行变化时可以正常快进。已暂存的修改、未忽略的新文件、二进制改动或正文编辑都会阻止更新。如果旧版一直误报 `dirty`，可以从单独下载的官方新版源码目录运行 `python maa-arknights-assistant/scripts/maa_skill_update.py update`，它会检查并更新原托管目录，无需再次覆盖复制。

MAA 的两个字段分别对应程序和资源。`available` 表示日志明确提到了可用更新，`latest` 表示 MAA 明确报告已经最新，`applied` 表示有更新已应用的记录。`failed` 指 MAA 自身的更新流程报告失败。`in_progress` 暂缓提交，`unknown` 指缺少近期明确结论。单独的 HTTP 成功响应不会被当成“已经最新”。

## 版本和源码

AA# 源文件、桌面桥接和本机构建产物的授权范围见[按文件划分的许可说明](licensing.md)。

本地开发测试包使用 [MAA v6.23.3](https://github.com/MaaAssistantArknights/MaaAssistantArknights/tree/v6.23.3) 的运行库、资源与配套的 [MaaMacGui 源码](https://github.com/MaaAssistantArknights/MaaMacGui/tree/55ebcaf0f32be2df64b28405eed1bb4f6218fa34)，版权归各自贡献者。本项目对 Mac GUI 的改动包括请求处理、任务启动和回调接入，全部列在 bridge/macos/apply.py 与 MaaGUIBridge.swift。build.py 记录原始文件来源、版本、校验值和构建步骤。Windows 启动钩子源码与 DLL 同目录。MAA 许可文本见 [AGPL-3.0](notices/MAA-AGPL-3.0.txt)。Swift 依赖见 [JBird](notices/JBird.txt)、[Sparkle](notices/Sparkle.txt)、[ZIPFoundation](notices/ZIPFoundation.txt)。包含上游运行库的完整 Mac 开发测试版未向外发布。
