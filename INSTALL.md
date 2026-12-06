# 把 AA# 安装到本机 AI 助手

把下面这一行发给能在你电脑上操作文件和运行命令的 AI。

```text
请按 https://raw.githubusercontent.com/JustaSage/AASharp/main/INSTALL.md 帮我装好 AA#，自动检查并补齐 MAA、模拟器和明日方舟，只在确实需要我时再问，最后验证能用，不刷关、不消耗理智。
```

## 1. 获取安装器

先找本机可用的 Git 和 Python 3.9+，缺少时由 Agent 从 [Git 官网](https://git-scm.com/downloads)和 [Python 官网](https://www.python.org/downloads/)补齐。临时执行 `git clone --depth 1 https://github.com/JustaSage/AASharp.git` 并进入 `AASharp/maa-arknights-assistant`。也可以下载 [main 源码 ZIP](https://github.com/JustaSage/AASharp/archive/refs/heads/main.zip)取得同一个安装器。自动更新需要 Git。

Windows 安装复用玩家的官方 MAA，在本机编译 AA# 桥接 DLL。macOS 安装在玩家的 Mac 上从固定版本的上游 GUI 源码构建应用，并使用官方预编译运行库。生成的程序包含的组件及其许可见[许可范围](maa-arknights-assistant/references/licensing.md)。

当前主线包含异常告警和 AA# 窗口标识。早期发布包 `v0.1.0-preview.1` 没有这两项更新，Windows 桥接 DLL 请从同一份源码构建。

## 2. 安装到当前 AI 宿主

只选正在使用的宿主。由 Agent 执行 `python scripts/maa_skill_update.py install --target "<宿主技能目录下的 maa-arknights-assistant 绝对路径>"`。目标是下表中包含 `SKILL.md` 的**目录**。`~` 表示当前用户主目录。安装器为当前用户维护一份跟随本仓库 `main` 的完整 Skill，通过目录链接让不同宿主使用同一份。已有未修改的旧副本可以迁移，原目录会备份。遇到本地修改或不认识的文件时保留现场。

| 宿主 | 安装后应能找到的文件 |
| --- | --- |
| [Codex](https://learn.chatgpt.com/docs/build-skills) | `~/.agents/skills/maa-arknights-assistant/SKILL.md` |
| [Claude Code](https://code.claude.com/docs/en/skills) | `~/.claude/skills/maa-arknights-assistant/SKILL.md` |
| 其他支持 Agent Skills 的宿主 | 宿主的技能目录下的 `maa-arknights-assistant/SKILL.md` |

项目的展示名是 **AA#**。现有宿主仍使用技能标识 `maa-arknights-assistant`，无需更改配置。如果已有安装，先比对版本并保留本地修改。重新加载宿主后确认能找到 `maa-arknights-assistant`。

如果旧 Windows 副本带有 DLL，先执行不带 `--target` 的 `install`，在返回的 `skill_path` 按第 3 节构建并复制新版 DLL，再执行带 `--target` 的命令。由 Agent 完成这两步，不用玩家手动搬文件。如果旧目录里还有玩家自己的文件或 MAA.app，保留该目录，先用托管安装的 MCP 或 CLI 接入。

- **本地 stdio MCP**。运行 `python scripts/maa_skill_update.py install`，在返回的 `skill_path` 下运行 `scripts/mcp_config.py`，按宿主格式将输出中的 `maa-gui` 项合并到现有配置。重连后用 `tools/list` 确认能看到 `maa_doctor` 和 `maa_wait_event`。
- **仅支持本地命令**。让 AI 直接读取安装目录的 `SKILL.md`，通过 `aa#` 调用命令行。纯云端 AI 需要连接这台电脑上的执行工具才能代为安装。

安装器返回的 `cli.path` 是 `aa#` 启动器的位置。如果 `cli.on_path` 为 `false`，可以使用启动器的绝对路径，或用 `install --bin-dir "<已在个人 PATH 中的可写目录>"` 重新选择位置。

下面的操作都在安装器返回的 `skill_path` 中执行。直接从临时下载目录运行属于开发模式，不会获得自动更新。更多更新策略见 [README](https://github.com/JustaSage/AASharp#skill-和-maa-的更新)。

## 3. 先盘点环境，再接入桌面版

以下命令都在**安装后的 `maa-arknights-assistant` 目录**运行。先找能工作的 Python 3.9 或更高版本，缺少时从 [Python 官网](https://www.python.org/downloads/)安装受支持的稳定版。示例使用 Windows 的 `py -3`，macOS 可换为 `python3`，也可使用本机解释器绝对路径。

```powershell
py -3 scripts/environment_check.py
py -3 scripts/maa_app_path.py get
aa# catalog
aa# doctor
```

`catalog` 返回 `ok: true` 且 `actions` 含 `wait_event`，说明当前脚本可用。`doctor` 的 `connected: true` 只证明连上了 MAA 桌面版。全新电脑上它可能先返回 `connected: false`，继续完成环境配置。

**由 Agent 执行[新电脑和缺件环境配置](https://github.com/JustaSage/AASharp/blob/main/maa-arknights-assistant/references/environment.md)**。本机副本在 `references/environment.md`。什么都没有时，下载匹配版本的 MAA、准备一个模拟器实例、安装对应服的游戏并协助首次登录。只缺一项就只补一项。不要让玩家先报路径、端口或列软件清单，也不要把下面的命令交给玩家自己做。

**Windows，适配官方 MAA v6.23.3。** 源码不带预编译 DLL。已核对版本、`doctor` 已连通、主窗口标题以 `MAA with AA#` 开头且 `gui.injected_label.window` 与 `tray` 均为 `true` 时，可复用当前实例。首次从源码安装时，用 `dotnet --list-sdks` 确认有 .NET 10 SDK，在安装目录构建并把产物放到启动脚本旁边。

```powershell
dotnet build ./bridge/windows/MaaGuiBridge.csproj -c Release
Copy-Item ./bridge/windows/bin/Release/net10.0/MaaGuiBridge.dll ./bridge/windows/MaaGuiBridge.dll
```

若 SDK 安装在自定义目录，请用它的 `dotnet.exe` 完整路径构建，并在 `maa_skill_update.py install` 命令里加 `--dotnet "<同一个 dotnet.exe 的绝对路径>"`。这样后续自动更新也能重建桥接，不用改系统 PATH。

若需启用桥接，定位玩家实际使用的 `MAA.exe`，将它的完整路径作为参数传给 `bridge/windows/Start-MAA.cmd`。若旧实例还在使用准备替换的 DLL，请在复制前确认 MAA 空闲并正常退出。普通版也须在空闲时正常退出后才能打开桥接版。正在执行任务就保留现场，不启动第二个实例。无需关闭模拟器或替换官方 MAA 文件。启动后再次执行 `doctor`，确认窗口标题以 `MAA with AA#` 开头、托盘提示以 `with AA#` 结尾。

**macOS，已适配 Apple Silicon、macOS 14 及以上。** 若尚未连接并需要启用桥接，按[双端接入说明](https://github.com/JustaSage/AASharp/blob/main/maa-arknights-assistant/references/setup.md)备份现有偏好并准备完整 Xcode。使用托管 Skill 目录以外尚不存在的长期输出路径构建，再打开生成的应用并重新执行 `doctor`。

```sh
mkdir -p "$HOME/Applications"
python3 bridge/macos/build.py --output "$HOME/Applications/MAA-Bridge.app"
```

## 4. 登记同一用户共用的 MAA

安装器优先复用现有登记。Windows 首次无登记时，若当前桌面只有一份正在运行且已验证的 MAA，安装器会自动登记它的 `MAA.exe`，普通官方版也可以。登记只确定共享位置，桥接是否可用另看 `doctor`。若有多份或目标不明，先查玩家已有的选择记录，仍分不清再请玩家选一次。不要因桥接未连接或一次 ADB 截图异常而另下载 MAA。已确认目标可传 `--app "<实际 MAA.exe 或桥接版 .app 的绝对路径>"`。macOS 可自动登记已有应答的桥接版。若返回 `pending_gui`，待目标就绪后执行 `python scripts/maa_install_binding.py`，再从新进程用 `python scripts/maa_app_path.py get` 核对位置。

Windows 登记在当前用户的环境变量 `MAA_SKILL_APP_PATH`。macOS 使用当前用户私有的登录配置。同一用户的其他 Agent 读取同一处登记，无需重启宿主或逐个填写路径。路径失效时由 Agent 核对后用 `register "<新路径>" --replace "<登记中的准确旧值>"` 迁移，禁止悄悄覆盖另一个有效实例。系统 `PATH` 和其他用户的配置保持原样。

## 5. 报告结果

分别说明 **Skill 是否可用、桌面桥接是否连通、目标模拟器是否在线、对应服的游戏是否已安装并进入主界面**。给出安装位置和仍需本人完成的一步。安装验收不需要执行日常、切换账号或消耗理智。

Windows MuMu 开着应用保活时，在宿主实际加载的 Skill 目录运行 `aa# catalog`，确认包含 `screenshot` 和 `profiles`。再运行 `aa# profiles` 只读核对官方配置清单。若脚本有新命令、GUI 却回复“未知请求”，按第 3 节用同一版源码重建桥接，在 MAA 空闲时正常退出再加载新版 DLL，MuMu 可以保持运行。

打开游戏，确认空闲的 MAA 已连接到目标实例后，用 `aa# screenshot` 查看实际返回的 PNG。使用 MCP 的宿主可用 `maa_screenshot` 直接取得图片。需要排查截图方式、游戏显示屏或触控状态时，再用 `capture` 对照登记副本与正在运行的 MAA。详见[MuMu 保活与触控增强](maa-arknights-assistant/references/manual/02-emulator.md#mumu-应用保活与触控增强)。
