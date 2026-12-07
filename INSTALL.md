> **Windows 0.3 预览版** 请使用[桌面安装程序和 MCP 接入流程](README.md#windows-03-预览版)。以下是早期源码分发流程，供维护旧安装时参考。已接入新版的模型只需调用 MCP。

# 把 AA# 安装到本机 AI 助手

把下面这一行发给能在你电脑上操作文件和运行命令的 AI。

```text
请按 https://init.aasharp.io 帮我装好 AA#，自动检查并补齐 MAA、模拟器和明日方舟，只在确实需要我时再问，最后验证能用，不刷关、不消耗理智。
```

从旧链接 `JustaSage/maa-skill/main/INSTALL.md` 到这里的用户也按下文操作。MAA Skill 已更名为 AA#，原来的技能标识和安装目录仍然有效。

在豆包中，请把提示词发到已连接这台电脑的桌面工作任务。若当前只有网页版普通对话或云电脑，请说明需要切到桌面版的「工作任务 → 本地电脑」，保留同一条提示词。安装到云电脑无法验证玩家电脑上的模拟器。

**先查现有安装。** 豆包 Windows 桌面版通常使用 `~/Doubao/skills/maa-arknights-assistant`，以玩家桌面宿主实际登记的目录为准。豆包 CLI 的 `workspace/.skills` 可能只供本次隔离会话使用。即使它为空，也不要向其中复制 Skill 或 DLL、创建目录链接或改用它作为桌面安装目标。

**已安装的豆包 Windows 桌面版优先走这条短路径。** 在实际技能目录内先执行 `py -3 -B scripts/verify_install.py --doubao`。它只做本机盘点和单文件命令的离线自检，不连接 ADB、不发桥接请求。自定义目录把 `--doubao` 换为 `--host "<宿主实际技能目录的绝对路径>"`。

- 返回 `inventory_only` 且 `cli.state: matched` 时，若宿主已允许本机桥接读写和设备查询，执行 `py -3 -B scripts/verify_install.py --doubao --live`。只有 `verified` 且 `cli.live_bridge: connected` 才按第 5 节报告验收通过，无需重装、重启或重复截图。
- 旧版的 `inventory_only` 没有 `cli` 字段时，按第 2 节更新，再用**新的进程**执行 `py -3 -B scripts/maa_skill_update.py install --build-windows` 并重新盘点。`check_cli` 且 `cli.state` 为 `missing`、`stale` 或 `legacy` 时也用这条安装命令补齐。若为 `modified`、`invalid_record` 或冲突，保留现场，不执行未核实的文件。其他错误按该项排查。

旧版没有这个脚本时，在已有 `SKILL.md` 和 `scripts/maa_skill_update.py` 的目录执行 `python -B scripts/maa_skill_update.py status`。若 `state: installed` 且解析目录链接（包括 Windows Junction）后与 `skill_path` 一致，按第 2 节更新这一份。其他宿主也先核对原安装，已接入时直接进入第 3 节。

**遇到权限拒绝时**，停止被拒绝的操作，说明受限的路径或命令、已验证的结果和未验证的项目。不要修改权限、绕过限制或改装到隔离工作区。安装和自检过程中不要终止 Python 进程（包括疑似孤儿进程）、删除锁文件或清空请求目录。超时后先核对已有操作的状态。

## 1. 获取安装器

先找本机可用的 Git 和 Python 3.9+，缺少时由 Agent 从 [Git 官网](https://git-scm.com/downloads)和 [Python 官网](https://www.python.org/downloads/)补齐。临时执行 `git clone --depth 1 https://github.com/JustaSage/AASharp.git` 并进入 `AASharp/maa-arknights-assistant`。也可以下载 [main 源码 ZIP](https://github.com/JustaSage/AASharp/archive/refs/heads/main.zip)取得同一个安装器。自动更新需要 Git。

Windows 安装复用玩家的官方 MAA，在本机编译 AA# 桥接 DLL。macOS 安装在玩家的 Mac 上从固定版本的上游 GUI 源码构建应用，并使用官方预编译运行库。生成的程序包含的组件及其许可见[许可范围](maa-arknights-assistant/references/licensing.md)。

当前主线包含异常告警和 AA# 窗口标识。早期发布包 `v0.1.0-preview.1` 没有这两项更新，Windows 桥接 DLL 请从同一份源码构建。

## 2. 安装到当前 AI 宿主

只选玩家要使用的宿主。目标是下表中包含 `SKILL.md` 的**目录**。`~` 表示当前用户主目录。安装器为当前用户维护一份跟随本仓库 `main` 的完整 Skill，通过目录链接让不同宿主使用同一份。

| 宿主 | 安装后应能找到的文件 |
| --- | --- |
| [Codex](https://learn.chatgpt.com/docs/build-skills) | `~/.agents/skills/maa-arknights-assistant/SKILL.md` |
| [Claude Code](https://code.claude.com/docs/en/skills) | `~/.claude/skills/maa-arknights-assistant/SKILL.md` |
| 豆包 Windows 桌面版（工作模式） | 已使用 `~/Doubao/skills` 的安装对应 `~/Doubao/skills/maa-arknights-assistant/SKILL.md`。若宿主设置的是其他目录，使用它实际登记的位置 |
| 其他支持 Agent Skills 的宿主 | 宿主的技能目录下的 `maa-arknights-assistant/SKILL.md` |

先用安装器执行 `python scripts/maa_skill_update.py status`，核对 `skill_path`、`revision` 和宿主实际加载的 `SKILL.md`。

- **已接入。** 目录匹配时沿用原链接。需要更新到主线时执行 `python scripts/maa_skill_update.py update`，再核对 `revision`。`install` 会复用已有版本。若返回 `busy`，等待正在运行的操作结束。`native_in_use` 时按第 3 节确认 MAA 空闲并正常退出后重试更新。`dirty` 时保留本地修改，报告仍在使用的版本。
- **首次安装或缺少宿主链接。** Windows 首装先确认有 .NET 10 SDK，缺少时按[环境配置](maa-arknights-assistant/references/environment.md)补齐。执行 `python scripts/maa_skill_update.py install --build-windows --target "<宿主技能目录下的 maa-arknights-assistant 绝对路径>"`。自定义 SDK 路径加 `--dotnet "<dotnet.exe 绝对路径>"`。安装器先构建或核对 DLL（`windows_bridge.state` 为 `built` 或 `reused`），再接入宿主。已有 DLL 与 Release 产物不一致时保留原文件，按第 3 节核对。macOS 去掉 `--build-windows`。只缺 CLI 入口时，在托管目录执行不带参数的 `install` 即可。
- **迁移独立旧副本。** 仅当目标是尚未链接的独立目录时，才考虑迁移。安装器会备份可迁移的旧目录。若其中带有旧 Windows DLL，先执行不带 `--target` 的 `install`，核对托管 DLL 与对应的 Release 产物是否一致。若缺失或不一致，按第 3 节在 `skill_path` 构建，再执行带 `--target` 的命令。不要搬用旧 DLL。遇到本地修改、陌生文件或 MAA.app 时保留原目录，可通过托管安装的 MCP 或 CLI 接入。

重新加载宿主后，确认它实际打开的 `maa-arknights-assistant` 指向安装器返回的 `skill_path`。若宿主通过 MCP 或命令行调用，核对其脚本或启动器指向同一版本。只在临时下载目录跑通命令，不能证明宿主已经接入。

- **本地 stdio MCP**。运行 `python scripts/maa_skill_update.py install`，在返回的 `skill_path` 下运行 `scripts/mcp_config.py`，按宿主格式将输出中的 `maa-gui` 项合并到现有配置。重连后用 `tools/list` 确认能看到 `maa_doctor` 和 `maa_wait_event`。
- **仅支持本地命令**。让 AI 直接读取安装目录的 `SKILL.md`，通过 `aa#` 调用命令行。纯云端 AI 需要连接这台电脑上的执行工具才能代为安装。

Windows 安装器同时发布自包含的 C# 单文件 `aa#.exe`，首次构建需要 .NET 10 SDK 和 NuGet 运行时包。核对 `cli.runtime` 为 `dotnet-single-file`，使用返回的 `cli.path` 执行 `--bundle-info` 和 `catalog`，确认版本和 19 个操作。CLI 自带运行时、桥接 DLL、账号识别脚本和手册，运行时无需 Python。安装器和 MCP 仍需要 Python。迁移旧版时，更新源码后在托管目录执行 `python scripts/maa_skill_update.py install --build-windows`。原命令无法核对时保留它，选择另一个目录。

安装器返回的 `cli.path` 是 `aa#` 的位置。如果 `cli.on_path` 为 `false`，可以使用该绝对路径，或用 `install --bin-dir "<已在个人 PATH 中的可写目录>"` 重新选择位置。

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

- 确认 Windows 缺少 MAA 后，执行 `py -3 -B scripts/provision_maa.py --install`。它按系统架构下载官方完整包，校验大小和 SHA-256 后解压到当前用户目录。`installed` 时用返回的 `path` 执行 `py -3 -B scripts/maa_app_path.py register "<MAA.exe 绝对路径>"`。已有、残缺或登记冲突时先核对现状，勿覆盖文件。
- 已有 Windows MuMu 时，用 `py -3 -B scripts/mumu_instances.py` 查实例。只有 `state: selected` 才用 `selected.serial` 核对目标。首次配置用已确认的固定地址和该实例的 ADB。已有配置开着自动检测时保留设置，按第 5 节分项验收。

**Windows，适配官方 MAA v6.23.3。** 核对版本、`doctor` 已连通、主窗口标题以 `MAA with AA#` 开头且 `gui.injected_label.window` 与 `tray` 均为 `true` 后，用 `aa# settings` 读取现有 Fight 任务。若 `settings.UseExpireMedicineForActivity` 和 `settings.UseCustomAnnihilation` 均为布尔值，复用当前实例。若当前配置没有 Fight 任务，核对已加载 DLL 的来源和版本，保留原配置，不要添加任务。

托管更新器会在桥接源码变化时重建已有 DLL。已有匹配的 DLL 时直接复用，MAA 尚未启动时按下文启动。**仅在缺少 DLL、迁移时缺少匹配的 Release 产物，或更新后仍确认桥接版本不匹配时**，用 `dotnet --list-sdks` 确认有 .NET 10 SDK。若旧实例正在使用待替换的 DLL，先确认 GUI 和工作流均空闲并正常退出，再在 `skill_path` 运行以下命令。

```powershell
dotnet build ./bridge/windows/MaaGuiBridge.csproj -c Release
Copy-Item ./bridge/windows/bin/Release/net10.0/MaaGuiBridge.dll ./bridge/windows/MaaGuiBridge.dll
```

若 SDK 安装在自定义目录，请用它的 `dotnet.exe` 完整路径构建，并在 `maa_skill_update.py install` 命令里加 `--dotnet "<同一个 dotnet.exe 的绝对路径>"`。这样后续自动更新也能重建桥接，不用改系统 PATH。

旧版桥接缺字段时，先按第 2 节更新，空闲时正常退出并重新启动 MAA，再回读字段。普通版也须在空闲时正常退出后才能打开桥接版。正在执行任务就保留现场，不启动第二个实例。无需关闭模拟器或替换官方 MAA 文件。

需要启动桥接版时，先按第 4 节核对或登记玩家实际使用的 `MAA.exe`。在安装目录执行下列命令，AA# 会自动向 MAA 传入 `--skip-startup-auto-run`，防止验收时触发整队任务，保留玩家原有的自动执行设置。再用 `doctor` 核对窗口与托盘标记。

```powershell
aa# --launch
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

首次安装、复用和更新都按下列项目分别报告结果。给出安装位置、实际版本和仍待验证的部分。若只能从豆包 CLI 调用托管入口，说明 CLI 验收结果，并将桌面版是否已加载技能列为待验证。保留玩家已有的配置、保活开关与登录记录。安装验收不需要 `accounts`、`sync` 或 `start`，不切号、不刷关、不消耗理智。

Windows 的固定安卓目标优先用上面的 `verify_install.py --doubao --live` 汇总下列检查。它核对托管命令的 SHA-256、内嵌版本、操作和任务清单，实跑该 EXE 的 `doctor`，确认与验收脚本连接的是同一 MAA、配置和设备。它只向空闲 GUI 读取状态、配置清单和一帧 MaaCore 截图，用 GUI 选定的 ADB 查询对应设备。只输出页面类别和尺寸，不输出截图、账号或配置名。

- `inventory_only` 表示目录与脚本盘点完成，`ok: false`、`live_bridge: unverified` 表示连通性仍待验证。遇到权限拒绝就报告该限制，不换命令重试。
- `verified` 表示已核对目标、游戏包和游戏主界面。MuMu 保活时还核对增强截图、游戏显示屏和触控就绪记录。只读取状态，没有实际点击。
- `check_screen` 时按实际页面报告，登录验证交由玩家完成。`busy` 时等待任务结束。其余情况按缺项检查，修复后再验收。其他平台或无法自动识别的画面按下面的步骤分项核对。

1. **Skill 和桌面桥接。** 复查 `catalog` 和 `doctor`，核对平台、正在运行的 MAA 与登记的应用。Windows 再用 `aa# profiles` 只读核对当前配置和配置数量。若脚本有新命令、GUI 却回复“未知请求”，按第 3 节重建并加载同版桥接，保留原有 Profile。
2. **模拟器和游戏包。** 对安卓目标，用 GUI 已选定的 ADB 和地址运行 `python scripts/environment_check.py --adb "<ADB 路径>" --probe-adb --serial "<目标地址>"`。检查 `device.status` 为 `ready`，再看 `game.clients` 是否包含 MAA 所选客户端。设备离线时，游戏安装状态仍待核实。
3. **MAA 实际看到的画面。** Windows 模拟器已打开对应游戏且 MAA 空闲时，若引擎尚未连上设备，可对固定的本机目标用 `aa# capture_test` 或在 GUI 中做原生截图测试。连接后用 `aa# screenshot` 查看返回的 PNG，MCP 可直接用 `maa_screenshot`。按实际画面报告桌面、标题页、账号管理或游戏主界面，只有看到主界面才确认已登录。遇到本人登录或验证时交还玩家操作，勿展示账号或验证画面。

MuMu 开着应用保活时，ADB 可能只截到安卓桌面。用 `aa# capture` 分别核对 MAA 选中的截图方式、游戏显示屏和触控就绪状态。详见[MuMu 保活与触控增强](maa-arknights-assistant/references/manual/02-emulator.md#mumu-应用保活与触控增强)。
