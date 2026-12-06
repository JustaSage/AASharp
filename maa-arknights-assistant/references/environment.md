# 帮玩家把新电脑配到能用

这是给执行安装的 AI 看的。玩家只要说“帮我装好”，接下来由你查找软件、下载缺件、配置并验证。不要要求玩家先学会 ADB、找端口或照着命令操作。

## 先盘点，能复用就复用

先运行 `python scripts/maa_app_path.py get`，已有登记就沿用。Windows 首次无登记时，运行 `python scripts/maa_install_binding.py`。当前桌面只有一份正在运行且已验证的 MAA 时，它会自动登记那份应用，包括尚未接入桥接的普通官方版。用 `doctor` 单独验证桥接。若发现多份或来源不明，先查已有选择记录，仍有歧义才请玩家选一次。确认后可用 `python scripts/maa_app_path.py register "<MAA.exe 或桥接 .app 的绝对路径>"` 登记。桥接未连接或 ADB 一次只截到桌面时，保留现有安装继续排查。

1. 自行识别系统、架构和可用空间。先看正在运行的程序、开始菜单或“应用程序”、现有 MAA 配置和模拟器实例。在 Skill 安装目录运行 `python scripts/environment_check.py`（Windows 可用 `py -3`）。它在常用位置查找 MAA、MuMu 和 ADB。绿色便携版可能放在其他盘，如果常用位置没有，先查进程和快捷方式的实际目标。不要据此直接重装。
2. 复用 MAA 或加载 DLL 前先核对版本。Windows 可读取 `(Get-Item -LiteralPath $maaExe).VersionInfo.ProductVersion`，其中 `$maaExe` 是找到的文件。如果与本桥接适配的 v6.23.3 不符，保留旧版，给适配版本单独建目录，切勿给旧进程加载新版桥接。运行 `aa# doctor`。若已连通，从 `gui` 读取实际客户端、设备地址、ADB、模拟器和空闲状态。已有正在运行的队列就让它继续。已有可用的其他兼容模拟器也可保留。
3. Windows MuMu 先运行 `python -B scripts/mumu_instances.py`。它核对网易签名，仅查询实例，不启动模拟器。已确认索引时加 `--index <索引>`，已确认安装路径时可加 `--manager "<MuMuManager.exe 绝对路径>"`。仅 `state: selected` 会返回可供核对的 `selected.serial`。多个实例按用户选择或已有 MAA 连接匹配。签名无法核验时通过多开器查看，实例未启动时先启动选定实例。
4. 用该模拟器自带的 ADB，优先核对 MuMuManager.exe 同目录的 adb.exe。通过实例管理器读到实际本机地址后，若尚未列出设备，先用该 ADB 的 `connect` 连接这个地址。再执行 `python scripts/environment_check.py --adb "<adb完整路径>" --probe-adb --serial "<目标序列号>"`。没有设备或设备离线时，游戏安装状态仍未知。多个设备时不得对未确认的手机或模拟器安装游戏。

检查结果的 `game.clients` 可用于匹配 MAA 的客户端。比如 `Bilibili` 对应 B 服包 `com.hypergryph.arknights.bilibili`，`Official` 对应鹰角官服包 `com.hypergryph.arknights`。[其他区服的包名](manual/02-emulator.md)也须和实际目标一致。

已有 Windows MuMu 时，先保留原实例。若 ADB 截图只见桌面，但玩家确实打开了游戏，核对[MAA 的 MuMu 截图增强](manual/02-emulator.md#windows-mumu-截图增强)，用运行中的 MAA 的选中记录和自带截图测试验证。实例已开启应用保活时，还要确认[触控增强实际就绪](manual/02-emulator.md#mumu-应用保活与触控增强)，再验收游戏操作。现代 MuMu 的软件版本号可以是 6.x，不能只凭这一位数字认定用户装的是已停更的旧产品。

| 盘点结果 | Agent 应完成的事 |
| --- | --- |
| 三样都没有 | 安装兼容的 MAA，准备一个模拟器实例，装对应服的游戏，接入桥接并协助首次登录。 |
| 只有 MAA | 保留已有配置，安装或接入模拟器，在选定实例中补游戏。 |
| 只有模拟器，或模拟器里已有游戏 | 启动原实例，查游戏包。只补缺的游戏或 MAA，不另建空白实例。 |
| MAA 和模拟器都有，但没有对应服的游戏 | 只在选定实例安装该服客户端，保留其他客户端和账号。 |
| 只发现游戏快捷方式、PC 客户端或安装包 | 先核实它实际启动哪个程序或实例。已指向可用实例就复用。只有 PC 客户端时，安卓包状态仍未知。若用户使用 PC 或 PlayCover 的已有方案，先保留并核实其支持范围。 |
| 都已有 | 只检查桥接、设备、游戏与 MAA 选服是否一致。已经正常的环节不重装、不重登。 |

## 只问会改变安装结果的问题

只有在用户指令、已选设备和已有游戏包都无法确定区服时才问。玩家已经说过“B 服”，即使是新电脑，也直接装 B 服。确实需要问时，可以说“你平时是用鹰角账号、哔哩哔哩账号，还是其他地区的账号玩？第一次玩也可以直接说。”提问时一并给出适合当地新玩家的默认选项，一次选定后沿用。多实例且确实分不清时，列出可辨认的实例名，可和选服合在同一次询问里。等答复期间，继续安装与渠道无关的组件。

## 把缺的部分装好

**Windows 确实没有 MAA 时**，执行 `python -B scripts/provision_maa.py --install`。已有官方完整包可加 `--archive "<ZIP 路径>"`，同样检查架构、文件大小、固定的 SHA-256 和关键组件。它在发布目录前再次核对现有安装，成功后返回 `installed` 和 `path`，程序位于当前用户的 `%LOCALAPPDATA%\Programs\MAA`。用 `python -B scripts/maa_app_path.py register "<返回的 MAA.exe 绝对路径>"` 登记后再通过 Skill 启动。解压本身不会运行游戏或改变登记。已有安装、目录占用、版本不符或登记失效时先核对现状。校验失败的压缩包不要继续使用。

**MAA 和构建工具。** Windows 从 [MAA 官方 v6.23.3 发布页](https://github.com/MaaAssistantArknights/MaaAssistantArknights/releases/tag/v6.23.3)按系统架构选完整的 `win-x64.zip` 或 `win-arm64.zip`。对照发布资产公布的 SHA-256，再完整解压到当前用户可写、长期保留的独立目录，确认有 `MAA.exe` 和 `MAA.dll`。不要覆盖不兼容版本的配置。缺 VC++ 运行库按[官方安装说明](https://docs.maa.plus/zh-cn/manual/install.html)处理。源码桥接另需 [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)，用 `dotnet --list-sdks` 核实，再按[桥接步骤](setup.md)构建并启动。Apple Silicon、macOS 14+ 可用完整 [Xcode](https://apps.apple.com/app/xcode/id497799835) 直接从 Skill 构建桥接版 MAA，无需先装普通版。其他平台可以验收 Skill 脚本，但不要宣称已验证本机桌面桥接。

**模拟器。** 缺少兼容的安卓实例时，从[网易 MuMu 官网](https://www.mumuplayer.com/)获取与操作系统、架构相符的安装包，在本机完成普通安装。已有实例就沿用，只在没有实例时新建一个。Windows 可按[网易实例管理命令](https://mumu.163.com/help/20240807/40912_1170006.html)用安装目录下的 `MuMuManager.exe info -v all` 查看实例，必要时用 `create` 新建、用 `control -v <索引> launch` 启动。启动后从该实例的 `info -v <索引>` 读取 `adb_host_ip` 和 `adb_port`。不同版本的命令可能有差异，也可由 Agent 在[多开器的 ADB 界面](https://mumu.163.com/help/20240807/40912_1073151.html)读取。Mac 版可从[工具菜单](https://www.mumuplayer.com/help/mac/connect-adb.html)读取正在运行实例的端口。保留本机连接，不开放公网 ADB。Mac 若遇到[试用或会员](https://www.mumuplayer.com/help/mac/free-trial-and-membership.html)，不要代订阅，可向未指定模拟器的玩家说明[兼容的免费选项](https://docs.maa.plus/zh-cn/manual/device/macos.html)。

**游戏。** 先查选定实例是否已有对应的安卓包。缺少时，使用所选发行方的官方入口，例如[鹰角官服](https://ak.hypergryph.com/)（[安卓包下载](https://ak.hypergryph.com/downloads/android_lastest)）、[哔哩哔哩服](https://app.biligame.com/page/detail_share.html?id=101772)或 [Yostar 英语服](https://play.google.com/store/apps/details?id=com.YoStarEN.Arknights)。其他地区从当地发行方页面进入官方商店。用该实例的应用商店或“安装 APK”功能安装。使用 ADB 时显式指定目标设备。再查对应包确已出现，打开游戏并等待资源下载。不要清除已有数据、卸载其他服或切换玩家已登录的账号。

**接通 MAA。** 先确认启动已有配置不会自动运行队列。待 MAA 空闲，通过桌面设置向导选择匹配的客户端和模拟器。首次配置填写实际 ADB 和固定实例地址，关闭自动检测和单次检测后重新读取核对。已有配置启用自动检测时保留原设置，若验收脚本返回 `automatic_device_selection`，逐项核对当前连接和画面。当前 `maa_configure` 只支持任务参数，连接页由 Agent 使用桌面操作填写。细节见[连接设置](https://docs.maa.plus/zh-cn/manual/connection.html)。保留原来的日常勾选、定时任务和消费设置。

## 用户只做本人必须做的动作

由 Agent 处理普通向导、等待下载和重试。出现系统授权、注册条款、首次登录、实名或验证码时，先把正确窗口打开，说明这一刻只需点什么或在哪完成登录，交还控制权。让玩家直接在官方界面操作，不向聊天索要手机号、密码或验证码，不记录验证画面。完成后接手余下步骤。遇到需要重启、改固件虚拟化设置或付费的选项，先讲明影响再让玩家决定，不擅自重启、改安全设置或购买。

## 怎样判定装好了

- **验证 Skill。** 宿主识别到 `maa-arknights-assistant`，或 MCP 的 `tools/list` 包含 `maa_doctor` 和 `maa_wait_event`。只有 CLI 时用 `catalog` 验证并注明方式。
- **验证 MAA。** `doctor` 返回 `ok: true`、`connected: true` 和预期的平台，说明桌面桥接已连通。再核对目标设备配置。若 GUI 支持无任务的连接或截图测试，可在非登录界面验证。没有来自 MAA 的设备连接证据时，只报告已验证的桥接和 ADB 状态。
- **验证模拟器和游戏。** 核对同一个目标设备在线、安卓启动完成、正确游戏包已安装。进入游戏主界面才可报告“已登录”。若卡在验证、新手引导或资源下载，报告实际停留位置，不开始关卡来验收。

一句话就能交代结果，比如“Skill 已安装，MAA 桌面已连接。你原来的 MuMu 里，B 服已经到了主界面，没有消耗理智。”需要本人介入时，只给当前一步，例如“游戏已装好，登录页已经打开。请在模拟器里完成短信验证，验证码不用发我。”
