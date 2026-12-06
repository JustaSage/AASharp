# maa-skill

让玩家直接对 AI 说“清一下日常”“所有账号都清一下日常”或“以后基建换班心情调到 35%”。任务由玩家正在看的 MAA 桌面版执行，可以从 GUI 查看进度或手动停止。Agent 不会再开一个 MaaCore。

**当前是预览版，适配 MAA v6.23.3。** 这是独立的社区项目。真实账号轮换仍需在模拟器上验证。建议先查设置、预览计划，再试单号。

## 快速开始

1. 从 [预览版下载页](https://github.com/JustaSage/maa-skill/releases) 下载 `MaaArknightsAssistant-GUI-Skill.zip`，完整解压。有 Python 3.9 或更高版本即可运行工具。直接克隆源码时需自行编译 Windows 桥接，步骤见[接入说明](maa-arknights-assistant/references/setup.md)。
2. **Windows** 使用[官方 6.23.3](https://github.com/MaaAssistantArknights/MaaAssistantArknights/releases/tag/v6.23.3) 的 MAA.exe，待原任务完成后退出普通版，将 MAA.exe 拖到 `bridge/windows/Start-MAA.cmd` 上。启动钩子只对这次启动生效。
3. **macOS** 使用完整 Xcode，在解压后的 `maa-arknights-assistant` 目录执行 `python3 bridge/macos/build.py --output "$PWD/MAA-Bridge.app"`。运行生成的本地测试版。按 Apple Silicon、macOS 14 及以上验证。它沿用原应用标识和偏好，试用前请备份原有配置。请勿同时打开两份 MAA。
4. 在 GUI 核对客户端、模拟器、连接地址和日常勾选。把 [SKILL.md](maa-arknights-assistant/SKILL.md) 所在目录交给支持 Agent Skills 的宿主，或用 `python3 scripts/mcp_config.py` 生成 MCP 接入配置。也可以让能运行本地脚本的 Agent 直接调用命令行。无需全局安装。纯云端聊天需要连接玩家电脑上的工具。
5. 先说“检查 MAA 连接，告诉我清日常会做什么，先别执行”。看到正确的设备和任务后再下达执行指令。

## 玩家可以怎么说

| 指令 | 执行方式 |
| --- | --- |
| 清一下日常 | 沿用 GUI 已勾选的任务及顺序，本轮跳过其他账号的切换目标。 |
| 所有账号都清一下日常 | 启动指定安卓模拟器，打开游戏，识别历史登录列表，在 GUI 录入可区分的账号，再逐号唤醒和执行。 |
| 只把账号列表录进 MAA | 完整扫描后同步登录名，保留原配置，不开始日常。 |
| 这次刷 1-7 三次，不吃药不碎石 | 为该次作战设置参数，结束后还原临时改动。 |
| 以后换班心情调到 35% | 修改 GUI 的设置并回读。 |
| 看看刚才为什么失败 | 检查 GUI 状态、任务回执和日志，查本地手册。明确的本机连接故障可尝试重连，已消耗的任务不会自动重跑。 |

全账号指当前设备和客户端的已保存登录记录。官服、B 服、繁中、韩服有切号路径。Windows 用独立配置保存各号，Mac 写入原生候选列表，轮换使用当前 GUI 的同一套计划。PlayCover 和 Windows 原生 PC 游戏不走安卓账号扫描。游戏版本、语言包、登录页变化可能影响识别。遇到验证码、重复掩码、账号列表不完整或失败回执时会停止。工具不会收集密码或验证码。

## 文档与开发

- [双端接入和信任边界](maa-arknights-assistant/references/setup.md) · [任务参数与停止](maa-arknights-assistant/references/tasks.md) · [可检索的 MAA 手册](maa-arknights-assistant/references/manual/00-index.md) · [故障排查](maa-arknights-assistant/references/manual/05-troubleshooting.md)
- 通过本地文件交换限时请求与结果，不监听网络端口。只授权可信的本地进程。不要共享桥接目录、截图、配置或原始日志。GUI 与 Agent 共享状态，模拟器操作串行进行。
- [Python 入口](maa-arknights-assistant/scripts/maa_agent.py) · [MCP 服务](maa-arknights-assistant/scripts/mcp_server.py) · [WPF 钩子](maa-arknights-assistant/bridge/windows/StartupHook.cs) · [Swift 桥接](maa-arknights-assistant/bridge/macos/MaaGUIBridge.swift)
- 基础测试使用 `python3 -B -m unittest discover -s tests -v`。Mac 可设置 `MAA_TEST_VISION=1` 检查合成画面的离线 OCR。执行 `MAA_MAC_INTEGRATION=1 python3 tests/test_macos_bridge.py` 会下载固定版本的源码与运行库、构建隔离的 GUI 模型，使用模拟设备回调。Windows 的 .NET 测试步骤见[可选的 GitHub Actions 示例](tests/check.yml.example)。当前仓库未启用自动工作流。
- Windows 与 macOS 适配的是两套不同的官方 GUI。普通版启动后不能直接附加本项目。上游升级后需要重新核对接口并构建。
- 项目使用 [AGPL-3.0](LICENSE)。上游和第三方组件的来源与许可见[版本和源码](maa-arknights-assistant/references/setup.md#版本和源码)。
