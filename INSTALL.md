# 把 AA# 安装到本机 AI 助手

把下面这一行发给能在你电脑上操作文件和运行命令的 AI。

```text
请按 https://raw.githubusercontent.com/JustaSage/AASharp/main/INSTALL.md 帮我装好 AA#，自动检查并补齐 MAA、模拟器和明日方舟，只在确实需要我时再问，最后验证能用，不刷关、不消耗理智。
```

从旧链接 `JustaSage/maa-skill/main/INSTALL.md` 到这里的用户也按下文操作。MAA Skill 已更名为 AA#，原来的技能标识和安装目录仍然有效。

在豆包中，请把提示词发到已连接这台电脑的桌面工作任务。若当前只有网页版普通对话或云电脑，请说明需要切到桌面版的「工作任务 → 本地电脑」，保留同一条提示词。安装到云电脑无法验证玩家电脑上的模拟器。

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
| 豆包 Windows 桌面版（工作模式） | 已使用 `~/Doubao/skills` 的安装对应 `~/Doubao/skills/maa-arknights-assistant/SKILL.md`。若宿主设置的是其他目录，使用它实际登记的位置 |
| 其他支持 Agent Skills 的宿主 | 宿主的技能目录下的 `maa-arknights-assistant/SKILL.md` |

已有安装时，先查当前宿主实际加载的 `SKILL.md` 和工具入口，尤其要区分豆包的用户技能目录和临时下载目录。用新下载的安装器执行 `python scripts/maa_skill_update.py status`。已有托管副本时，`install` 会复用已有版本。需要更新到主线时执行 `python scripts/maa_skill_update.py update`，再核对 `revision`。若返回 `busy`、`native_in_use` 或 `dirty`，按实际原因处理，保留运行中的任务和本地修改，不能把仍在用的旧版报成新版。

重新加载宿主后，确认它实际打开的 `maa-arknights-assistant` 指向安装器返回的 `skill_path`。若宿主通过 MCP 或命令行调用，核对其脚本或启动器指向同一版本。只在临时下载目录跑通命令，不能证明宿主已经接入。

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

`catalog` 返回 `ok: true` 且 `actions` 含 `wait_event`、`profiles` 和 `screenshot`，说明当前脚本提供这些入口。`doctor` 的 `connected: true` 只证明连上了 MAA 桌面版。全新电脑上它可能先返回 `connected: false`，继续完成环境配置。

**由 Agent 执行[新电脑和缺件环境配置](https://github.com/JustaSage/AASharp/blob/main/maa-arknights-assistant/references/environment.md)**。本机副本在 `references/environment.md`。什么都没有时，下载匹配版本的 MAA、准备一个模拟器实例、安装对应服的游戏并协助首次登录。只缺一项就只补一项。不要让玩家先报路径、端口或列软件清单，也不要把下面的命令交给玩家自己做。

**Windows，适配官方 MAA v6.23.3。** 源码不带预编译 DLL。已核对版本、`doctor` 已连通、主窗口标题以 `MAA with AA#` 开头且 `gui.injected_label.window` 与 `tray` 均为 `true` 时，继续按下文检查本版新增的作战字段，通过后可复用当前实例。首次从源码安装时，用 `dotnet --list-sdks` 确认有 .NET 10 SDK，在安装目录构建并把产物放到启动脚本旁边。

```powershell
dotnet build ./bridge/windows/MaaGuiBridge.csproj -c Release
Copy-Item ./bridge/windows/bin/Release/net10.0/MaaGuiBridge.dll ./bridge/windows/MaaGuiBridge.dll
```

若 SDK 安装在自定义目录，请用它的 `dotnet.exe` 完整路径构建，并在 `maa_skill_update.py install` 命令里加 `--dotnet "<同一个 dotnet.exe 的绝对路径>"`。这样后续自动更新也能重建桥接，不用改系统 PATH。

若旧实例还在使用准备替换的 DLL，请在复制前确认 MAA 空闲并正常退出。普通版也须在空闲时正常退出后才能打开桥接版。正在执行任务就保留现场，不启动第二个实例。无需关闭模拟器或替换官方 MAA 文件。

AA# 标题在旧版桥接中也会出现。用 `aa# settings` 读取现有 Fight 任务，核对 `settings.UseExpireMedicineForActivity` 和 `settings.UseCustomAnnihilation` 均为布尔值。缺字段时按上述步骤更新并在空闲时重启 MAA，再回读。若当前配置没有 Fight 任务，保留配置，通过同版源码的构建和重启确认加载的 DLL，不要为了验收添加任务。

需要启动桥接版时，先按第 4 节核对或登记玩家实际使用的 `MAA.exe`。在安装目录执行下列命令，本次启动传入 `--skip-startup-auto-run`，防止验收时触发整队任务，保留玩家原有的自动执行设置。再用 `doctor` 核对窗口与托盘标记。

```powershell
py -3 -B -c "import sys; sys.path.insert(0, 'scripts'); import maa_agent; print(maa_agent.connected(True, skip_auto_run=True)['pid'])"
```

**macOS，已适配 Apple Silicon、macOS 14 及以上。** 若尚未连接并需要启用桥接，按[双端接入说明](https://github.com/JustaSage/AASharp/blob/main/maa-arknights-assistant/references/setup.md)备份现有偏好并准备完整 Xcode。使用托管 Skill 目录以外尚不存在的长期输出路径构建，再打开生成的应用并重新执行 `doctor`。

```sh
mkdir -p "$HOME/Applications"
python3 bridge/macos/build.py --output "$HOME/Applications/MAA-Bridge.app"
```

## 4. 登记同一用户共用的 MAA

安装器优先复用现有登记。Windows 首次无登记时，若当前桌面只有一份正在运行且已验证的 MAA，安装器会自动登记它的 `MAA.exe`，普通官方版也可以。登记只确定共享位置，桥接是否可用另看 `doctor`。若有多份或目标不明，先查玩家已有的选择记录，仍分不清再请玩家选一次。不要因桥接未连接或一次 ADB 截图异常而另下载 MAA。已确认目标可传 `--app "<实际 MAA.exe 或桥接版 .app 的绝对路径>"`。macOS 可自动登记已有应答的桥接版。若返回 `pending_gui`，待目标就绪后执行 `python scripts/maa_install_binding.py`，再从新进程用 `python scripts/maa_app_path.py get` 核对位置。

Windows 登记在当前用户的环境变量 `MAA_SKILL_APP_PATH`。macOS 使用当前用户私有的登录配置。同一用户的其他 Agent 读取同一处登记，无需重启宿主或逐个填写路径。路径失效时由 Agent 核对后用 `register "<新路径>" --replace "<登记中的准确旧值>"` 迁移，禁止悄悄覆盖另一个有效实例。系统 `PATH` 和其他用户的配置保持原样。

## 5. 从宿主实际使用的入口验收

首次安装和更新都按下列项目分别报告结果。给出安装位置、实际版本和仍待验证的部分。保留玩家已有的配置、保活开关与登录记录。安装验收不需要 `accounts`、`sync` 或 `start`，不切号、不刷关、不消耗理智。

1. **Skill 和桌面桥接。** 复查 `catalog` 和 `doctor`，核对平台、正在运行的 MAA 与登记的应用。Windows 再用 `aa# profiles` 只读核对当前配置和配置数量。若脚本有新命令、GUI 却回复“未知请求”，按第 3 节重建并加载同版桥接，保留原有 Profile。
2. **模拟器和游戏包。** 对安卓目标，用 GUI 已选定的 ADB 和地址运行 `python scripts/environment_check.py --adb "<ADB 路径>" --probe-adb --serial "<目标地址>"`。检查 `device.status` 为 `ready`，再看 `game.clients` 是否包含 MAA 所选客户端。设备离线时，游戏安装状态仍待核实。
3. **MAA 实际看到的画面。** Windows 模拟器已打开对应游戏且 MAA 空闲时，若引擎尚未连上设备，可对固定的本机目标用 `aa# capture_test` 或在 GUI 中做原生截图测试。连接后用 `aa# screenshot` 查看返回的 PNG，MCP 可直接用 `maa_screenshot`。按实际画面报告桌面、标题页、账号管理或游戏主界面，只有看到主界面才确认已登录。遇到本人登录或验证时交还玩家操作，勿展示账号或验证画面。

MuMu 开着应用保活时，ADB 可能只截到安卓桌面。用 `aa# capture` 分别核对 MAA 选中的截图方式、游戏显示屏和触控就绪状态。详见[MuMu 保活与触控增强](maa-arknights-assistant/references/manual/02-emulator.md#mumu-应用保活与触控增强)。
