# 把 MAA Skill 安装到本机 AI 助手

把下面这一行发给能在你电脑上操作文件和运行命令的 AI。

```text
请按 https://raw.githubusercontent.com/JustaSage/maa-skill/main/INSTALL.md 帮我装好 MAA Skill，自动检查并补齐 MAA、模拟器和明日方舟，只在确实需要我时再问，最后验证能用，不刷关、不消耗理智。
```

## 1. 获取完整的 Skill

在临时目录执行 `git clone --depth 1 https://github.com/JustaSage/maa-skill.git`，记录 `git -C maa-skill rev-parse HEAD` 的结果。没有 Git 可下载 [main 源码 ZIP](https://github.com/JustaSage/maa-skill/archive/refs/heads/main.zip) 并解压。需要安装的是里面的 **`maa-arknights-assistant/` 整个子目录**，包括 `SKILL.md`、`agents/`、`scripts/`、`references/` 和 `bridge/`。

当前主线包含异常告警和 Windows 的 `(已注入)` 标识。早期发布包 `v0.1.0-preview.1` 没有这两项更新，Windows 桥接 DLL 请从同一份源码构建。

## 2. 安装到当前 AI 宿主

只选正在使用的宿主。优先使用它自带的 Skill 安装器，并指定仓库中的 `maa-arknights-assistant` 子目录。手动安装时，把整个子目录复制到下表位置。`~` 表示当前用户主目录。

| 宿主 | 安装后应能找到的文件 |
| --- | --- |
| [Codex](https://learn.chatgpt.com/docs/build-skills) | `~/.agents/skills/maa-arknights-assistant/SKILL.md` |
| [Claude Code](https://code.claude.com/docs/en/skills) | `~/.claude/skills/maa-arknights-assistant/SKILL.md` |
| 其他支持 Agent Skills 的宿主 | 宿主的技能目录下的 `maa-arknights-assistant/SKILL.md` |

如果已有安装，先比对版本并保留本地修改。重新加载宿主后确认能找到 `maa-arknights-assistant`。

- **本地 stdio MCP**。把 Skill 放在长期保留的目录，用 Python 运行其中的 `scripts/mcp_config.py`，按宿主格式将输出中的 `maa-gui` 项合并到现有配置。重连后用 `tools/list` 确认能看到 `maa_doctor` 和 `maa_wait_event`。
- **仅支持本地命令**。让 AI 直接读取安装目录的 `SKILL.md`，通过 Python 调用脚本。纯云端 AI 需要连接这台电脑上的执行工具才能代为安装。

## 3. 先盘点环境，再接入桌面版

以下命令都在**安装后的 `maa-arknights-assistant` 目录**运行。先找能工作的 Python 3.9 或更高版本，缺少时从 [Python 官网](https://www.python.org/downloads/)安装受支持的稳定版。示例使用 Windows 的 `py -3`，macOS 可换为 `python3`，也可使用本机解释器绝对路径。

```powershell
py -3 scripts/environment_check.py
py -3 scripts/maa_agent.py catalog
py -3 scripts/maa_agent.py doctor
```

`catalog` 返回 `ok: true` 且 `actions` 含 `wait_event`，说明当前脚本可用。`doctor` 的 `connected: true` 只证明连上了 MAA 桌面版。全新电脑上它可能先返回 `connected: false`，继续完成环境配置。

**由 Agent 执行[新电脑和缺件环境配置](https://github.com/JustaSage/maa-skill/blob/main/maa-arknights-assistant/references/environment.md)**。本机副本在 `references/environment.md`。什么都没有时，下载匹配版本的 MAA、准备一个模拟器实例、安装对应服的游戏并协助首次登录。只缺一项就只补一项。不要让玩家先报路径、端口或列软件清单，也不要把下面的命令交给玩家自己做。

**Windows，适配官方 MAA v6.23.3。** 源码不带预编译 DLL。已核对版本、`doctor` 已连通且 `gui.injected_label.window` 与 `tray` 均为 `true` 时，可复用当前实例。首次从源码安装时，用 `dotnet --list-sdks` 确认有 .NET 10 SDK，在安装目录构建并把产物放到启动脚本旁边。

```powershell
dotnet build ./bridge/windows/MaaGuiBridge.csproj -c Release
Copy-Item ./bridge/windows/bin/Release/net10.0/MaaGuiBridge.dll ./bridge/windows/MaaGuiBridge.dll
```

若需启用桥接，定位玩家实际使用的 `MAA.exe`，将它的完整路径作为参数传给 `bridge/windows/Start-MAA.cmd`。若旧实例还在使用准备替换的 DLL，请在复制前确认 MAA 空闲并正常退出。普通版也须在空闲时正常退出后才能打开桥接版。正在执行任务就保留现场，不启动第二个实例。无需关闭模拟器或替换官方 MAA 文件。启动后再次执行 `doctor`，可从窗口标题和托盘悬停文字核对 `(已注入)`。

**macOS，已适配 Apple Silicon、macOS 14 及以上。** 若尚未连接并需要启用桥接，按[双端接入说明](https://github.com/JustaSage/maa-skill/blob/main/maa-arknights-assistant/references/setup.md)备份现有偏好并准备完整 Xcode。使用尚不存在的输出路径构建，再打开生成的应用并重新执行 `doctor`。

```sh
python3 bridge/macos/build.py --output "$PWD/MAA-Bridge.app"
```

## 4. 报告结果

分别说明 **Skill 是否可用、桌面桥接是否连通、目标模拟器是否在线、对应服的游戏是否已安装并进入主界面**。给出安装位置和仍需本人完成的一步。安装验收不需要执行日常、切换账号或消耗理智。
