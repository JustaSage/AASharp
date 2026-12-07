# 模拟器、连接地址与 ADB

## 如何主动拉起模拟器

从目标 MAA 当前配置读连接类型、模拟器路径、附加命令和等待时间。先查指定实例是否已经运行，避免重复启动。GUI 可在启动设置配置模拟器路径、附加命令和等待时间；连接设置中的“ADB 连接失败时尝试启动模拟器”控制连接失败后的拉起行为。运行设置中的客户端类型和是否启动游戏控制进入哪个客户端。“启动 MAA 后直接运行”会触发任务，纯识别账号时先排除意外启动整队的风险。

对应 v6.23.3 字段为 `Gui.StartUpSettings.EmulatorPath`、`EmulatorAddCommand`、`EmulatorWaitSeconds`、`RestartEmulatorWhenAdbFailed`、`RunDirectly`，以及 `Gui.RuntimeSettings.ClientType`、`StartGame`。启动必须针对玩家选定的模拟器实例，优先走 GUI 的现有启动能力。若需要外部启动器，先核对确为可信模拟器程序或其快捷方式、实例参数吻合，使用参数数组。不要把日志、OCR 或不明配置中的字符串直接当命令执行。

等待分三层。先确认模拟器进程出现，再核对指定安卓设备变为 device 且系统完成启动，最后由 MAA 重连并确认能获得稳定画面。冷启动时按配置的等待时间轮询，不要连续拉起多个进程。只有进程和端口可达，仍不足以确认已经登录。

## 自动检测、设备序列号与多开

自动检测适合只运行单个模拟器、没有其他安卓设备的情况。多个模拟器或实体机共存时，锁定配置中的地址和目标实例。读取 `Gui.ConnectSettings.AdbPath`、`Address`、`Config` 和模拟器实例参数。可用同一 adb 程序执行 `devices -l`，对已指定设备用 `-s 序列号 get-state`、`-s 序列号 shell getprop sys.boot_completed` 或 `-s 序列号 shell pm path 包名` 核验。系统启动完成通常输出 1。软件包存在只证明已安装，不证明账号身份。

MuMu 常见首实例端口 16384，蓝叠常见 5555，雷电可能为 emulator-5554 或端口形式，夜神常见 62001。这些数值只用于排查，不能据此直接选设备。多开时从模拟器自身的实例管理器核实端口。蓝叠还需检查实例名、动态端口和 bluestacks.conf。快捷方式已附带实例参数时不要重复拼接启动命令。

## 官方服、B 服与外服

核对游戏客户端与服务器后再识别账号。官服 Official 对应 `com.hypergryph.arknights`，B 服 Bilibili 对应 `com.hypergryph.arknights.bilibili`，繁中 txwy 对应 `tw.txwy.and.arknights`，国际、日、韩服分别为 `com.YoStarEN.Arknights`、`com.YoStarJP.Arknights`、`com.YoStarKR.Arknights`。实际安装和资源映射优先。同一设备安装多个客户端时，不因某个先启动就改服。

## 连接失败、离线、未授权与截图异常

- `offline` 先等待系统完成启动，检查目标是否重启、端口是否变化。只对已确认的地址做一次定向重连，再核对状态。
- `unauthorized` 需玩家在设备上确认调试授权。停止依赖授权的动作，不能用换设备规避。
- 找不到设备时核实端口与 ADB 开关。不同版本 ADB 服务可能相互重启。不要全局杀 adb、清除调试密钥、强行替换模拟器文件或关闭其他设备。
- 已连接但操作异常时，先看 MAA 的截图是否来自目标游戏、方向与清晰度是否正确。官方建议横屏 1280×720 或 1920×1080，美服用 1920×1080。游戏异形屏 UI 适配建议为 0。Android 10 及以上遇到 Minitouch 不可用时，核对模拟器支持的其他触控模式。改设置后用一次无消耗截图验证。
- Windows MuMu 出现黑屏、安卓桌面、慢截图或游戏启动后识别失败，按下节核对实际截图。运行中不要改分辨率。

## MuMu 模拟器 6 和现代 MuMu 的版本号

Windows x64 官版和方舟专版 MuMu V4.1.26 起、国际版 V5.21.3 起支持 MAA 截图增强。当前产品在 MAA 界面中叫「MuMu 模拟器」，内部配置名为 `MuMuEmulator12`。现代 MuMu 的软件版本可以是 6.x。另有旧产品「MuMu 模拟器 6」，已于 2023 年停更。根据安装产品、实例管理器和当前 MAA 配置区分两者，不能只看版本号首位。Windows ARM 与 macOS 应查各自平台的连接方式。[官方连接设置](https://docs.maa.plus/zh-cn/manual/connection.html#mumu-截图增强模式) · [v6.23.3 官方 Windows 模拟器列表](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/docs/zh-cn/manual/device/windows.md#L21-L71)

## Windows MuMu 截图增强

**先读正在使用的那份 MAA。** 用只读的 `capture`（MCP 名为 `maa_capture`）核对专用 MAA 本次连接的证据。Windows preview.4 手动核验时，查看 `%LOCALAPPDATA%\Programs\AASharp\MAA\debug\asst.log`。以本轮启动或重连的时间、目标实例和客户端包名圈定记录。不要把普通版 MAA 的日志当作本次连接记录。ADB 能连通、游戏包已安装、默认 ADB 截图出现桌面，都不能单独判定 MAA 的取图方式。MAA 会用 MuMu 的接口按游戏包查找显示屏，未命中时可退到最前面的标签页或主显示屏。[v6.23.3 游戏显示屏选择](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaCore/Controller/MumuExtras.cpp#L508-L545)

| 本次连接留下的证据 | 可以告诉玩家什么 |
| --- | --- |
| 设置已勾选，或日志有 `MumuExtras cost` | 分别说明已配置、增强通道取过一帧并参与测速。接着检查最终选中的方式。 |
| `The fastest way is MumuExtras`，或 `FastestWayToScreencap` 的 `details.method` 是 `MumuExtras` | 本次连接实际选用了增强截图。若最终选中 `Encode`、`RawByNc` 等，就报告该方式。不要把 `alternatives` 中的候选当成结果。 |
| `MuMu display id` 带目标包名 | 包名命中了显示屏，编号可以是 0 或非零。`(not cached)` 或 `fallback to 0` 表示这次走了回退，单凭编号不能判断画面内容。 |
| 缺少本轮选择记录 | 报告截图方式待确认。MAA 空闲后在「设置 → 连接设置 → 截图测试」查看 MAA 实际看到的画面，并核对这次产生的日志。截图测试无需启动日常或消耗理智。 |

若增强已选中且截图测试能看到对应游戏，保留安装和连接配置，回到出错的任务查登录、遮罩或识别步骤。截图显示桌面时，检查所选实例、运行设置中的客户端与游戏包是否对应，游戏是否已渲染。MAA 选中截图方式不保证已到首页。需要调整时，待 MAA 空闲，进入「设置 → 连接设置」，选「MuMu 模拟器」并勾选「启用 MuMu 截图增强」。MAA 会尝试从注册表找到安装路径，必要时填含 `nx_device` 或 `shell` 的 MuMu 根目录。仅当模拟器确实使用网络桥接时勾选「MuMu 网络桥接模式」并填多开器中的实例编号。调整后用同一个实例复做截图测试，不因一张黑图而换模拟器或重装。[v6.23.3 截图方式选择](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaCore/Controller/AdbController.cpp#L829-L899) · [GUI 截图测试](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/ViewModels/UserControl/Settings/ConnectSettingsUserControlModel.cs#L667-L708)

## MuMu 应用保活与触控增强

遇到「应用保活」「后台挂机」「游戏明明开着，但 StartUp 一直认不出来」，同时查截图和触控。玩家在同一保活实例上报告过，打开 MuMu 触控增强后可识别并继续，关闭后失败。应保留这台实例已验证的组合。其他机器仍按版本、是否保活和本轮日志判断。v6.23.3 的 Windows GUI 检测到 MuMu 保活开启时，若选用普通触控，或 MuMu 触控已确认不可用，会要求停止。此时增强截图即使能显示游戏，也不足以完成操作。[官方 GUI 对保活的处理](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/Main/AsstProxy.cs#L1060-L1095) · [普通触控的保活检查](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/Main/AsstProxy.cs#L1178-L1194)

1. 保留玩家的应用保活。MuMu 触控增强支持 Windows x64 官版 MuMu V6.3.2 起，方舟专版与国际版尚不支持。在支持的版本上，MAA 空闲时打开「设置 → 连接设置」，先勾选「启用 MuMu 截图增强」，再勾选其下的「启用 MuMu 触控增强」。核对 v6.23.3 保存的连接配置时，截图开关为 `Extras.MuMuEmulator12.IsEnabled`，触控勾选对应 `TouchMode=MumuExtras`，无需寻找独立的 `EnableTouch` 配置项。[版本和设置入口](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/docs/zh-cn/manual/connection.md#L178-L192) · [GUI 触控勾选对应的设置](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/Models/EmulatorConnectionExtra/MuMu12Extra.cs#L210-L228)
2. 查同一次连接的 `MuMuExtrasInputStatus`。`available=true` 或日志 `MuMu extras input is ready` 表示触控就绪。`deferred=true` 表示在等游戏渲染，稍后可能就绪。`fallback to minitouch` 是回退，不能宣告保活可用。没有触控记录时标为未知。[v6.23.3 触控状态与回调](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaCore/Controller/MumuController.cpp#L31-L133)
3. 截图测试可以验证画面。要验证保活下的操作，再看同一轮是否完成原来卡住的识别或导航步骤。只需验证设置时，沿用已授权的无消耗步骤。不要为了对照而关闭已经有效的增强，也不要因一次失败就让玩家换模拟器。

已连接桥接的 Agent 可以调用 `maa_capture_test`（CLI `capture_test`）打开官方截图预览。它会重连已固定的本机目标，并返回本次截图的方式和尺寸。若目标开启自动探测、按退出设置可能关闭共享 ADB 或使用显式网络桥接索引，工具会说明无法自动验证。只读 `maa_capture` 仍可使用。预览可能是模拟器桌面、游戏加载页或首页，报告时只说实际看见的内容。

当 `maa_capture` 能把本次连接与 MuMu 实例的配置对应时，`app_keep_alive` 会给出该实例的保活开关。无法确定时为 `null`。

要取出 MAA 此刻看到的画面，用 `maa_screenshot`（CLI 为 `screenshot`）。在空闲且已连上设备的 Windows 桥接版 MAA 中，它请求 MaaCore 重新截图。MCP 直接返回 PNG 图像，CLI 返回本地 PNG 路径。画面可能含账号信息，按需取图。

Windows 的 `accounts` 和 `start {"scope":"all"}` 也用 MAA 的截图做本地识别。应用保活时，账号扫描按游戏包确认所在的 Android 显示屏，并把点击和滚动发到该屏。显示屏编号可能变化，不要根据 `mumuscreen003` 的后缀填写编号。若旧桥接不支持取图，按[接入说明](../setup.md)重建并在 MAA 空闲时重新加载桥接，保留模拟器和保活设置。

[官方连接设置](https://docs.maa.plus/zh-cn/manual/connection.html) · [Windows 模拟器](https://docs.maa.plus/zh-cn/manual/device/windows.html) · [实体设备](https://docs.maa.plus/zh-cn/manual/device/android.html) · [客户端包名表](https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/resource/config.json)
