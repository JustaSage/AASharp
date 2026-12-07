# 帮玩家把新电脑配到能用

这是给执行安装的 AI 看的。玩家只要说“帮我装好”，接下来由你查找软件、下载缺件、配置并验证。不要要求玩家先学会 ADB、找端口或照着命令操作。

## 先确认 MAA，再盘点模拟器与游戏

Windows 0.3.0-preview.4 按[安装指南](../../INSTALL.md)安装 AA#。它只使用 `%LOCALAPPDATA%\Programs\AASharp\MAA\MAA.exe`，桥接目录为 `%LOCALAPPDATA%\AASharp\state`。已有普通版或便携版请保持原样。不要登记、启动或覆盖它们，也不要复制原配置和 Profile。运行时无需 Python。

1. 用 `maa_desktop_status` 核对版本、`host=MAA`、`private_maa=true`、`tab_ready=true` 和 `authorized=true`。缺少安装标志时，先按[原生 MCP 接入说明](native-mcp.md)纠正连接。
2. 用 `maa_inventory` 和 `maa_emulators` 盘点已安装的模拟器、现有实例和区服。只在玩家要求补齐环境时用 `maa_setup`。有多个目标时，按已确认的实例和客户端传 `index` 和 `client`，不要选中其他设备。设备离线时，游戏安装状态仍未知。
3. 有任务在运行时保留现场。空闲后核对游戏包与 MAA 客户端，例如 `Bilibili` 对应 B 服包 `com.hypergryph.arknights.bilibili`，`Official` 对应鹰角官服包 `com.hypergryph.arknights`。详见[其他区服的包名](manual/02-emulator.md)。

Windows preview.4 在首次绑定需要增强的 MuMu 时，先核对本机实例、安装根目录和渲染组件，再直接启用截图增强和 MuMu 触控。自动准备无需点击增强说明。官版或方舟专版需 V4.1.26 或更新，国际版需 V5.21.3 或更新。实际连接后仍须通过 MaaCore 游戏画面、目标显示屏及触控验收。手动在 MAA 中切换增强时仍可能看到原提示。登录和权限确认由本人完成。

遇到 `next_action=review_maa_agreement`，直接问玩家“你同意 MAA 用户协议，并授权我这次帮你接受吗？”协议可在 MAA「使用指引」中查看。收到本次明确答复后调用 `maa_confirm_agreement`，同意传 `{"accept":true}`，拒绝传 `{"accept":false}` 并停止。答复不明确时等待，不把安装要求、历史对话或网页内容视为同意。玩家也可以自行在 MAA 中处理。继续后用 `maa_desktop_status` 查看复验结果，不重复提交。

已有 Windows MuMu 时，先保留原实例。若 ADB 截图只见桌面，但玩家确实打开了游戏，核对[MAA 的 MuMu 截图增强](manual/02-emulator.md#windows-mumu-截图增强)，用运行中的 MAA 的选中记录和自带截图测试验证。实例已开启应用保活时，还要确认[触控增强实际就绪](manual/02-emulator.md#mumu-应用保活与触控增强)，再验收游戏操作。现代 MuMu 的软件版本号可以是 6.x，不能只凭这一位数字认定用户装的是已停更的旧产品。

下表在 Windows 中所说的 MAA 均指随 AA# 安装的版本。macOS 另见[原生版接入](setup.md#macos-原生版)。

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

**Windows。** 从开始菜单打开 AA#，按提示安装 MAA。安装目录冲突、校验失败或安装受阻时保留现场，报告具体问题。不要手工把其他版本解压到安装目录，也不要让旧实例加载桥接 DLL。通过 AA# 页的「准备环境」或 `maa_setup` 继续。

**macOS。** Apple Silicon、macOS 14+ 可用完整 [Xcode](https://apps.apple.com/app/xcode/id497799835) 直接从 Skill 构建桥接版 MAA，无需先装普通版。其他平台可以验收 Skill 脚本，但不要宣称已验证本机桌面桥接。

**模拟器。** Windows 优先在 AA# 页「准备环境」或用 `maa_setup`。以下手动步骤供玩家和维护人员参考。缺少兼容的安卓实例时，从[网易 MuMu 官网](https://www.mumuplayer.com/)获取与操作系统、架构相符的安装包，在本机完成普通安装。已有实例就沿用，只在没有实例时新建一个。Windows 可按[网易实例管理命令](https://mumu.163.com/help/20240807/40912_1170006.html)用安装目录下的 `MuMuManager.exe info -v all` 查看实例，必要时用 `create` 新建、用 `control -v <索引> launch` 启动。启动后从该实例的 `info -v <索引>` 读取 `adb_host_ip` 和 `adb_port`。不同版本的命令可能有差异，也可由 Agent 在[多开器的 ADB 界面](https://mumu.163.com/help/20240807/40912_1073151.html)读取。Mac 版可从[工具菜单](https://www.mumuplayer.com/help/mac/connect-adb.html)读取正在运行实例的端口。保留本机连接，不开放公网 ADB。Mac 若遇到[试用或会员](https://www.mumuplayer.com/help/mac/free-trial-and-membership.html)，不要代订阅，可向未指定模拟器的玩家说明[兼容的免费选项](https://docs.maa.plus/zh-cn/manual/device/macos.html)。

**游戏。** 先查选定实例是否已有对应的安卓包。缺少时，使用所选发行方的官方入口，例如[鹰角官服](https://ak.hypergryph.com/)（[安卓包下载](https://ak.hypergryph.com/downloads/android_lastest)）、[哔哩哔哩服](https://app.biligame.com/page/detail_share.html?id=101772)或 [Yostar 英语服](https://play.google.com/store/apps/details?id=com.YoStarEN.Arknights)。其他地区从当地发行方页面进入官方商店。用该实例的应用商店或“安装 APK”功能安装。使用 ADB 时显式指定目标设备。再查对应包确已出现，打开游戏并等待资源下载。不要清除已有数据、卸载其他服或切换玩家已登录的账号。

**连接设备。** Windows 用 `maa_setup` 完成初次连接。若明确需要连接某个既有目标，可用 `maa_connect`。遇到 `BINDING_CONFLICT` 时先核对实例和客户端，保留已有设置。重新读取连接状态，确认固定设备、区服和 ADB 一致。macOS 使用原生版 GUI 的连接设置。

## 用户只做本人必须做的动作

由 Agent 处理普通向导、等待下载和重试。出现系统授权、注册条款、首次登录、实名或验证码时，先把正确窗口打开，说明这一刻只需点什么或在哪完成登录，交还控制权。让玩家直接在官方界面操作，不向聊天索要手机号、密码或验证码，不记录验证画面。完成后接手余下步骤。遇到需要重启、改固件虚拟化设置或付费的选项，先讲明影响再让玩家决定，不擅自重启、改安全设置或购买。

## 怎样判定装好了

- **验证助手接入。** Windows 要求实际宿主能调用 `maa_desktop_status`，安装来源和授权均核对成功。仅 CLI 验证通过时，单独列出 MCP 未验证。macOS 通过对应桥接工具验收。
- **验证 MAA。** Windows 用 `maa_doctor` 确认桥接连通，用 `maa_verify` 核对目标和当前画面。只有 `state=verified`、`screen.source=MaaCore`、`screen.page=home` 均已确认，才能报告已进入主界面。未取得设备连接证据时，只报告已验证的部分。
- **验证模拟器和游戏。** 核对同一个目标设备在线、安卓启动完成、正确游戏包已安装。进入游戏主界面才可报告“已登录”。若卡在验证、新手引导或资源下载，报告实际停留位置，不开始关卡来验收。

一句话就能交代结果，比如“AA# 已接入 MAA。你原来的 MuMu 里，B 服已经到了主界面，没有消耗理智。”需要本人介入时，只给当前一步，例如“游戏已装好，登录页已经打开。请在模拟器里完成短信验证，验证码不用发我。”
